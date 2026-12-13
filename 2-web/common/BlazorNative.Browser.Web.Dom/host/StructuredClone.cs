using BlazorNative.Browser.JavaScript;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// StructuredSerialize and StructuredDeserialize (HTML §2.7.3, §2.7.6) for what a page keeps in its session history and
/// passes to <c>structuredClone</c>: primitives, their wrappers, dates, errors, arrays and plain objects, identity and
/// cycles kept; the serialized form holds no realm's objects, so it outlives the page that made it.
/// </summary>
/// <remarks>
/// Not yet: Map and Set (copied as plain objects: the runtime's tables are internal to it), RegExp, ArrayBuffer and typed
/// arrays (JS8), BigInt, transfers. Functions, symbols and platform objects throw <c>DataCloneError</c>.
/// </remarks>
public static class StructuredClone
{
    private sealed class Composite(Composite.Kinds kind)
    {
        public enum Kinds { Object, Array, Date, Boxed, Error }

        public readonly Kinds Kind = kind;
        public readonly List<(string Key, object Value)> Properties = new List<(string, object)>();
        public double Number;
        public JsValue Primitive;
        public string Name, Message;
    }

    /// <summary>The serialized form of <paramref name="value"/>: a boxed primitive <see cref="JsValue"/>, or a graph of private records.</summary>
    public static object Serialize(DomRealm dom, JsValue value) => Serialize(dom, value, new Dictionary<JsObject, Composite>(ReferenceEqualityComparer.Instance));

    private static object Serialize(DomRealm dom, JsValue value, Dictionary<JsObject, Composite> memory)
    {
        if (value.O is JsSymbol)
            throw DomError.DataClone(dom, "A symbol could not be cloned.");
        if (value.O is not JsObject o)
            return value;
        if (memory.TryGetValue(o, out Composite seen))
            return seen;
        switch (o)
        {
            case JsFunction:
                throw DomError.DataClone(dom, "A function could not be cloned.");
            case PlatformObject p:
                throw DomError.DataClone(dom, $"{p.Info.Name} object could not be cloned.");
            case PrimitiveObject boxed:
                if (boxed.Primitive.O is JsSymbol)
                    throw DomError.DataClone(dom, "A symbol could not be cloned.");
                return memory[o] = new Composite(Composite.Kinds.Boxed) { Primitive = boxed.Primitive };
            case DateObject date:
                return memory[o] = new Composite(Composite.Kinds.Date) { Number = date.Time };
            case ErrorObject:
                return memory[o] = new Composite(Composite.Kinds.Error)
                {
                    Name = o.Get("name").O is string name && name is "EvalError" or "RangeError" or "ReferenceError" or "SyntaxError" or "TypeError" or "URIError" ? name : "Error",
                    Message = Own(o, "message") is { } message ? Conversions.ToString(message) : null,
                };
        }
        var composite = memory[o] = new Composite(o is JsArray ? Composite.Kinds.Array : Composite.Kinds.Object);
        if (o is JsArray)
            composite.Number = Conversions.ToNumber(o.Get("length"));
        foreach (object key in o.OwnPropertyKeys())
        {
            if (key is string name && o.TryGetOwnSlot(name, out _, out PropertyFlags flags) && (flags & PropertyFlags.Enumerable) != 0)
                composite.Properties.Add((name, Serialize(dom, o.Get(name), memory)));
        }
        return composite;
    }

    private static JsValue? Own(JsObject o, string key) => o.TryGetOwnSlot(key, out _, out _) ? o.Get(key) : (JsValue?)null;

    /// <summary>The value <paramref name="serialized"/> describes, made in <paramref name="realm"/>; null is JavaScript's null.</summary>
    public static JsValue Deserialize(Realm realm, object serialized) => serialized == null ? JsValue.Null : Deserialize(realm, serialized, new Dictionary<Composite, JsObject>(ReferenceEqualityComparer.Instance));

    private static JsValue Deserialize(Realm realm, object serialized, Dictionary<Composite, JsObject> memory)
    {
        if (serialized is JsValue primitive)
            return primitive;
        var c = (Composite)serialized;
        if (memory.TryGetValue(c, out JsObject made))
            return new JsValue(made);
        JsObject o;
        switch (c.Kind)
        {
            case Composite.Kinds.Boxed:
                o = (JsObject)((JsFunction)realm.GlobalObject.Get("Object").O).Call1(JsValue.Undefined, c.Primitive).O;
                break;
            case Composite.Kinds.Date:
                o = Construct(realm, "Date", new JsValue(c.Number));
                break;
            case Composite.Kinds.Error:
                o = c.Message == null ? Construct(realm, c.Name) : Construct(realm, c.Name, new JsValue(c.Message));
                break;
            case Composite.Kinds.Array:
                JsArray array = realm.NewArray();
                array.Set("length", new JsValue(c.Number), new JsValue(array));
                o = array;
                break;
            default:
                o = realm.NewObject();
                break;
        }
        memory[c] = o;
        foreach ((string key, object value) in c.Properties)
            o.CreateDataProperty(key, Deserialize(realm, value, memory));
        return new JsValue(o);
    }

    private static JsObject Construct(Realm realm, string constructor, params JsValue[] args)
    {
        var f = (JsFunction)realm.GlobalObject.Get(constructor).O;
        return f.Construct(args, f);
    }
}

public static partial class WindowOrWorkerGlobalScopeImpl
{
    public static JsValue structuredClone(DomRealm dom, JsObject self, JsValue value, Dict_StructuredSerializeOptions options)
        => StructuredClone.Deserialize(dom.Realm, StructuredClone.Serialize(dom, value));
}
