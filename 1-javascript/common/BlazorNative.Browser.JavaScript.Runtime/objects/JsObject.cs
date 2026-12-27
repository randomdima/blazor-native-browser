using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// An ordinary JavaScript object: a <see cref="Shape"/> naming its properties, inline slots when it is a preset
/// (<see cref="PresetObjects"/>), and <see cref="Overflow"/> for the rest. Exotic objects (arrays, functions, wrappers,
/// and later host objects such as the DOM's wrappers, Browser-Plan §3.7) derive from it and override the internal
/// methods (ECMA-262 §10.1) where they differ.
/// </summary>
public class JsObject
{
    public Shape Shape;
    /// <summary>Slots from the shape's inline capacity on; null until needed.</summary>
    public JsValue[] Overflow;
    /// <summary>What few objects need (root shapes of a prototype, private elements), kept apart so every object is two
    /// references and its slots.</summary>
    private protected Extras extras;

    private protected virtual Extras NewExtras() => new();

    private protected class Extras
    {
        public Shape[] RootShapes;
        public PrivateElement[] Privates;
        public int PrivateCount;
    }

    /// <summary>When the object is a prototype: the root shape of objects inheriting from it, per inline capacity.</summary>
    internal Shape[] RootShapes
    {
        get => extras?.RootShapes;
        set => (extras ??= NewExtras()).RootShapes = value;
    }

    public JsObject(Shape shape) => Shape = shape;

    public JsObject(JsObject proto) : this(Shape.Root(proto, 0)) { }

    /// <summary>The tag <c>Object.prototype.toString</c> reports when there is no <c>@@toStringTag</c>.</summary>
    public virtual string BuiltinTag => "Object";

    public virtual bool IsCallable => false;
    public virtual bool IsConstructor => false;
    /// <summary>An Array exotic object, or a proxy for one (IsArray).</summary>
    public virtual bool IsArray => false;

    /// <summary>Whether the object holds <paramref name="key"/> outside its shape (an array's elements and length): inline
    /// caches are not filled for it.</summary>
    public virtual bool IsExoticKey(object key) => false;

    /// <summary>The object's own slot <paramref name="i"/> under a shared or prototype shape.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref JsValue SlotRef(int i)
    {
        int capacity = Shape.InlineCapacity;
        if (i < capacity)
            return ref Unsafe.As<Preset2>(this).Inline(i);
        return ref Overflow[i - capacity];
    }

    /// <summary>Makes a closure's own properties if they are not made yet (<see cref="ShapeKind.Closure"/>): before
    /// anything that adds, changes, removes or lists the object's properties.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void SettleClosure()
    {
        if (Shape.Kind == ShapeKind.Closure)
            Unsafe.As<ScriptFunction>(this).Settle();
    }

    // ---- [[GetPrototypeOf]], [[SetPrototypeOf]], [[IsExtensible]], [[PreventExtensions]]

    public virtual JsObject GetPrototypeOf() => Shape.Proto;

    public virtual bool SetPrototypeOf(JsObject proto)
    {
        if (proto == Shape.Proto)
            return true;
        if (!IsExtensible())
            return false;
        for (JsObject p = proto; p is not null; p = p.Shape.Proto)
            if (p == this)
                return false;
        SetPrototypeUnchecked(proto);
        return true;
    }

    internal void SetPrototypeUnchecked(JsObject proto)
    {
        SettleClosure();
        if (Shape.IsDictionary)
            Shape.SetDictionaryProto(proto);
        else
            Shape = Shape.WithProto(proto);
        Shape.Epoch++;
    }

    public virtual bool IsExtensible() => Shape.Extensible;

    public virtual bool PreventExtensions()
    {
        ToDictionary();
        Shape.Extensible = false;
        Shape.Epoch++;
        return true;
    }

    // ---- own properties

    /// <summary>The own property's stored value (an <see cref="Accessor"/> for an accessor) and attributes.</summary>
    public virtual bool TryGetOwnSlot(object key, out JsValue value, out PropertyFlags flags) => OrdinaryTryGetOwnSlot(key, out value, out flags);

    protected bool OrdinaryTryGetOwnSlot(object key, out JsValue value, out PropertyFlags flags)
    {
        Shape s = Shape;
        if (s.IsDictionary)
        {
            if (s.Map.TryFind(key, out int e))
            {
                ref var entry = ref s.Map.At(e);
                value = entry.Value;
                flags = entry.Flags;
                return true;
            }
        }
        else
        {
            int i = s.IndexOf(key);
            if (i >= 0)
            {
                value = SlotRef(i);
                flags = s.FlagsAt(i);
                return true;
            }
        }
        value = default;
        flags = 0;
        return false;
    }

    public bool GetOwnProperty(object key, out PropertyDescriptor desc)
    {
        if (TryGetOwnSlot(key, out var value, out var flags))
        {
            desc = PropertyDescriptor.FromSlot(value, flags);
            return true;
        }
        desc = default;
        return false;
    }

    public bool HasOwnProperty(object key) => TryGetOwnSlot(key, out _, out _);

    /// <summary>[[DefineOwnProperty]]: ValidateAndApplyPropertyDescriptor over the object's storage.</summary>
    public virtual bool DefineOwnProperty(object key, in PropertyDescriptor desc) => OrdinaryDefineOwnProperty(key, desc);

    protected bool OrdinaryDefineOwnProperty(object key, in PropertyDescriptor desc)
    {
        SettleClosure();
        Shape s = Shape;
        int at;
        JsValue current;
        PropertyFlags flags;
        if (s.IsDictionary)
        {
            if (!s.Map.TryFind(key, out at))
                return AddNew(key, desc);
            current = s.Map.At(at).Value;
            flags = s.Map.At(at).Flags;
        }
        else
        {
            at = s.IndexOf(key);
            if (at < 0)
                return AddNew(key, desc);
            current = SlotRef(at);
            flags = s.FlagsAt(at);
        }
        if (!ValidateChange(desc, current, flags, out JsValue value, out PropertyFlags newFlags))
            return false;
        if (s.IsDictionary)
        {
            ref var entry = ref s.Map.At(at);
            entry.Value = value;
            entry.Flags = newFlags;
        }
        else
        {
            if (newFlags != flags)
                Shape = s.WithFlags(at, newFlags);
            SlotRef(at) = value;
        }
        if (Shape.IsPrototype)
            Shape.Epoch++;
        return true;
    }

    bool AddNew(object key, in PropertyDescriptor desc)
    {
        if (!IsExtensible())
            return false;
        if (desc.IsAccessor)
            AddProperty(key, new JsValue(new Accessor(desc.Get, desc.Set)), desc.ToFlags());
        else
            AddProperty(key, desc.Has(PropertyDescriptor.Fields.Value) ? desc.Value : JsValue.Undefined, desc.ToFlags());
        return true;
    }

    /// <summary>ValidateAndApplyPropertyDescriptor's checks and result for an existing property: the new stored value and flags.</summary>
    internal static bool ValidateChange(in PropertyDescriptor desc, JsValue current, PropertyFlags flags, out JsValue value, out PropertyFlags newFlags)
    {
        bool isAccessor = (flags & PropertyFlags.Accessor) != 0;
        value = current;
        newFlags = flags;
        if ((flags & PropertyFlags.Configurable) == 0)
        {
            if (desc.Has(PropertyDescriptor.Fields.Configurable) && desc.Configurable)
                return false;
            if (desc.Has(PropertyDescriptor.Fields.Enumerable) && desc.Enumerable != ((flags & PropertyFlags.Enumerable) != 0))
                return false;
            if (!desc.IsGeneric && desc.IsAccessor != isAccessor)
                return false;
            if (isAccessor)
            {
                var acc = (Accessor)current.O;
                if (desc.Has(PropertyDescriptor.Fields.Get) && desc.Get != acc.Get)
                    return false;
                if (desc.Has(PropertyDescriptor.Fields.Set) && desc.Set != acc.Set)
                    return false;
            }
            else if ((flags & PropertyFlags.Writable) == 0)
            {
                if (desc.Has(PropertyDescriptor.Fields.Writable) && desc.Writable)
                    return false;
                if (desc.Has(PropertyDescriptor.Fields.Value) && !Operators.SameValue(desc.Value, current))
                    return false;
            }
        }
        PropertyFlags kept = flags & (PropertyFlags.Enumerable | PropertyFlags.Configurable);
        if (!desc.IsGeneric && desc.IsAccessor != isAccessor)
        {
            if (desc.IsAccessor)
            {
                newFlags = kept | PropertyFlags.Accessor;
                value = new JsValue(new Accessor(desc.Get, desc.Set));
            }
            else
            {
                newFlags = kept | (desc.Has(PropertyDescriptor.Fields.Writable) && desc.Writable ? PropertyFlags.Writable : 0);
                value = desc.Has(PropertyDescriptor.Fields.Value) ? desc.Value : JsValue.Undefined;
            }
        }
        else if (isAccessor)
        {
            var acc = (Accessor)current.O;
            value = new JsValue(new Accessor(desc.Has(PropertyDescriptor.Fields.Get) ? desc.Get : acc.Get, desc.Has(PropertyDescriptor.Fields.Set) ? desc.Set : acc.Set));
        }
        else
        {
            if (desc.Has(PropertyDescriptor.Fields.Value))
                value = desc.Value;
            if (desc.Has(PropertyDescriptor.Fields.Writable))
                newFlags = desc.Writable ? newFlags | PropertyFlags.Writable : newFlags & ~PropertyFlags.Writable;
        }
        if (desc.Has(PropertyDescriptor.Fields.Enumerable))
            newFlags = desc.Enumerable ? newFlags | PropertyFlags.Enumerable : newFlags & ~PropertyFlags.Enumerable;
        if (desc.Has(PropertyDescriptor.Fields.Configurable))
            newFlags = desc.Configurable ? newFlags | PropertyFlags.Configurable : newFlags & ~PropertyFlags.Configurable;
        return true;
    }

    /// <summary>Adds a property the object does not have; the caller has checked extensibility.</summary>
    public void AddProperty(object key, JsValue value, PropertyFlags flags)
    {
        SettleClosure();
        Shape s = Shape;
        if (s.IsDictionary)
        {
            s.Map.Add(key, value, flags);
            if (s.IsPrototype)
                Shape.Epoch++;
            return;
        }
        if (s.Count >= Shape.MaxShared)
        {
            ToDictionary();
            Shape.Map.Add(key, value, flags);
            return;
        }
        Shape next = s.With(key, flags);
        int i = s.Count;
        EnsureSlot(i, s.InlineCapacity);
        Shape = next;
        SlotRef(i) = value;
        if (next.IsPrototype)
            Shape.Epoch++;
    }

    /// <summary>Room for slot <paramref name="i"/> in <see cref="Overflow"/>, if it is not inline.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void EnsureSlot(int i, int capacity)
    {
        int o = i - capacity;
        if (o >= 0 && (Overflow is null || o >= Overflow.Length))
            GrowOverflow(o);
    }

    void GrowOverflow(int o)
    {
        if (Overflow is null)
            Overflow = new JsValue[Math.Max(4, o + 1)];
        else
            Array.Resize(ref Overflow, Math.Max(Overflow.Length * 2, o + 1));
    }

    /// <summary>A data property's value, created or replaced without checks: for built-ins setting up their objects.</summary>
    public void FastSet(object key, JsValue value, PropertyFlags flags = PropertyFlags.Hidden)
    {
        SettleClosure();
        if (!Shape.IsDictionary && Shape.IndexOf(key) is int i and >= 0 && Shape.FlagsAt(i) == flags)
            SlotRef(i) = value;
        else if (HasOwnProperty(key))
            DefineOwnProperty(key, PropertyDescriptor.Data(value, flags));
        else
            AddProperty(key, value, flags);
    }

    public virtual bool Delete(object key) => OrdinaryDelete(key);

    protected bool OrdinaryDelete(object key)
    {
        SettleClosure();
        Shape s = Shape;
        if (s.IsDictionary)
        {
            if (!s.Map.TryFind(key, out int e))
                return true;
            if ((s.Map.At(e).Flags & PropertyFlags.Configurable) == 0)
                return false;
            s.Map.Remove(e);
            if (s.IsPrototype)
                Shape.Epoch++;
            return true;
        }
        int i = s.IndexOf(key);
        if (i < 0)
            return true;
        if ((s.FlagsAt(i) & PropertyFlags.Configurable) == 0)
            return false;
        if (i == s.Count - 1)
        {
            SlotRef(i) = default;
            Shape = s.WithoutLast();
        }
        else
        {
            ToDictionary();
            Shape.Map.TryFind(key, out int e);
            Shape.Map.Remove(e);
        }
        if (Shape.IsPrototype)
            Shape.Epoch++;
        return true;
    }

    /// <summary>Moves the properties into a <see cref="PropertyMap"/>: after deletes, attribute churn or
    /// <c>preventExtensions</c>, and past <see cref="Shape.MaxShared"/> properties.</summary>
    internal void ToDictionary()
    {
        SettleClosure();
        Shape s = Shape;
        if (s.IsDictionary)
            return;
        Shape d = Shape.NewDictionary(s.Proto, s.InlineCapacity);
        for (int i = 0; i < s.Count; i++)
            d.Map.Add(s.KeyAt(i), SlotRef(i), s.FlagsAt(i));
        for (int i = 0; i < s.InlineCapacity; i++)
            Unsafe.As<Preset2>(this).Inline(i) = default;
        Overflow = null;
        if (s.IsPrototype)
            d = d.AsPrototype();
        Shape = d;
        Shape.Epoch++;
    }

    /// <summary>Gives the object [[IsHTMLDDA]] (Annex B §B.3.6): for a host's <c>document.all</c>.</summary>
    public void MarkHtmlDda()
    {
        ToDictionary();
        Shape.HtmlDda = true;
    }

    /// <summary>Marks the object as some shape's prototype: from now on every change to it bumps <see cref="Shape.Epoch"/>.</summary>
    internal void BecomePrototype()
    {
        SettleClosure();
        if (!Shape.IsPrototype)
            Shape = Shape.AsPrototype();
    }

    /// <summary>[[OwnPropertyKeys]]: array indices ascending, then strings, then symbols, each in creation order.</summary>
    public virtual List<object> OwnPropertyKeys()
    {
        SettleClosure();
        Shape s = Shape;
        var keys = new List<object>(s.IsDictionary ? s.Map.Count : s.Count);
        List<uint> indices = null;
        List<object> symbols = null;
        if (!HasOrdinaryKeys)
        {
            AddIndexKeys(indices = []);
            AddVirtualKeys(keys);
        }
        if (s.IsDictionary)
        {
            for (int i = 0; i < s.Map.Capacity; i++)
                if (s.Map.At(i).Key is { } key)
                    Classify(key, ref indices, keys, ref symbols);
        }
        else
        {
            for (int i = 0; i < s.Count; i++)
                Classify(s.KeyAt(i), ref indices, keys, ref symbols);
        }
        if (indices is { Count: > 0 })
        {
            indices.Sort();
            keys.InsertRange(0, indices.ConvertAll<object>(Conversions.IndexToString));
        }
        if (symbols is not null)
            keys.AddRange(symbols);
        return keys;
    }

    /// <summary>Whether the object's own keys are all in its shape, as an ordinary object's: false for objects with
    /// elements, virtual or trapped keys (<see cref="AddIndexKeys"/>, <see cref="AddVirtualKeys"/>, <see cref="OwnPropertyKeys"/>
    /// or <see cref="TryGetOwnSlot"/> overridden), whose key lists are never cached per shape.</summary>
    public virtual bool HasOrdinaryKeys => true;

    /// <summary>The own enumerable string keys in [[OwnPropertyKeys]] order, shared by every object of the shape, or null
    /// when they are not cacheable (a dictionary shape, keys outside the shape). Callers do not change the array.</summary>
    public string[] CachedEnumerableOwnKeys() => CachedEnumerableOwnKeys(out _);

    /// <inheritdoc cref="CachedEnumerableOwnKeys()"/>
    /// <param name="symbols">Whether the object has symbol keys too, which the array leaves out.</param>
    public string[] CachedEnumerableOwnKeys(out bool symbols)
    {
        Shape s = Shape;
        symbols = false;
        if (s.IsDictionary || !HasOrdinaryKeys)
            return null;
        if (s.EnumerableOwnKeys is null)
        {
            var keys = new List<string>();
            foreach (object key in OwnPropertyKeys())
            {
                if (key is not string k)
                    s.OwnSymbolKeys = true;
                else if (TryGetOwnSlot(k, out _, out var flags) && (flags & PropertyFlags.Enumerable) != 0)
                    keys.Add(k);
            }
            s.EnumerableOwnKeys = keys.ToArray();
        }
        symbols = s.OwnSymbolKeys;
        return s.EnumerableOwnKeys;
    }

    static void Classify(object key, ref List<uint> indices, List<object> strings, ref List<object> symbols)
    {
        if (key is string s)
        {
            if (Conversions.TryGetArrayIndex(s, out uint index))
                (indices ??= []).Add(index);
            else
                strings.Add(s);
        }
        else
            (symbols ??= []).Add(key);
    }

    /// <summary>Exotic objects' element indices held outside the shape.</summary>
    protected virtual void AddIndexKeys(List<uint> indices) { }

    /// <summary>Exotic objects' string keys held outside the shape, listed before the shape's own (an array's <c>length</c>).</summary>
    protected virtual void AddVirtualKeys(List<object> strings) { }

    // ---- [[HasProperty]], [[Get]], [[Set]]

    /// <summary>Whether the object is a Proxy (<see cref="ProxyCore"/>). A walk up the prototype chain hands over to a
    /// proxy's own [[HasProperty]], [[Get]] or [[Set]] where it meets one, as OrdinaryGet calls the parent's.</summary>
    internal bool IsProxy => Shape == ProxyCore.ProxyShape;

    /// <summary>A proxy or a typed array: a prototype walk hands over to its own [[HasProperty]], [[Get]] or [[Set]],
    /// since a typed array answers every numeric key itself instead of passing it up the chain.</summary>
    bool OwnsChainWalk => IsProxy || this is TypedArrayObject;

    public virtual bool HasProperty(object key)
    {
        for (JsObject o = this; ;)
        {
            if (o.TryGetOwnSlot(key, out _, out _))
                return true;
            o = o.GetPrototypeOf();
            if (o is null)
                return false;
            if (o.OwnsChainWalk)
                return o.HasProperty(key);
        }
    }

    public JsValue Get(object key) => Get(key, new JsValue(this));

    public virtual JsValue Get(object key, JsValue receiver)
    {
        for (JsObject o = this; ;)
        {
            if (o.TryGetOwnSlot(key, out var value, out var flags))
            {
                if ((flags & PropertyFlags.Accessor) == 0)
                    return value;
                var getter = ((Accessor)value.O).Get;
                return getter is null ? JsValue.Undefined : getter.Call0(receiver);
            }
            o = o.GetPrototypeOf();
            if (o is null)
                return JsValue.Undefined;
            if (o.OwnsChainWalk)
                return o.Get(key, receiver);
        }
    }

    public bool Set(object key, JsValue value) => Set(key, value, new JsValue(this));

    /// <summary>[[Set]] (OrdinarySet): false when the assignment fails; strict code then throws.</summary>
    public virtual bool Set(object key, JsValue value, JsValue receiver)
    {
        for (JsObject o = this; o is not null; o = o.GetPrototypeOf())
        {
            if (o != this && o.OwnsChainWalk)
                return o.Set(key, value, receiver);
            if (o.TryGetOwnSlot(key, out var current, out var flags))
            {
                if ((flags & PropertyFlags.Accessor) != 0)
                {
                    var setter = ((Accessor)current.O).Set;
                    if (setter is null)
                        return false;
                    setter.Call1(receiver, value);
                    return true;
                }
                if ((flags & PropertyFlags.Writable) == 0)
                    return false;
                break;
            }
        }
        if (receiver.O is not JsObject target)
            return false;
        if (target.TryGetOwnSlot(key, out _, out var existing))
        {
            if ((existing & (PropertyFlags.Accessor | PropertyFlags.Writable)) != PropertyFlags.Writable)
                return false;
            return target.DefineOwnProperty(key, new PropertyDescriptor { Value = value, Present = PropertyDescriptor.Fields.Value });
        }
        return target.DefineOwnProperty(key, PropertyDescriptor.Data(value, PropertyFlags.Default));
    }

    /// <summary>CreateDataProperty.</summary>
    public bool CreateDataProperty(object key, JsValue value) => DefineOwnProperty(key, PropertyDescriptor.Data(value, PropertyFlags.Default));

    // ---- private elements (#x)

    public struct PrivateElement
    {
        public PrivateName Name;
        /// <summary>A field's value, a method's function, or an <see cref="Accessor"/>.</summary>
        public JsValue Value;
        public PrivateKind Kind;
    }

    public enum PrivateKind : byte { Field, Method, Accessor }

    public int FindPrivate(PrivateName name)
    {
        var e = extras;
        if (e is null)
            return -1;
        for (int i = 0; i < e.PrivateCount; i++)
            if (e.Privates[i].Name == name)
                return i;
        return -1;
    }

    public ref PrivateElement PrivateAt(int i) => ref extras.Privates[i];

    public void AddPrivate(PrivateName name, JsValue value, PrivateKind kind)
    {
        var e = extras ??= NewExtras();
        if (e.Privates is null)
            e.Privates = new PrivateElement[4];
        else if (e.PrivateCount == e.Privates.Length)
            Array.Resize(ref e.Privates, e.PrivateCount * 2);
        e.Privates[e.PrivateCount++] = new PrivateElement { Name = name, Value = value, Kind = kind };
    }
}
