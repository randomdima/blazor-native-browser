namespace BlazorNative.Browser.JavaScript;

/// <summary>A Boolean, Number, String or Symbol object: a primitive wrapped by ToObject or <c>new</c>. A String object is
/// exotic (§10.4.3): its characters are read-only index properties and its <c>length</c> is fixed.</summary>
public sealed class PrimitiveObject : JsObject
{
    public readonly JsValue Primitive;

    public PrimitiveObject(Shape shape, JsValue primitive) : base(shape) => Primitive = primitive;

    public override string BuiltinTag => Primitive.O switch
    {
        null => "Number",
        string => "String",
        JsSymbol => "Object",
        _ => "Boolean",
    };

    string Text => Primitive.O as string;

    public override bool HasOrdinaryKeys => Text is null;

    public override bool IsExoticKey(object key) => Text is not null && key is string s && (s == "length" || Conversions.TryGetArrayIndex(s, out _));

    public override bool TryGetOwnSlot(object key, out JsValue value, out PropertyFlags flags)
    {
        if (Text is { } text && key is string s)
        {
            if (s == "length")
            {
                value = new JsValue((double)text.Length);
                flags = PropertyFlags.None;
                return true;
            }
            if (Conversions.TryGetArrayIndex(s, out uint i) && i < (uint)text.Length)
            {
                value = new JsValue(Conversions.CharToString(text[(int)i]));
                flags = PropertyFlags.Enumerable;
                return true;
            }
        }
        return OrdinaryTryGetOwnSlot(key, out value, out flags);
    }

    public override bool DefineOwnProperty(object key, in PropertyDescriptor desc)
    {
        if (Text is { } text && key is string s && (s == "length" || Conversions.TryGetArrayIndex(s, out uint i) && i < (uint)text.Length))
        {
            TryGetOwnSlot(key, out var current, out var flags);
            return ValidateChange(desc, current, flags, out _, out _) && IsCompatibleNoChange(desc, current, flags);
        }
        return OrdinaryDefineOwnProperty(key, desc);
    }

    /// <summary>A fixed property accepts only a descriptor that changes nothing.</summary>
    static bool IsCompatibleNoChange(in PropertyDescriptor desc, JsValue current, PropertyFlags flags) =>
        !desc.IsAccessor
        && (!desc.Has(PropertyDescriptor.Fields.Value) || Operators.SameValue(desc.Value, current))
        && (!desc.Has(PropertyDescriptor.Fields.Writable) || !desc.Writable)
        && (!desc.Has(PropertyDescriptor.Fields.Enumerable) || desc.Enumerable == ((flags & PropertyFlags.Enumerable) != 0))
        && (!desc.Has(PropertyDescriptor.Fields.Configurable) || !desc.Configurable);

    public override bool Delete(object key)
    {
        if (Text is { } text && key is string s && (s == "length" || Conversions.TryGetArrayIndex(s, out uint i) && i < (uint)text.Length))
            return false;
        return OrdinaryDelete(key);
    }

    protected override void AddIndexKeys(List<uint> indices)
    {
        if (Text is { } text)
            for (uint i = 0; i < text.Length; i++)
                indices.Add(i);
    }

    protected override void AddVirtualKeys(List<object> strings)
    {
        if (Text is not null)
            strings.Add("length");
    }
}

/// <summary>An object made by an Error constructor (it has [[ErrorData]]).</summary>
public sealed class ErrorObject : JsObject
{
    public ErrorObject(Shape shape) : base(shape) { }
    public override string BuiltinTag => "Error";

    /// <summary>What its <c>stack</c> is made from at the first read (<see cref="ErrorStacks"/>): the exception that threw
    /// it, the frames captured when it was made, a marker, or null for none.</summary>
    internal object StackSource;
    /// <summary>The <c>stack</c> string, once read.</summary>
    internal string StackText;
}

/// <summary>An unmapped arguments object (§10.4.4.6), as strict functions have.</summary>
public sealed class ArgumentsObject : JsObject
{
    public ArgumentsObject(Shape shape) : base(shape) { }
    public override string BuiltinTag => "Arguments";
}

/// <summary>A Date object: its time value in milliseconds since the epoch, NaN when invalid.</summary>
public sealed class DateObject : JsObject
{
    public double Time;
    public DateObject(Shape shape, double time) : base(shape) => Time = time;
    public override string BuiltinTag => "Date";
}
