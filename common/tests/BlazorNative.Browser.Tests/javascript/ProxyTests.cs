using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Tests.JavaScript;

/// <summary>Proxies seen by compiled code's inline caches and fast paths: a trap runs at every access, however warm the site.</summary>
public class ProxyTests
{
    static string Run(string source)
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        return Conversions.ToDisplayString(ScriptCompiler.Evaluate(realm, source, new CompileOptions()));
    }

    [Theory]
    // A read site warmed on an ordinary object, then given a proxy.
    [InlineData("var n = 0; var p = new Proxy({ a: 1 }, { get(t, k) { n++; return 2; } }); function f(o) { return o.a; } for (var i = 0; i < 5; i++) f({ a: 1 }); f(p) + f(p) + ',' + n", "4,2")]
    // A proxy on the prototype chain is asked every time, never cached as a prototype hit or a miss.
    [InlineData("var n = 0; var c = Object.create(new Proxy({}, { get(t, k) { return ++n; } })); var s = 0; for (var i = 0; i < 4; i++) s += c.x; s", "10")]
    // A store whose first run the set trap turned into an add is not cached as an add transition.
    [InlineData("var n = 0; var proto = new Proxy({}, { set(t, k, v, r) { return ++n === 1 ? Reflect.set(t, k, v, r) : true; } }); var r = ''; for (var i = 0; i < 4; i++) { var o = Object.create(proto); o.w = 1; r += Object.prototype.hasOwnProperty.call(o, 'w') ? 'y' : 'n'; } r", "ynnn")]
    // An array's holes read through a proxy on its chain.
    [InlineData("var a = [0, , 2]; Object.setPrototypeOf(a, new Proxy(function () {}, { get(t, k) { return k === '1' ? 'p' : undefined; } })); a[1] + a[1]", "pp")]
    [InlineData("var keys = []; for (var k in new Proxy({ a: 1, b: 2 }, { ownKeys() { return ['b', 'a']; } })) keys.push(k); keys.join()", "b,a")]
    [InlineData("var F = new Proxy(function () { this.x = 1; }, {}); typeof F + ',' + (new F() instanceof F) + ',' + Array.isArray(new Proxy([], {})) + ',' + Object.prototype.toString.call(new Proxy([], {}))", "function,true,true,[object Array]")]
    public void TrapsRunThroughFastPaths(string source, string expected) => Assert.Equal(expected, Run(source));

    [Fact]
    public void RevokedProxyThrows()
    {
        var e = Assert.Throws<JsException>(() => Run("var r = Proxy.revocable({}, {}); r.revoke(); r.proxy.x"));
        Assert.Equal(ErrorKind.TypeError, e.Kind);
    }
}
