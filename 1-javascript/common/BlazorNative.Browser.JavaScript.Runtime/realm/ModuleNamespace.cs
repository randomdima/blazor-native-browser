namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// A module namespace exotic object (ECMA-262 §10.4.6): the module's exports, sorted by name, each a live read of the
/// exporting binding; no prototype, not extensible, nothing writable through it but by the exporting module.
/// </summary>
public sealed class ModuleNamespace : JsObject
{
    readonly ModuleRecord module;
    readonly SortedDictionary<string, (ModuleRecord Module, int Slot)> exports;

    internal ModuleNamespace(ModuleRecord module, SortedDictionary<string, (ModuleRecord, int)> exports)
        : base(Shape.NewDictionary(null, 0))
    {
        this.module = module;
        this.exports = exports;
        OrdinaryAddToStringTag();
        Shape.Extensible = false;
    }

    void OrdinaryAddToStringTag() => AddProperty(JsSymbol.ToStringTag, "Module", PropertyFlags.None);

    public override bool HasOrdinaryKeys => false;

    public override bool IsExoticKey(object key) => true;

    public override JsObject GetPrototypeOf() => null;

    public override bool SetPrototypeOf(JsObject proto) => proto is null;

    public override bool IsExtensible() => false;

    public override bool PreventExtensions() => true;

    public override bool TryGetOwnSlot(object key, out JsValue value, out PropertyFlags flags)
    {
        if (key is string name)
        {
            if (!exports.TryGetValue(name, out var binding))
            {
                value = default;
                flags = 0;
                return false;
            }
            value = module.ReadBinding(binding.Module, binding.Slot, name);
            flags = PropertyFlags.Writable | PropertyFlags.Enumerable;
            return true;
        }
        return OrdinaryTryGetOwnSlot(key, out value, out flags);
    }

    public override bool DefineOwnProperty(object key, in PropertyDescriptor desc)
    {
        if (key is not string)
            return OrdinaryDefineOwnProperty(key, desc);
        if (!TryGetOwnSlot(key, out var current, out _))
            return false;
        if (desc.Has(PropertyDescriptor.Fields.Configurable) && desc.Configurable
            || desc.Has(PropertyDescriptor.Fields.Enumerable) && !desc.Enumerable
            || desc.IsAccessor
            || desc.Has(PropertyDescriptor.Fields.Writable) && !desc.Writable)
            return false;
        return !desc.Has(PropertyDescriptor.Fields.Value) || Operators.SameValue(desc.Value, current);
    }

    public override bool HasProperty(object key) => key is string name ? exports.ContainsKey(name) : base.HasProperty(key);

    public override JsValue Get(object key, JsValue receiver)
    {
        if (key is not string name)
            return base.Get(key, receiver);
        return exports.TryGetValue(name, out var binding) ? module.ReadBinding(binding.Module, binding.Slot, name) : JsValue.Undefined;
    }

    public override bool Set(object key, JsValue value, JsValue receiver) => false;

    public override bool Delete(object key) => key is string name ? !exports.ContainsKey(name) : OrdinaryDelete(key);

    public override List<object> OwnPropertyKeys()
    {
        var keys = new List<object>(exports.Count + 1);
        foreach (var name in exports.Keys)
            keys.Add(name);
        keys.AddRange(base.OwnPropertyKeys());
        return keys;
    }
}
