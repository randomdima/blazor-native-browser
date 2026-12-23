using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// What compiled code calls (Browser-Plan §4.1): the fast paths are small and inlined into the emitted method, the
/// rest is out of line. This part: property reads and writes through inline caches, and element access.
/// </summary>
public static partial class Op
{
    /// <summary>Stores a value in a slot; a number over a number writes only the double, so no GC write barrier runs.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Store(ref JsValue slot, JsValue value)
    {
        if (value.O is null && slot.O is null)
            Unsafe.AsRef(in slot.D) = value.D;
        else
            slot = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static ref JsValue SlotOf(JsObject o, Shape s, int slot)
    {
        int capacity = s.InlineCapacity;
        if (slot < capacity)
            return ref Unsafe.As<Preset2>(o).Inline(slot);
        return ref o.Overflow[slot - capacity];
    }

    // ---- named reads

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue GetNamed(JsValue target, PropertySite site)
    {
        if (target.ObjectOrNull is { } o)
        {
            Shape s = o.Shape;
            if (s == site.Shape)
            {
                if (site.Kind == PropertySite.HitKind.Own)
                    return SlotOf(o, s, site.Slot);
                if (site.Epoch == Shape.Epoch && site.Kind != PropertySite.HitKind.ProtoGetter)
                    return site.Value;
            }
            else if (s == site.OwnShape2)
                return SlotOf(o, s, site.OwnSlot2);
        }
        return GetNamedSlow(target, site);
    }

    /// <summary>Slow-path counts, kept when the environment variable <c>BNB_JS_STATS</c> is set (Engineering-Notes).</summary>
    public static readonly bool Stats = Environment.GetEnvironmentVariable("BNB_JS_STATS") is not null;
    public static readonly Dictionary<string, long> SlowCounts = [];

    public static void Count(string what)
    {
        lock (SlowCounts)
            SlowCounts[what] = SlowCounts.GetValueOrDefault(what) + 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static JsValue GetNamedSlow(JsValue target, PropertySite site)
    {
        if (Stats)
            Count("get " + site.Key + (target.O is JsObject so ? (so.Shape == site.Shape ? " (same shape, epoch)" : so.Shape.IsDictionary ? " (dictionary)" : " (other shape)") : " (primitive)"));
        if (target.O is not JsObject o)
            return GetPrimitiveNamed(target, site);
        Shape s = o.Shape;
        if (site.Poly is { } poly)
        {
            for (int i = 0; i < poly.Length; i++)
            {
                ref var e = ref poly[i];
                if (e.Shape != s || e.Kind != PropertySite.HitKind.Own && e.Epoch != Shape.Epoch)
                    continue;
                // Every 16th hit moves the entry to the inline one: a site whose receivers are mostly of one shape
                // ends up fast, one alternating between shapes does not thrash.
                if ((++site.PolyHits & 15) == 0)
                    site.Promote(i);
                else
                {
                    if (e.Kind == PropertySite.HitKind.Own)
                        return SlotOf(o, s, e.Slot);
                    if (e.Kind == PropertySite.HitKind.ProtoGetter)
                        return ((JsFunction)e.Value.O).Call0(target);
                    return e.Value;
                }
                if (site.Kind == PropertySite.HitKind.Own)
                    return SlotOf(o, s, site.Slot);
                if (site.Kind == PropertySite.HitKind.ProtoGetter)
                    return ((JsFunction)site.Value.O).Call0(target);
                return site.Value;
            }
        }
        if (s == site.Shape && site.Kind == PropertySite.HitKind.ProtoGetter && site.Epoch == Shape.Epoch)
            return ((JsFunction)site.Value.O).Call0(target);
        return LookupAndFill(o, target, site);
    }

    static JsValue LookupAndFill(JsObject receiver, JsValue target, PropertySite site)
    {
        object key = site.Key;
        Shape s = receiver.Shape;
        bool cacheable = !s.IsDictionary && site.Caches(receiver);
        int epoch = Shape.Epoch;
        for (JsObject o = receiver; o is not null; o = o.GetPrototypeOf())
        {
            if (o.IsExoticKey(key))
            {
                cacheable = false;
                return receiver.Get(key, target);
            }
            if (!o.TryGetOwnSlot(key, out var value, out var flags))
                continue;
            bool accessor = (flags & PropertyFlags.Accessor) != 0;
            if (o == receiver)
            {
                if (accessor)
                {
                    var g = ((Accessor)value.O).Get;
                    return g is null ? JsValue.Undefined : g.Call0(target);
                }
                if (cacheable)
                    site.Fill(s, s.IndexOf(key), epoch, default, PropertySite.HitKind.Own);
                return value;
            }
            if (accessor)
            {
                var g = ((Accessor)value.O).Get;
                if (g is null)
                {
                    if (cacheable)
                        site.Fill(s, -1, epoch, JsValue.Undefined, PropertySite.HitKind.ProtoValue);
                    return JsValue.Undefined;
                }
                if (cacheable)
                    site.Fill(s, -1, epoch, new JsValue(g), PropertySite.HitKind.ProtoGetter);
                return g.Call0(target);
            }
            if (cacheable)
                site.Fill(s, -1, epoch, value, PropertySite.HitKind.ProtoValue);
            return value;
        }
        if (cacheable)
            site.Fill(s, -1, epoch, JsValue.Undefined, PropertySite.HitKind.Missing);
        return JsValue.Undefined;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static JsException ReadOfNullish(JsValue target, PropertySite site) =>
        JsException.TypeError($"Cannot read properties of {Conversions.ToDisplayString(target)} (reading '{JsFunction.NameFor(site.Key)}')").At(site.Position);

    static JsValue GetPrimitiveNamed(JsValue target, PropertySite site)
    {
        if (target.IsNullish)
            throw ReadOfNullish(target, site);
        if (target.O is string str)
        {
            if (site.Key is string k && k == "length")
                return new JsValue((double)str.Length);
            var realm = Realm.Current;
            if (site.Strings is { } cached && cached.Epoch == Shape.Epoch && cached.Realm == realm)
                return cached.Value;
            var proto = realm.StringPrototype;
            if (!Conversions.TryGetArrayIndex(site.Key as string ?? "-", out _))
            {
                int epoch = Shape.Epoch;
                for (JsObject o = proto; o is not null; o = o.GetPrototypeOf())
                {
                    if (o.IsExoticKey(site.Key))
                        break;
                    if (o.TryGetOwnSlot(site.Key, out var value, out var flags))
                    {
                        if ((flags & PropertyFlags.Accessor) != 0)
                            break;
                        var entry = site.Strings ??= new PropertySite.StringEntry();
                        (entry.Epoch, entry.Value, entry.Realm) = (epoch, value, realm);
                        return value;
                    }
                }
            }
        }
        return Operators.GetPrimitive(target, site.Key);
    }

    /// <summary><c>x.length</c>: arrays and strings first.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue GetLength(JsValue target, PropertySite site)
    {
        if (target.O is JsArray a)
            return new JsValue((double)a.Length);
        if (target.O is string s)
            return new JsValue((double)s.Length);
        return GetNamed(target, site);
    }

    /// <summary>A function's <c>this</c> as an object, or null: compiled code checks it once at entry, then reads and
    /// writes its properties through <see cref="GetNamedObject"/> and <see cref="SetNamedObject"/>, without
    /// <see cref="JsValue.ObjectOrNull"/>'s type tests at each access (JS6).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsObject ObjectOf(JsValue value) => value.ObjectOrNull;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue GetNamedObject(JsObject o, PropertySite site)
    {
        Shape s = o.Shape;
        if (s == site.Shape)
        {
            if (site.Kind == PropertySite.HitKind.Own)
                return SlotOf(o, s, site.Slot);
            if (site.Epoch == Shape.Epoch && site.Kind != PropertySite.HitKind.ProtoGetter)
                return site.Value;
        }
        else if (s == site.OwnShape2)
            return SlotOf(o, s, site.OwnSlot2);
        return GetNamedSlow(new JsValue(o), site);
    }

    // ---- named writes

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetNamedObject(JsObject o, JsValue value, PropertySite site)
    {
        Shape s = o.Shape;
        if (s == site.SetShape)
        {
            Store(ref SlotOf(o, s, site.SetSlot), value);
            return;
        }
        if (s == site.AddFrom && site.AddEpoch == Shape.Epoch)
        {
            Shape next = site.AddTo;
            int slot = s.Count;
            o.EnsureSlot(slot, s.InlineCapacity);
            o.Shape = next;
            SlotOf(o, next, slot) = value;
            return;
        }
        SetNamedSlow(new JsValue(o), value, site);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetNamed(JsValue target, JsValue value, PropertySite site)
    {
        if (target.ObjectOrNull is { } o)
        {
            Shape s = o.Shape;
            if (s == site.SetShape)
            {
                Store(ref SlotOf(o, s, site.SetSlot), value);
                return;
            }
            if (s == site.AddFrom && site.AddEpoch == Shape.Epoch)
            {
                Shape next = site.AddTo;
                int slot = s.Count;
                o.EnsureSlot(slot, s.InlineCapacity);
                o.Shape = next;
                SlotOf(o, next, slot) = value;
                return;
            }
        }
        SetNamedSlow(target, value, site);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SetNamedSlow(JsValue target, JsValue value, PropertySite site)
    {
        if (Stats)
            Count("set " + site.Key + (target.O is JsObject so && so.Shape.IsPrototype ? " (prototype)" : ""));
        if (target.O is not JsObject o)
        {
            SetOnPrimitive(target, site.Key, value, site.Strict);
            return;
        }
        Shape before = o.Shape;
        int epoch = Shape.Epoch;
        if (!o.Set(site.Key, value, target))
        {
            if (site.Strict)
                throw JsException.TypeError($"Cannot assign to read only property '{site}' of object");
            return;
        }
        Shape after = o.Shape;
        if (before.Kind != ShapeKind.Shared || o.IsExoticKey(site.Key) || !site.Caches(o))
            return;
        if (after == before)
        {
            int slot = before.IndexOf(site.Key);
            if (slot >= 0 && before.FlagsAt(slot) == PropertyFlags.Default || slot >= 0 && (before.FlagsAt(slot) & (PropertyFlags.Writable | PropertyFlags.Accessor)) == PropertyFlags.Writable)
            {
                site.SetShape = before;
                site.SetSlot = slot;
            }
        }
        else if (after.Kind == ShapeKind.Shared && after.Count == before.Count + 1 && KeyComparer.Instance.Equals(after.KeyAt(before.Count), site.Key)
            && after.FlagsAt(before.Count) == PropertyFlags.Default && Shape.Epoch == epoch && !ProxyOnChain(before.Proto))
        {
            site.AddFrom = before;
            site.AddTo = after;
            site.AddEpoch = epoch;
        }
    }

    /// <summary>Whether a proxy is on the chain from <paramref name="proto"/>: a store's add transition is then not cached,
    /// since the proxy's <c>set</c> trap, not <see cref="Shape.Epoch"/>, decides each store. Walks shapes, calling no trap.</summary>
    static bool ProxyOnChain(JsObject proto)
    {
        for (JsObject o = proto; o is not null; o = o.Shape.Proto)
            if (o.IsProxy)
                return true;
        return false;
    }

    static void SetOnPrimitive(JsValue target, object key, JsValue value, bool strict)
    {
        if (target.IsNullish)
            throw JsException.TypeError($"Cannot set properties of {Conversions.ToDisplayString(target)} (setting '{JsFunction.NameFor(key)}')");
        var proto = Realm.Current.PrototypeOfPrimitive(target);
        bool ok = target.O is string s && key is string k && (k == "length" || Conversions.TryGetArrayIndex(k, out uint i) && i < s.Length)
            ? false
            : proto.Set(key, value, target);
        if (!ok && strict)
            throw JsException.TypeError($"Cannot create property '{JsFunction.NameFor(key)}' on {Operators.TypeOf(target)} '{Conversions.ToDisplayString(target)}'");
    }

    // ---- computed (element) access

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue GetElement(JsValue target, JsValue key)
    {
        if (key.O is null)
        {
            if (target.O is JsArray a)
            {
                double d = key.D;
                uint i = (uint)d;
                if (i == d && a.TryGetDense(i, out var v))
                    return v;
            }
            else if (target.O is TypedArrayObject ta)
            {
                double d = key.D;
                uint i = (uint)d;
                return i == d && ta.TryGetFloat64(i, out double f) ? new JsValue(f) : ta.GetElementFast(d);
            }
        }
        return GetElementSlow(target, key);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static JsValue GetElementSlow(JsValue target, JsValue key)
    {
        // A hole or an index past the end of an array whose prototypes have no elements: undefined.
        if (key.O is null && target.O is JsArray hole && !hole.IsSparse && (uint)key.D == key.D && IndexSafe(hole.Shape.Proto))
            return JsValue.Undefined;
        if (Stats)
            Count("get[] " + (target.O?.GetType().Name ?? "number") + " " + (key.O?.GetType().Name ?? "number"));
        if (target.O is string s && key.O is null)
        {
            double d = key.D;
            if (d >= 0 && d < s.Length && (int)d == d)
                return new JsValue(Conversions.CharToString(s[(int)d]));
        }
        if (target.IsNullish)
            throw JsException.TypeError($"Cannot read properties of {Conversions.ToDisplayString(target)} (reading '{Conversions.ToDisplayString(key)}')");
        object k = Conversions.ToPropertyKey(key);
        return target.O is JsObject o ? o.Get(k, target) : Operators.GetPrimitive(target, k);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetElement(JsValue target, JsValue key, JsValue value, bool strict)
    {
        if (key.O is null)
        {
            if (target.O is JsArray a)
            {
                double d = key.D;
                uint i = (uint)d;
                if (i == d && a.TrySetDense(i, value))
                    return;
            }
            else if (target.O is TypedArrayObject ta)
            {
                double d = key.D;
                uint i = (uint)d;
                if (!(i == d && value.O is null && ta.TrySetFloat64(i, value.D)))
                    ta.SetElementFast(d, value);
                return;
            }
        }
        SetElementSlow(target, key, value, strict);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SetElementSlow(JsValue target, JsValue key, JsValue value, bool strict)
    {
        if (Stats)
            Count("set[] " + (target.O?.GetType().Name ?? "number") + " " + (key.O?.GetType().Name ?? "number"));
        if (target.IsNullish)
            throw JsException.TypeError($"Cannot set properties of {Conversions.ToDisplayString(target)} (setting '{Conversions.ToDisplayString(key)}')");
        if (key.O is null && target.O is JsArray a && !a.IsSparse && a.IsExtensible())
        {
            double d = key.D;
            uint i = (uint)d;
            if (i == d && IndexSafe(a.Shape.Proto) && a.TryFillDense(i, value))
                return;
            if (i == d && i < uint.MaxValue && IndexSafe(a.Shape.Proto) && (i >= a.Length || i < a.Items.Length && a.Items[i].IsHole))
            {
                if (i == a.Length)
                {
                    a.Push(value);
                    return;
                }
                if (i < (uint)a.Items.Length + 1024)
                {
                    a.DefineOwnProperty(Conversions.IndexToString(i), PropertyDescriptor.Data(value, PropertyFlags.Default));
                    return;
                }
            }
        }
        object k = Conversions.ToPropertyKey(key);
        if (target.O is JsObject o)
        {
            if (!o.Set(k, value, target) && strict)
                throw JsException.TypeError($"Cannot assign to read only property '{JsFunction.NameFor(k)}' of object");
        }
        else
            SetOnPrimitive(target, k, value, strict);
    }

    // Weak: a thread's cache must not keep a realm alive (one per thread that ran script) once its page is gone.
    [ThreadStatic] static WeakReference<JsObject> safeProto;
    [ThreadStatic] static int safeEpoch;

    /// <summary>Whether no object on the chain from <paramref name="proto"/> has an array-index property, so a new
    /// element can be stored directly (no setter or read-only element to honour).</summary>
    static bool IndexSafe(JsObject proto)
    {
        if (safeEpoch == Shape.Epoch && safeProto is not null && safeProto.TryGetTarget(out JsObject safe) && safe == proto)
            return true;
        int epoch = Shape.Epoch;
        for (JsObject o = proto; o is not null; o = o.GetPrototypeOf())
        {
            if (o.IsProxy)
                return false;
            if (o is JsArray arr && arr.Length != 0)
                return false;
            if (o is PrimitiveObject { Primitive.O: string text } && text.Length > 0)
                return false;
            if (o.GetType() != typeof(JsObject) && o is not RealmObjectPrototype && o is not JsArray && o is not Preset2 && o is not JsFunction && o is not PrimitiveObject)
                return false;
            foreach (var key in o.OwnPropertyKeys())
                if (key is string s && Conversions.TryGetArrayIndex(s, out _))
                    return false;
        }
        if (safeProto is null)
            safeProto = new WeakReference<JsObject>(proto);
        else
            safeProto.SetTarget(proto);
        safeEpoch = epoch;
        return true;
    }

    public static bool DeleteMember(JsValue target, object key, bool strict)
    {
        var o = Conversions.ToObject(target);
        bool ok = o.Delete(key);
        if (!ok && strict)
            throw JsException.TypeError($"Cannot delete property '{JsFunction.NameFor(key)}'");
        return ok;
    }

    public static bool DeleteElement(JsValue target, JsValue key, bool strict)
    {
        var o = Conversions.ToObject(target);
        return DeleteMember(new JsValue(o), Conversions.ToPropertyKey(key), strict);
    }

    public static object ToPropertyKey(JsValue key) => Conversions.ToPropertyKey(key);

    /// <summary>The key of <c>base[key]</c> in a compound assignment or update: the base checked first, the key
    /// converted once, a number kept as one for <see cref="GetElement"/> and <see cref="SetElement"/>.</summary>
    public static JsValue ElementKey(JsValue target, JsValue key)
    {
        if (target.IsNullish)
            CheckCoercible(target, Conversions.ToDisplayString(key));
        return key.O is null ? key : new JsValue(Conversions.ToPropertyKey(key));
    }

    /// <summary>RequireObjectCoercible for a member expression's base, before its key is evaluated.</summary>
    public static JsValue CheckCoercible(JsValue v, string what)
    {
        if (v.IsNullish)
            throw JsException.TypeError($"Cannot read properties of {Conversions.ToDisplayString(v)} (reading '{what}')");
        return v;
    }
}
