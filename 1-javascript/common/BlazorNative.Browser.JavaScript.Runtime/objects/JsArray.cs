using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// An Array exotic object (ECMA-262 §10.4.2). Elements are dense in <see cref="Items"/> (absent ones are
/// <see cref="JsValue.Hole"/>) until an element gets non-default attributes, the array grows far past its storage, or
/// <c>length</c> is made read-only: then it is <see cref="IsSparse"/> and its elements are ordinary properties.
/// </summary>
public sealed class JsArray : JsObject
{
    /// <summary>Dense elements: index <c>i</c> below <see cref="Length"/> is present unless it holds a hole; slots at or
    /// beyond <see cref="Length"/> are holes.</summary>
    public JsValue[] Items;
    public uint Length;
    bool lengthReadOnly;

    public JsArray(Shape shape, int capacity = 0) : base(shape)
    {
        Items = capacity == 0 ? [] : NewItems(capacity);
    }

    public JsArray(Shape shape, JsValue[] items) : base(shape)
    {
        Items = items;
        Length = (uint)items.Length;
    }

    public bool IsSparse { get; private set; }
    public override string BuiltinTag => "Array";
    public override bool IsArray => true;

    static JsValue[] NewItems(int capacity)
    {
        var items = new JsValue[capacity];
        Array.Fill(items, JsValue.Hole);
        return items;
    }

    /// <summary>The element at a dense index, or false for a hole, an index out of range or a sparse array.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetDense(uint i, out JsValue value)
    {
        if (i < Length && i < (uint)Items.Length)
        {
            value = Items[i];
            return !value.IsHole;
        }
        value = default;
        return false;
    }

    /// <summary>Stores an element of a dense, extensible array whose prototype chain has no setters for indices (the
    /// caller's check); false when it must take the generic path.</summary>
    public bool TrySetDense(uint i, JsValue value)
    {
        if (IsSparse)
            return false;
        if (i < Length && i < (uint)Items.Length && !Items[i].IsHole)
        {
            Op.Store(ref Items[i], value);
            if (Shape.IsPrototype)
                Shape.Epoch++;
            return true;
        }
        return false;
    }

    /// <summary>Fills a hole, or a slot of the storage past <see cref="Length"/>: for a dense array whose prototypes have
    /// no elements (the caller's check), so no setter or read-only element can be in the way.</summary>
    public bool TryFillDense(uint i, JsValue value)
    {
        if (IsSparse || lengthReadOnly || i >= (uint)Items.Length || !Items[i].IsHole || !Shape.Extensible || Shape.IsPrototype)
            return false;
        Items[i] = value;
        if (i >= Length)
            Length = i + 1;
        return true;
    }

    public void Push(JsValue value)
    {
        if (IsSparse || lengthReadOnly || Length >= (uint)Items.Length && Length >= int.MaxValue / 2)
        {
            Set(Conversions.IndexToString(Length), value);
            return;
        }
        if (Length == Items.Length)
            Grow((int)Length + 1);
        Items[Length++] = value;
    }

    void Grow(int needed)
    {
        int old = Items.Length;
        int size = Math.Max(needed, Math.Max(4, old * 2));
        Array.Resize(ref Items, size);
        Array.Fill(Items, JsValue.Hole, old, size - old);
    }

    public override bool HasOrdinaryKeys => false;

    public override bool IsExoticKey(object key) => key is string s && (s == "length" || Conversions.TryGetArrayIndex(s, out _));

    public override bool TryGetOwnSlot(object key, out JsValue value, out PropertyFlags flags)
    {
        if (key is string s)
        {
            if (!IsSparse && Conversions.TryGetArrayIndex(s, out uint index))
            {
                flags = PropertyFlags.Default;
                return TryGetDense(index, out value);
            }
            if (s == "length")
            {
                value = new JsValue((double)Length);
                flags = lengthReadOnly ? 0 : PropertyFlags.Writable;
                return true;
            }
        }
        return OrdinaryTryGetOwnSlot(key, out value, out flags);
    }

    public override bool DefineOwnProperty(object key, in PropertyDescriptor desc)
    {
        if (key is string s)
        {
            if (s == "length")
                return SetLength(desc);
            if (Conversions.TryGetArrayIndex(s, out uint index))
                return DefineIndex(index, s, desc);
        }
        return OrdinaryDefineOwnProperty(key, desc);
    }

    bool DefineIndex(uint index, string key, in PropertyDescriptor desc)
    {
        if (index >= Length && lengthReadOnly)
            return false;
        if (!IsSparse)
        {
            bool present = TryGetDense(index, out var current);
            bool plain = !desc.IsAccessor
                && (!desc.Has(PropertyDescriptor.Fields.Writable) || desc.Writable)
                && (!desc.Has(PropertyDescriptor.Fields.Enumerable) || desc.Enumerable)
                && (!desc.Has(PropertyDescriptor.Fields.Configurable) || desc.Configurable);
            bool complete = desc.Has(PropertyDescriptor.Fields.Writable) && desc.Has(PropertyDescriptor.Fields.Enumerable) && desc.Has(PropertyDescriptor.Fields.Configurable);
            if (plain && (present || complete))
            {
                if (!present && !IsExtensible())
                    return false;
                if (!present && index >= Items.Length && index > (uint)Items.Length * 2 + 1024)
                    MakeSparse();
                else
                {
                    if (index >= Items.Length)
                        Grow((int)index + 1);
                    Items[index] = desc.Has(PropertyDescriptor.Fields.Value) ? desc.Value : present ? current : JsValue.Undefined;
                    if (index >= Length)
                        Length = index + 1;
                    if (Shape.IsPrototype)
                        Shape.Epoch++;
                    return true;
                }
            }
            else
                MakeSparse();
        }
        if (!OrdinaryDefineOwnProperty(key, desc))
            return false;
        if (index >= Length)
            Length = index + 1;
        return true;
    }

    /// <summary>Moves the elements into the ordinary properties, keyed by their index strings.</summary>
    void MakeSparse()
    {
        if (IsSparse)
            return;
        IsSparse = true;
        uint n = Math.Min(Length, (uint)Items.Length);
        ToDictionary();
        var elements = new List<(string, JsValue)>();
        for (uint i = 0; i < n; i++)
            if (!Items[i].IsHole)
                elements.Add((Conversions.IndexToString(i), Items[i]));
        Items = [];
        foreach (var (k, v) in elements)
            Shape.Map.Add(k, v, PropertyFlags.Default);
        Shape.Epoch++;
    }

    /// <summary>ArraySetLength (§10.4.2.4).</summary>
    bool SetLength(in PropertyDescriptor desc)
    {
        if (desc.IsAccessor)
            return false;
        if (desc.Has(PropertyDescriptor.Fields.Configurable) && desc.Configurable)
            return false;
        if (desc.Has(PropertyDescriptor.Fields.Enumerable) && desc.Enumerable)
            return false;
        if (!desc.Has(PropertyDescriptor.Fields.Value))
        {
            if (desc.Has(PropertyDescriptor.Fields.Writable))
            {
                if (desc.Writable && lengthReadOnly)
                    return false;
                if (!desc.Writable)
                    MakeLengthReadOnly();
            }
            return true;
        }
        uint newLength = Conversions.ToUint32(desc.Value);
        double numberLength = Conversions.ToNumber(desc.Value);
        if (newLength != numberLength)
            throw JsException.RangeError("Invalid array length");
        bool makeReadOnly = desc.Has(PropertyDescriptor.Fields.Writable) && !desc.Writable;
        if (lengthReadOnly)
            return newLength == Length && !(desc.Has(PropertyDescriptor.Fields.Writable) && desc.Writable);
        bool ok = Truncate(newLength);
        if (makeReadOnly)
            MakeLengthReadOnly();
        return ok;
    }

    void MakeLengthReadOnly()
    {
        MakeSparse();
        lengthReadOnly = true;
    }

    /// <summary>Sets <see cref="Length"/>, deleting elements from the end down; stops at a non-configurable one.</summary>
    bool Truncate(uint newLength)
    {
        if (newLength >= Length)
        {
            Length = newLength;
            return true;
        }
        if (!IsSparse)
        {
            uint end = Math.Min(Length, (uint)Items.Length);
            if (newLength < end)
                Array.Fill(Items, JsValue.Hole, (int)newLength, (int)(end - newLength));
            Length = newLength;
            if (Shape.IsPrototype)
                Shape.Epoch++;
            return true;
        }
        var indices = new List<uint>();
        foreach (object k in base.OwnPropertyKeys())
            if (k is string s && Conversions.TryGetArrayIndex(s, out uint i) && i >= newLength)
                indices.Add(i);
        indices.Sort();
        for (int j = indices.Count - 1; j >= 0; j--)
        {
            if (!OrdinaryDelete(Conversions.IndexToString(indices[j])))
            {
                Length = indices[j] + 1;
                return false;
            }
        }
        Length = newLength;
        return true;
    }

    /// <summary>Sets <c>length</c> as an assignment does, for built-ins: false when it is read-only or an element cannot go.</summary>
    public bool SetLengthValue(uint length) => !lengthReadOnly && Truncate(length);

    public override bool Delete(object key)
    {
        if (key is string s)
        {
            if (s == "length")
                return false;
            if (!IsSparse && Conversions.TryGetArrayIndex(s, out uint index))
            {
                if (index < Length && index < (uint)Items.Length)
                {
                    Items[index] = JsValue.Hole;
                    if (Shape.IsPrototype)
                        Shape.Epoch++;
                }
                return true;
            }
        }
        return OrdinaryDelete(key);
    }

    public override bool PreventExtensions()
    {
        MakeSparse();
        return base.PreventExtensions();
    }

    protected override void AddIndexKeys(List<uint> indices)
    {
        if (IsSparse)
            return;
        uint n = Math.Min(Length, (uint)Items.Length);
        for (uint i = 0; i < n; i++)
            if (!Items[i].IsHole)
                indices.Add(i);
    }

    protected override void AddVirtualKeys(List<object> strings) => strings.Add("length");
}
