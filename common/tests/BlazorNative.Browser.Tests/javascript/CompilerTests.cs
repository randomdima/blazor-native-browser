using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Tests.JavaScript;

/// <summary>Scripts compiled and run, eagerly and with the lazy pre-parse, each must give the same result.</summary>
public class CompilerTests
{
    static string Run(string source, bool lazy)
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        var result = ScriptCompiler.Evaluate(realm, source, new CompileOptions { Lazy = lazy });
        return Conversions.ToDisplayString(result);
    }

    [Theory]
    [InlineData("1 + 2 * 3", "7")]
    [InlineData("'a' + 1 + 2", "a12")]
    [InlineData("function fib(n) { return n < 2 ? n : fib(n - 1) + fib(n - 2); } fib(20)", "6765")]
    [InlineData("var fs = []; for (let i = 0; i < 3; i++) fs.push(() => i); fs.map(f => f()).join()", "0,1,2")]
    [InlineData("class A { #x = 2; get x() { return this.#x; } } class B extends A { constructor() { super(); this.y = 3; } } new B().x * new B().y", "6")]
    [InlineData("var o = { a: 1, get b() { return this.a + 1; } }; o.b + Object.keys(o).length", "4")]
    [InlineData("function f() { try { return 1; } finally { return 2; } } f()", "2")]
    [InlineData("var s = 0; outer: for (var i = 0; i < 5; i++) { for (var j = 0; j < 5; j++) { if (j == 2) continue outer; if (i == 3) break outer; s += j; } } s", "3")]
    [InlineData("`x${1 + 1}y`", "x2y")]
    [InlineData("var r = ''; for (var k in { a: 1, b: 2 }) r += k; for (var v of [3, 4]) r += v; r", "ab34")]
    [InlineData("'use strict'; var e; try { undefinedName; } catch (x) { e = x; } e instanceof ReferenceError", "true")]
    [InlineData("function outer() { var n = 0; function inc() { n++; } inc(); inc(); return n; } outer()", "2")]
    [InlineData("(1.5).toFixed(2) + ',' + (255).toString(16) + ',' + 1e21 + ',' + 0.000001", "1.50,ff,1e+21,0.000001")]
    public void Runs(string source, string expected)
    {
        Assert.Equal(expected, Run(source, lazy: false));
        Assert.Equal(expected, Run(source, lazy: true));
    }

    [Fact]
    public void SyntaxErrorsAreJavaScriptErrors()
    {
        var e = Assert.Throws<JsException>(() => Run("var = 1", lazy: false));
        Assert.Equal(ErrorKind.SyntaxError, e.Kind);
    }

    [Fact]
    public void LazyFunctionsCompileAtFirstCall()
    {
        var realm = new Realm();
        var script = ScriptCompiler.Compile(realm, "function a() { return 1; } function b() { return a() + 1; } var x = b();", new CompileOptions { Lazy = true, DirectCalls = false });
        Assert.Equal(1, script.Statistics.FunctionsCompiled);
        script.Run();
        Assert.Equal(3, script.Statistics.FunctionsCompiled);
        Assert.Equal(2.0, realm.GlobalObject.Get("x").D);
    }

    [Theory]
    [InlineData("function a(x) { return x + 1; } function f() { return a(1); } var r = f(); a = function (x) { return x * 10; }; r + ',' + f()", "2,10")]
    [InlineData("function g() { function h(x, y) { return x * y; } return h(3, 4) + h(5); } g()", "NaN")]
    [InlineData("function k(n) { return n < 2 ? n : k(n - 1) + k(n - 2); } k(15)", "610")]
    public void DirectCallsAndInliningKeepSemantics(string source, string expected)
    {
        Assert.Equal(expected, Run(source, lazy: false));
        Assert.Equal(expected, Run(source, lazy: true));
    }

    [Fact]
    public void DeepRecursionIsARangeError()
    {
        var result = Run("function f(n) { return f(n + 1); } var r; try { f(0); } catch (e) { r = e instanceof RangeError; } r", lazy: false);
        Assert.Equal("true", result);
    }
}
