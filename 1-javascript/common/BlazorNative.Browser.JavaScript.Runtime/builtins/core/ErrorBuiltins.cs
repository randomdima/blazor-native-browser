using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Error, the NativeError constructors and AggregateError (ECMA-262 §20.5), with <c>Error.isError</c> and the
/// <c>Error.prototype.stack</c> accessor (proposals at test262's pinned commit).</summary>
static class ErrorBuiltins
{
    public static void Install(Realm r)
    {
        var errorProto = r.ErrorPrototype = r.NewObject();
        var error = Define(r, ErrorKind.Error, errorProto, null, 1);
        r.Method(errorProto, "toString", 0, (t, _) =>
        {
            var o = RequireObject(t, "Error.prototype.toString");
            var name = o.Get("name");
            string n = name.IsUndefined ? "Error" : Conversions.ToString(name);
            var message = o.Get("message");
            string m = message.IsUndefined ? "" : Conversions.ToString(message);
            return n.Length == 0 ? m : m.Length == 0 ? n : n + ": " + m;
        });
        r.Getter(errorProto, "stack",
            (t, _) => RequireObject(t, "get Error.prototype.stack") is ErrorObject e ? Stack(e) : JsValue.Undefined,
            (t, a) =>
            {
                var o = RequireObject(t, "set Error.prototype.stack");
                if (!Arg(a, 0).IsString)
                    throw JsException.TypeError("Error.prototype.stack must be set to a string");
                SetIgnoringPrototype(o, r.ErrorPrototype, "stack", a[0]);
                return JsValue.Undefined;
            });
        r.Method(error, "isError", 1, (_, a) => Arg(a, 0).O is ErrorObject);
        foreach (var kind in (ErrorKind[])[ErrorKind.TypeError, ErrorKind.RangeError, ErrorKind.ReferenceError, ErrorKind.SyntaxError, ErrorKind.EvalError, ErrorKind.URIError])
            Define(r, kind, new JsObject(Shape.Root(errorProto, 0)), error, 1);
        Define(r, ErrorKind.AggregateError, new JsObject(Shape.Root(errorProto, 0)), error, 2);
    }

    static NativeFunction Define(Realm r, ErrorKind kind, JsObject proto, JsFunction parent, int length)
    {
        string name = kind.ToString();
        r.ErrorPrototypes[(int)kind] = proto;
        JsObject Make(ReadOnlySpan<JsValue> a, JsObject newTarget)
        {
            var p = newTarget is null || newTarget == r.ErrorConstructors[(int)kind] ? proto : PrototypeFrom(newTarget, r, realm => realm.ErrorPrototypes[(int)kind]);
            var o = new ErrorObject(Shape.Root(p, 0));
            int first = kind == ErrorKind.AggregateError ? 1 : 0;
            var message = Arg(a, first);
            if (!message.IsUndefined)
                o.AddProperty("message", Conversions.ToString(message), PropertyFlags.Hidden);
            if (Arg(a, first + 1).O is JsObject options && options.HasProperty("cause"))
                o.AddProperty("cause", options.Get("cause"), PropertyFlags.Hidden);
            if (kind == ErrorKind.AggregateError)
            {
                var errors = new List<JsValue>();
                IteratorBuiltins.ForEach(Arg(a, 0), errors.Add);
                DefineOrThrow(o, "errors", PropertyDescriptor.Data(r.NewArray(errors), PropertyFlags.Hidden));
            }
            return o;
        }
        var ctor = r.Constructor(name, length, proto, (_, a) => Make(a, null), Make, parent);
        r.ErrorConstructors[(int)kind] = ctor;
        proto.AddProperty("name", name, PropertyFlags.Hidden);
        proto.AddProperty("message", "", PropertyFlags.Hidden);
        return ctor;
    }

    /// <summary>The implementation-defined stack of an error: its name and message as data properties hold them,
    /// read without running accessors (there is no call stack to show).</summary>
    static string Stack(ErrorObject e)
    {
        string name = DataString(e, "name") ?? "Error";
        string message = DataString(e, "message") ?? "";
        return message.Length == 0 ? name : name + ": " + message;
    }

    static string DataString(JsObject o, string key)
    {
        for (; o is not null; o = o.GetPrototypeOf())
            if (o.GetOwnProperty(key, out var d))
                return d.IsData ? d.Value.O as string : null;
        return null;
    }
}
