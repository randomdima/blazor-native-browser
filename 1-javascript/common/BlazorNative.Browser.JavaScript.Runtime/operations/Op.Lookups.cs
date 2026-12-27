using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Property access through the receiver's shape's <see cref="ShapeLookups"/>: keyed access, and named access at
/// sites whose inline caches do not hold.</summary>
public static partial class Op
{
    /// <summary>Whether <paramref name="o"/> holds <paramref name="key"/> in its shape or not at all, so that
    /// [[GetOwnProperty]] of the key is a lookup in its shape. Asked of the object at every access: a shape can be shared
    /// by an exotic object and an ordinary one (an array and <c>Object.create(Array.prototype)</c>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool InShape(JsObject o, object key) => o.HasOrdinaryKeys || o is JsArray or PrimitiveObject or TypedArrayObject && !o.IsExoticKey(key);

    /// <summary>The shape's lookups, made at the second access that wants them: most shapes a page makes are passed
    /// through once.</summary>
    static ShapeLookups.Entry EntryFor(Shape s, object key)
    {
        if (s.Lookups is not { } lookups)
        {
            if (!s.LookedUp)
            {
                s.LookedUp = true;
                return null;
            }
            s.Lookups = lookups = new ShapeLookups();
        }
        return lookups.FindOrAdd(key);
    }

    /// <summary>[[Get]] of <paramref name="key"/> with the object as its receiver.</summary>
    internal static JsValue GetByKey(JsObject o, object key)
    {
        Shape s = o.Shape;
        if (s.Lookups is { } lookups && lookups.Find(key) is { } e && InShape(o, key))
        {
            var kind = e.Kind;
            if (kind == PropertySite.HitKind.Own)
                return SlotOf(o, s, e.Slot);
            if (kind != PropertySite.HitKind.None && e.Epoch == Shape.Epoch)
                return kind == PropertySite.HitKind.ProtoGetter ? Unsafe.As<JsFunction>(e.Value.O).Call0(new JsValue(o)) : e.Value;
        }
        return LookUpAndGet(o, s, key);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static JsValue LookUpAndGet(JsObject receiver, Shape s, object key)
    {
        if (s.Kind == ShapeKind.Closure && ScriptFunction.IsUnsettledKey(key))
        {
            // Its shape does not hold its own properties until they are made: nothing it says of them may be kept.
            Unsafe.As<ScriptFunction>(receiver).Settle();
            s = receiver.Shape;
        }
        if (s.IsDictionary || !InShape(receiver, key))
            return receiver.Get(key);
        if (Stats)
            Count("lookup get " + (s.Lookups?.Find(key) is not { } old ? "new" : old.Kind == PropertySite.HitKind.None ? "store only" : "epoch"));
        int slot = s.IndexOf(key);
        if (slot >= 0)
        {
            if ((s.FlagsAt(slot) & PropertyFlags.Accessor) != 0)
                return receiver.Get(key);
            FillOwn(s, key, slot);
            return SlotOf(receiver, s, slot);
        }
        var kind = PropertySite.HitKind.Missing;
        JsValue value = JsValue.Undefined;
        for (JsObject o = s.Proto; o is not null; o = o.Shape.Proto)
        {
            if (!InShape(o, key))
                return receiver.Get(key);
            if (!o.TryGetOwnSlot(key, out var found, out var flags))
                continue;
            if ((flags & PropertyFlags.Accessor) == 0)
                (kind, value) = (PropertySite.HitKind.ProtoValue, found);
            else if (((Accessor)found.O).Get is { } getter)
                (kind, value) = (PropertySite.HitKind.ProtoGetter, new JsValue(getter));
            else
                kind = PropertySite.HitKind.ProtoValue;
            break;
        }
        if (EntryFor(s, key) is { } e)
        {
            e.Value = value;
            e.Epoch = Shape.Epoch;
            e.Kind = kind;
        }
        return kind == PropertySite.HitKind.ProtoGetter ? Unsafe.As<JsFunction>(value.O).Call0(new JsValue(receiver)) : value;
    }

    static void FillOwn(Shape s, object key, int slot)
    {
        if (EntryFor(s, key) is not { } e)
            return;
        e.Slot = slot;
        e.Writable = (s.FlagsAt(slot) & (PropertyFlags.Writable | PropertyFlags.Accessor)) == PropertyFlags.Writable;
        e.Kind = PropertySite.HitKind.Own;
    }

    /// <summary>[[Set]] of <paramref name="key"/> with the object as its receiver: false when the assignment fails.</summary>
    internal static bool SetByKey(JsObject o, object key, JsValue value)
    {
        Shape s = o.Shape;
        // A write to an object used as a prototype bumps the epoch, so only shared shapes store through the cache.
        if (s.Lookups is { } lookups && s.Kind == ShapeKind.Shared && lookups.Find(key) is { } e && InShape(o, key))
        {
            if (e.Kind == PropertySite.HitKind.Own)
            {
                if (e.Writable)
                {
                    Store(ref SlotOf(o, s, e.Slot), value);
                    return true;
                }
            }
            else if (e.StoreEpoch == Shape.Epoch && e.Store is { } store)
            {
                if (store is Shape next)
                    AddSlot(o, s, next, value);
                else
                    Unsafe.As<JsFunction>(store).Call1(new JsValue(o), value);
                return true;
            }
        }
        if (s.Kind == ShapeKind.Closure)
        {
            Unsafe.As<ScriptFunction>(o).Settle();
            return SetByKey(o, key, value);
        }
        return LookUpAndSet(o, key, value, null);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void AddSlot(JsObject o, Shape s, Shape next, JsValue value)
    {
        int slot = s.Count;
        o.EnsureSlot(slot, s.InlineCapacity);
        o.Shape = next;
        SlotOf(o, next, slot) = value;
    }

    /// <summary>[[Set]] by a lookup, kept in <paramref name="site"/>'s inline cache, or without one in the shape's lookups.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool LookUpAndSet(JsObject receiver, object key, JsValue value, PropertySite site)
    {
        Shape s = receiver.Shape;
        if (s.Kind != ShapeKind.Shared || !InShape(receiver, key))
            return receiver.Set(key, value);
        if (Stats && site is null)
            Count("lookup set " + (s.Lookups?.Find(key) is not { } old ? "new" : old.StoreEpoch < 0 ? "read only" : "epoch"));
        int slot = s.IndexOf(key);
        if (slot >= 0)
        {
            if ((s.FlagsAt(slot) & (PropertyFlags.Writable | PropertyFlags.Accessor)) != PropertyFlags.Writable)
                return receiver.Set(key, value);
            if (site is null)
                FillOwn(s, key, slot);
            else if (site.Caches(receiver))
                (site.SetShape, site.SetSlot) = (s, slot);
            Store(ref SlotOf(receiver, s, slot), value);
            return true;
        }
        bool adds = ChainAllowsAdd(s.Proto, key, out JsFunction setter) && s.Count < Shape.MaxShared;
        if (!adds && setter is null)
            return receiver.Set(key, value);
        Shape next = adds ? s.With(key, PropertyFlags.Default) : null;
        if (site is null)
        {
            if (EntryFor(s, key) is { } e)
            {
                e.Store = adds ? next : setter;
                e.StoreEpoch = Shape.Epoch;
            }
        }
        else if (adds && site.Caches(receiver))
            (site.AddFrom, site.AddTo, site.AddEpoch) = (s, next, Shape.Epoch);
        if (adds)
            AddSlot(receiver, s, next, value);
        else
            setter.Call1(new JsValue(receiver), value);
        return true;
    }

    /// <summary>Whether assigning <paramref name="key"/> to an object without it adds it, by the chain from
    /// <paramref name="proto"/>: no accessor (its setter, if any, is given), read-only property or exotic object answers
    /// first. Runs no script.</summary>
    static bool ChainAllowsAdd(JsObject proto, object key, out JsFunction setter)
    {
        setter = null;
        for (JsObject o = proto; o is not null; o = o.Shape.Proto)
        {
            if (!InShape(o, key))
                return false;
            if (!o.TryGetOwnSlot(key, out var found, out var flags))
                continue;
            if ((flags & PropertyFlags.Accessor) == 0)
                return (flags & PropertyFlags.Writable) != 0;
            setter = ((Accessor)found.O).Set;
            return false;
        }
        return true;
    }
}
