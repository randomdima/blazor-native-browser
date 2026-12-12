using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>The Reflect object (ECMA-262 §28.1): each function one internal method of its target.</summary>
static class ReflectBuiltins
{
    public static void Install(Realm r)
    {
        var reflect = r.NewObject();
        r.GlobalObject.AddProperty("Reflect", new JsValue(reflect), PropertyFlags.Hidden);
        reflect.AddProperty(JsSymbol.ToStringTag, "Reflect", PropertyFlags.Configurable);
        r.Method(reflect, "apply", 3, (_, a) =>
            RequireCallable(Arg(a, 0), "Reflect.apply").Call(Arg(a, 1), Operators.ListFromArrayLike(Arg(a, 2))));
        r.Method(reflect, "construct", 2, (_, a) =>
        {
            if (!Operators.IsConstructor(Arg(a, 0)))
                throw JsException.TypeError("Reflect.construct: target is not a constructor");
            var nt = a.Length > 2 ? a[2] : a[0];
            if (!Operators.IsConstructor(nt))
                throw JsException.TypeError("Reflect.construct: newTarget is not a constructor");
            return ((JsFunction)a[0].O).Construct(Operators.ListFromArrayLike(Arg(a, 1)), (JsObject)nt.O);
        });
        r.Method(reflect, "defineProperty", 3, (_, a) =>
        {
            var o = RequireObject(Arg(a, 0), "Reflect.defineProperty");
            var key = Conversions.ToPropertyKey(Arg(a, 1));
            return o.DefineOwnProperty(key, ToDescriptor(Arg(a, 2)));
        });
        r.Method(reflect, "deleteProperty", 2, (_, a) =>
            RequireObject(Arg(a, 0), "Reflect.deleteProperty").Delete(Conversions.ToPropertyKey(Arg(a, 1))));
        r.Method(reflect, "get", 2, (_, a) =>
        {
            var o = RequireObject(Arg(a, 0), "Reflect.get");
            return o.Get(Conversions.ToPropertyKey(Arg(a, 1)), a.Length > 2 ? a[2] : a[0]);
        });
        r.Method(reflect, "getOwnPropertyDescriptor", 2, (_, a) =>
            RequireObject(Arg(a, 0), "Reflect.getOwnPropertyDescriptor").GetOwnProperty(Conversions.ToPropertyKey(Arg(a, 1)), out var d) ? FromDescriptor(r, d) : JsValue.Undefined);
        r.Method(reflect, "getPrototypeOf", 1, (_, a) =>
            RequireObject(Arg(a, 0), "Reflect.getPrototypeOf").GetPrototypeOf() is { } p ? new JsValue(p) : JsValue.Null);
        r.Method(reflect, "has", 2, (_, a) => RequireObject(Arg(a, 0), "Reflect.has").HasProperty(Conversions.ToPropertyKey(Arg(a, 1))));
        r.Method(reflect, "isExtensible", 1, (_, a) => RequireObject(Arg(a, 0), "Reflect.isExtensible").IsExtensible());
        r.Method(reflect, "ownKeys", 1, (_, a) => r.NewArray(RequireObject(Arg(a, 0), "Reflect.ownKeys").OwnPropertyKeys().Select(k => new JsValue(k))));
        r.Method(reflect, "preventExtensions", 1, (_, a) => RequireObject(Arg(a, 0), "Reflect.preventExtensions").PreventExtensions());
        r.Method(reflect, "set", 3, (_, a) =>
        {
            var o = RequireObject(Arg(a, 0), "Reflect.set");
            return o.Set(Conversions.ToPropertyKey(Arg(a, 1)), Arg(a, 2), a.Length > 3 ? a[3] : a[0]);
        });
        r.Method(reflect, "setPrototypeOf", 2, (_, a) =>
        {
            var o = RequireObject(Arg(a, 0), "Reflect.setPrototypeOf");
            var p = Arg(a, 1);
            if (!p.IsObject && !p.IsNull)
                throw JsException.TypeError("Object prototype may only be an Object or null");
            return o.SetPrototypeOf(p.AsObject);
        });
    }
}
