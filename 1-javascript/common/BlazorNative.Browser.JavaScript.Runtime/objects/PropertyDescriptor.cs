namespace BlazorNative.Browser.JavaScript;

/// <summary>A property's attributes as a shape or a dictionary stores them.</summary>
[Flags]
public enum PropertyFlags : byte
{
    None = 0,
    Writable = 1,
    Enumerable = 2,
    Configurable = 4,
    /// <summary>The slot holds an <see cref="Accessor"/>; <see cref="Writable"/> is then meaningless.</summary>
    Accessor = 8,
    /// <summary>What an assignment or <c>CreateDataProperty</c> makes.</summary>
    Default = Writable | Enumerable | Configurable,
    /// <summary>Built-in methods and class members: writable and configurable, not enumerable.</summary>
    Hidden = Writable | Configurable,
}

/// <summary>An accessor property's functions, held in the property's slot; either may be null (undefined).</summary>
public sealed class Accessor
{
    public JsFunction Get;
    public JsFunction Set;

    public Accessor(JsFunction get, JsFunction set)
    {
        Get = get;
        Set = set;
    }
}

/// <summary>
/// A Property Descriptor (ECMA-262 §6.2.6): any subset of its fields may be present, as <c>Object.defineProperty</c>
/// takes them. A complete descriptor from an own property has every field of its kind.
/// </summary>
public struct PropertyDescriptor
{
    [Flags]
    public enum Fields : byte
    {
        None = 0,
        Value = 1,
        Writable = 2,
        Get = 4,
        Set = 8,
        Enumerable = 16,
        Configurable = 32,
    }

    public JsValue Value;
    /// <summary>The getter; null with <see cref="Fields.Get"/> present means undefined.</summary>
    public JsFunction Get;
    public JsFunction Set;
    public Fields Present;
    public bool Writable, Enumerable, Configurable;

    public readonly bool Has(Fields f) => (Present & f) != 0;
    public readonly bool IsAccessor => (Present & (Fields.Get | Fields.Set)) != 0;
    public readonly bool IsData => (Present & (Fields.Value | Fields.Writable)) != 0;
    public readonly bool IsGeneric => !IsAccessor && !IsData;

    public static PropertyDescriptor Data(JsValue value, PropertyFlags flags) => new()
    {
        Value = value,
        Writable = (flags & PropertyFlags.Writable) != 0,
        Enumerable = (flags & PropertyFlags.Enumerable) != 0,
        Configurable = (flags & PropertyFlags.Configurable) != 0,
        Present = Fields.Value | Fields.Writable | Fields.Enumerable | Fields.Configurable,
    };

    public static PropertyDescriptor AccessorOf(JsFunction get, JsFunction set, PropertyFlags flags) => new()
    {
        Get = get,
        Set = set,
        Enumerable = (flags & PropertyFlags.Enumerable) != 0,
        Configurable = (flags & PropertyFlags.Configurable) != 0,
        Present = Fields.Get | Fields.Set | Fields.Enumerable | Fields.Configurable,
    };

    /// <summary>A complete descriptor from a stored slot and its flags.</summary>
    public static PropertyDescriptor FromSlot(JsValue slot, PropertyFlags flags) =>
        (flags & PropertyFlags.Accessor) != 0
            ? AccessorOf(((Accessor)slot.O).Get, ((Accessor)slot.O).Set, flags)
            : Data(slot, flags);

    /// <summary>The flags of a complete descriptor, absent fields defaulting to false (ValidateAndApplyPropertyDescriptor's
    /// defaults for a new property).</summary>
    public readonly PropertyFlags ToFlags()
    {
        var flags = PropertyFlags.None;
        if (IsAccessor)
            flags |= PropertyFlags.Accessor;
        else if (Writable)
            flags |= PropertyFlags.Writable;
        if (Enumerable)
            flags |= PropertyFlags.Enumerable;
        if (Configurable)
            flags |= PropertyFlags.Configurable;
        return flags;
    }
}
