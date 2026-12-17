using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Error, the NativeError constructors and AggregateError (ECMA-262 §20.5).</summary>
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
        foreach (var kind in (ErrorKind[])[ErrorKind.TypeError, ErrorKind.RangeError, ErrorKind.ReferenceError, ErrorKind.SyntaxError, ErrorKind.EvalError, ErrorKind.URIError])
            Define(r, kind, new JsObject(Shape.Root(errorProto, 0)), error, 1);
        Define(r, ErrorKind.AggregateError, new JsObject(Shape.Root(errorProto, 0)), error, 2);
        ErrorStacks.Install(r, error, errorProto);
    }

    static NativeFunction Define(Realm r, ErrorKind kind, JsObject proto, JsFunction parent, int length)
    {
        string name = kind.ToString();
        r.ErrorPrototypes[(int)kind] = proto;
        JsObject Make(ReadOnlySpan<JsValue> a, JsObject newTarget)
        {
            var p = newTarget is null || newTarget == r.ErrorConstructors[(int)kind] ? proto : PrototypeFrom(newTarget, r, realm => realm.ErrorPrototypes[(int)kind]);
            var o = new ErrorObject(Shape.Root(p, 0));
            ErrorStacks.Construct(r, o);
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
}
