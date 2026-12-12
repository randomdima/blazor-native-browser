using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>The Proxy constructor and <c>Proxy.revocable</c> (ECMA-262 §28.2); the proxies themselves are <see cref="ProxyCore"/>'s.</summary>
static class ProxyBuiltins
{
    public static void Install(Realm r)
    {
        // Proxy has no "prototype" property, so it is not made by Realm.Constructor.
        var ctor = new NativeFunction(r, "Proxy", 2,
            (_, _) => throw JsException.TypeError("Constructor Proxy requires 'new'"),
            (a, _) => ProxyCore.Create(Arg(a, 0), Arg(a, 1)));
        r.GlobalObject.AddProperty("Proxy", new JsValue(ctor), PropertyFlags.Hidden);

        r.Method(ctor, "revocable", 2, (_, a) =>
        {
            var proxy = ProxyCore.Create(Arg(a, 0), Arg(a, 1));
            var core = proxy is ProxyFunction pf ? pf.Core : ((ProxyObject)proxy).Core;
            var revoke = new NativeFunction(r, "", 0, (_, _) =>
            {
                core?.Revoke();
                core = null;
                return JsValue.Undefined;
            });
            var result = r.NewObject();
            result.CreateDataProperty("proxy", proxy);
            result.CreateDataProperty("revoke", revoke);
            return result;
        });
    }
}
