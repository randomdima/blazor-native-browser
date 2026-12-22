namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// A mapped arguments object (ECMA-262 §10.4.4), as a sloppy function with simple parameters has: while an index is
/// mapped, its element is the parameter's binding (a slot of the function's environment), read and written through.
/// Redefining it as an accessor or read-only, or deleting it, ends the mapping.
/// </summary>
public sealed class MappedArgumentsObject : JsObject
{
    readonly JsValue[] env;
    /// <summary>Per argument index: the parameter's environment slot, or -1 once unmapped.</summary>
    readonly int[] slots;

    public MappedArgumentsObject(Shape shape, JsValue[] env, int[] slots) : base(shape)
    {
        this.env = env;
        this.slots = slots;
    }

    public override string BuiltinTag => "Arguments";

    int Mapped(object key) => key is string s && Conversions.TryGetArrayIndex(s, out uint i) && i < (uint)slots.Length ? slots[i] : -1;

    void Unmap(object key) => slots[int.Parse((string)key, System.Globalization.CultureInfo.InvariantCulture)] = -1;

    public override bool HasOrdinaryKeys => false;

    public override bool IsExoticKey(object key) => Mapped(key) >= 0;

    public override bool TryGetOwnSlot(object key, out JsValue value, out PropertyFlags flags)
    {
        if (!OrdinaryTryGetOwnSlot(key, out value, out flags))
            return false;
        if (Mapped(key) is int slot and >= 0)
            value = env[slot];
        return true;
    }

    public override bool DefineOwnProperty(object key, in PropertyDescriptor desc)
    {
        int slot = Mapped(key);
        var d = desc;
        if (slot >= 0 && desc.IsData && !desc.Has(PropertyDescriptor.Fields.Value) && desc.Has(PropertyDescriptor.Fields.Writable) && !desc.Writable)
        {
            d.Value = env[slot];
            d.Present |= PropertyDescriptor.Fields.Value;
        }
        if (!OrdinaryDefineOwnProperty(key, d))
            return false;
        if (slot >= 0)
        {
            if (desc.IsAccessor)
                Unmap(key);
            else
            {
                if (desc.Has(PropertyDescriptor.Fields.Value))
                    env[slot] = desc.Value;
                if (desc.Has(PropertyDescriptor.Fields.Writable) && !desc.Writable)
                    Unmap(key);
            }
        }
        return true;
    }

    public override bool Delete(object key)
    {
        int slot = Mapped(key);
        if (!OrdinaryDelete(key))
            return false;
        if (slot >= 0)
            Unmap(key);
        return true;
    }
}
