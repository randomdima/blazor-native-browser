using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Function and Function.prototype (ECMA-262 §20.2).</summary>
static class FunctionBuiltins
{
    public static void Install(Realm r)
    {
        var proto = r.FunctionPrototype;
        r.FunctionConstructor = r.Constructor("Function", 1, proto,
            (_, a) => CreateDynamic(r, a, null),
            (a, nt) => CreateDynamic(r, a, nt));

        r.Method(proto, "call", 1, (t, a) =>
        {
            var f = RequireCallable(t, "Function.prototype.call");
            return a.Length == 0 ? f.Call0(JsValue.Undefined) : f.Call(a[0], a[1..]);
        });
        r.Method(proto, "apply", 2, (t, a) =>
        {
            var f = RequireCallable(t, "Function.prototype.apply");
            var list = Arg(a, 1);
            return f.Call(Arg(a, 0), list.IsNullish ? [] : Operators.ListFromArrayLike(list));
        });
        r.Method(proto, "bind", 1, (t, a) =>
        {
            var target = RequireCallable(t, "Function.prototype.bind");
            var bound = new BoundFunction(r, target, Arg(a, 0), a.Length > 1 ? a[1..].ToArray() : []);
            double length = 0;
            if (target.HasOwnProperty("length"))
            {
                var l = target.Get("length");
                if (l.IsNumber)
                {
                    double n = l.D;
                    length = double.IsPositiveInfinity(n) ? n : double.IsNegativeInfinity(n) ? 0 : Math.Max(0, Conversions.ToIntegerOrInfinity(l) - Math.Max(0, a.Length - 1));
                }
            }
            var name = target.Get("name");
            bound.InitLengthAndName(length, "bound " + (name.O as string ?? ""));
            return bound;
        });
        r.Method(proto, "toString", 0, (t, _) => t.O switch
        {
            ScriptFunction f => f.Code.SourceText,
            JsObject { IsCallable: true } f => NativeSource(f),
            _ => throw JsException.TypeError("Function.prototype.toString requires that 'this' be a Function"),
        });
        var hasInstance = new NativeFunction(r, "[Symbol.hasInstance]", 1, (t, a) => t.O is JsObject f && Operators.OrdinaryHasInstance(f, Arg(a, 0)));
        proto.AddProperty(JsSymbol.HasInstance, new JsValue(hasInstance), PropertyFlags.None);
        var thrower = new Accessor(r.ThrowTypeError, r.ThrowTypeError);
        proto.AddProperty("caller", new JsValue(thrower), PropertyFlags.Accessor | PropertyFlags.Configurable);
        proto.AddProperty("arguments", new JsValue(new Accessor(r.ThrowTypeError, r.ThrowTypeError)), PropertyFlags.Accessor | PropertyFlags.Configurable);
    }

    /// <summary>The NativeFunction syntax (§20.2.3.5): the name only where it parses as
    /// <c>NativeFunctionAccessor? PropertyName</c> (a bound function's <c>bound f</c> does not).</summary>
    static string NativeSource(JsObject f)
    {
        string name = f is NativeFunction && f.GetOwnProperty("name", out var d) && d.IsData ? d.Value.O as string ?? "" : "";
        string property = name.StartsWith("get ", StringComparison.Ordinal) || name.StartsWith("set ", StringComparison.Ordinal) ? name[4..] : name;
        bool valid = property.Length > 2 && property[0] == '[' && property[^1] == ']' && IsIdentifierName(property[1..^1].Replace("Symbol.", ""))
            || IsIdentifierName(property);
        return $"function {(valid ? name : "")}() {{ [native code] }}";
    }

    static bool IsIdentifierName(string s)
    {
        if (s.Length == 0 || !(char.IsLetter(s[0]) || s[0] is '$' or '_'))
            return false;
        foreach (char c in s)
            if (!(char.IsLetterOrDigit(c) || c is '$' or '_'))
                return false;
        return true;
    }

    static JsObject CreateDynamic(Realm r, ReadOnlySpan<JsValue> args, JsObject newTarget) =>
        CreateDynamic(r, args, newTarget, "function", r.FunctionConstructor, static realm => realm.FunctionPrototype);

    /// <summary>CreateDynamicFunction (§20.2.1.1.1) for <paramref name="kind"/>: <c>function</c>, <c>function*</c>,
    /// <c>async function</c> or <c>async function*</c>, with <paramref name="fallback"/> its constructor's prototype.</summary>
    internal static JsObject CreateDynamic(Realm r, ReadOnlySpan<JsValue> args, JsObject newTarget, string kind, JsFunction constructor, Func<Realm, JsObject> fallback)
    {
        var parameters = new string[Math.Max(0, args.Length - 1)];
        for (int i = 0; i < parameters.Length; i++)
            parameters[i] = Conversions.ToString(args[i]);
        string body = args.Length > 0 ? Conversions.ToString(args[^1]) : "";
        if (r.DynamicFunction is null)
            throw JsException.Error(ErrorKind.EvalError, "Code generation from strings is not available");
        var f = r.DynamicFunction(r, kind, parameters, body);
        if (newTarget is not null && newTarget != constructor)
            f.SetPrototypeOf(PrototypeFrom(newTarget, r, fallback));
        return f;
    }
}
