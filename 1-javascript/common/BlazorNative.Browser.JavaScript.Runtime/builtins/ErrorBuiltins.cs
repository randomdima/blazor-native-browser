using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Error and the NativeError constructors (ECMA-262 §20.5).</summary>
static class ErrorBuiltins
{
    public static void Install(Realm r)
    {
        var errorProto = r.ErrorPrototype = r.NewObject();
        var error = Define(r, ErrorKind.Error, errorProto, null);
        r.Method(errorProto, "toString", 0, (t, _) =>
        {
            var o = RequireObject(t, "Error.prototype.toString");
            var name = o.Get("name");
            var message = o.Get("message");
            string n = name.IsUndefined ? "Error" : Conversions.ToString(name);
            string m = message.IsUndefined ? "" : Conversions.ToString(message);
            return n.Length == 0 ? m : m.Length == 0 ? n : n + ": " + m;
        });
        foreach (var kind in (ErrorKind[])[ErrorKind.TypeError, ErrorKind.RangeError, ErrorKind.ReferenceError, ErrorKind.SyntaxError, ErrorKind.EvalError, ErrorKind.URIError])
            Define(r, kind, new JsObject(Shape.Root(errorProto, 0)), error);
    }

    static NativeFunction Define(Realm r, ErrorKind kind, JsObject proto, JsFunction parent)
    {
        string name = kind.ToString();
        r.ErrorPrototypes[(int)kind] = proto;
        JsObject Make(ReadOnlySpan<JsValue> a, JsObject newTarget)
        {
            var p = newTarget is null || newTarget == r.ErrorConstructors[(int)kind] ? proto : ScriptFunction.PrototypeFrom(newTarget, r);
            var o = new ErrorObject(Shape.Root(p, 0));
            var message = Arg(a, 0);
            if (!message.IsUndefined)
                o.AddProperty("message", Conversions.ToString(message), PropertyFlags.Hidden);
            if (Arg(a, 1).O is JsObject options && options.HasProperty("cause"))
                o.AddProperty("cause", options.Get("cause"), PropertyFlags.Hidden);
            return o;
        }
        var ctor = r.Constructor(name, 1, proto, (_, a) => Make(a, null), Make, parent);
        r.ErrorConstructors[(int)kind] = ctor;
        proto.AddProperty("name", name, PropertyFlags.Hidden);
        proto.AddProperty("message", "", PropertyFlags.Hidden);
        return ctor;
    }
}
