using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Tests.JavaScript;

/// <summary>What a page's load pays to compile its scripts (Youtube-Plan YT18): literals of constants copied from
/// templates, scripts prepared off the realm's thread, the pre-parse's names, units with direct eval promoting in the
/// background, each giving what the plain path gives.</summary>
public class LoadCostTests
{
    static Realm NewRealm(ICodeCache cache = null)
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm, new CompileOptions { CodeCache = cache });
        return realm;
    }

    static string Padded(string source) => "/*" + new string('-', ScriptCompiler.CodeCacheMinChars) + "*/\n" + source;

    const string Literals = """
        function data() {
          return { name: 'x', n: -1.5, t: !0, f: !1, u: void 0, nul: null, list: [1, , 3, 'four', [5, { six: 6 }]], 7: 'seven',
            dup: 1, dup: 2, 'quoted key': 'q', nested: { a: { b: { c: [0, -0, 1e21] } } }, more: [10, 11, 12, 13, 14, 15, 16] };
        }
        var a = data(), b = data();
        a.list[4][1].six = 'changed'; a.nested.a.b.c.push(9);
        var big = [];
        for (var i = 0; i < 3; i++) big.push([0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17]);
        big[0][0] = 'x';
        [JSON.stringify(b), Object.keys(b).join(), 1 in b.list, b.list.length, 1 / b.nested.a.b.c[1], b.list[4][1].six, a !== b,
          big[1][0], big[2].length, Object.getPrototypeOf(b) === Object.prototype, Array.isArray(b.list)].join('|');
        """;

    const string Expected = """{"7":"seven","name":"x","n":-1.5,"t":true,"f":false,"nul":null,"list":[1,null,3,"four",[5,{"six":6}]],"dup":2,"quoted key":"q","nested":{"a":{"b":{"c":[0,0,1e+21]}}},"more":[10,11,12,13,14,15,16]}|7,name,n,t,f,u,nul,list,dup,quoted key,nested,more|false|5|-Infinity|6|true|0|18|true|true""";

    /// <summary>A literal of constants gives what its source gives, a fresh copy at each evaluation, from its template
    /// (Tech-Debt J42): a 2,000-number array is a method of a few hundred bytes of IL, where it was 27 bytes an element.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LiteralsOfConstantsAreCopiedFromTemplates(bool lazy)
    {
        var realm = NewRealm();
        Assert.Equal(Expected, ScriptCompiler.Evaluate(realm, Literals, new CompileOptions { Lazy = lazy }).ToString());
        string numbers = "[" + string.Join(",", Enumerable.Range(0, 2000)) + "]";
        var script = ScriptCompiler.Compile(realm, "var n = " + numbers + "; n.length + n[1999]", new CompileOptions { Lazy = lazy });
        Assert.Equal("3999", script.Run().ToString());
        Assert.True(script.Statistics.LargestMethodIl < 1000, $"{script.Statistics.LargestMethodIl} bytes of IL");
    }

    /// <summary>A template's strings are kept as UTF-16, a lone surrogate's too (test262's code cache pass lost them as
    /// UTF-8).</summary>
    [Fact]
    public void TemplatesAreKeptInTheCodeCache()
    {
        var cache = new MemoryCodeCache();
        var options = new CompileOptions { CodeCache = cache };
        const string surrogates = "var s = ['\\uD842', 'b', 'c', 'd', 'e', 'f', 'g', 'h', 'i', 'j', 'k', 'l', 'm', 'n', 'o', { '\\uDFB7': 1 }];\n"
            + "if (s[0].charCodeAt(0) !== 0xD842 || s[0].length !== 1 || Object.keys(s[15])[0].charCodeAt(0) !== 0xDFB7) throw new Error('surrogates lost');\n";
        string source = Padded(surrogates + Literals);
        var first = NewRealm(cache);
        var compiled = ScriptCompiler.Compile(first, source, options);
        Assert.Equal(Expected, compiled.Run().ToString());
        ScriptCompiler.PersistCodeCache(first);
        var cached = ScriptCompiler.Compile(NewRealm(cache), source, options);
        Assert.True(cached.FromCache);
        Assert.Equal(Expected, cached.Run().ToString());
    }

    /// <summary>A script prepared on another thread (its parse and analysis, or its image's look-up) runs as one compiled
    /// on the realm's; one that does not parse is left for the realm's thread to report.</summary>
    [Fact]
    public async Task ScriptsPreparedOffTheRealmsThreadRunAsCompiledOnIt()
    {
        var cache = new MemoryCodeCache();
        var options = new CompileOptions { CodeCache = cache };
        string source = Padded(Literals);
        var realm = NewRealm(cache);
        var prepared = await Task.Run(() => ScriptCompiler.Prepare(realm, source, options));
        Assert.NotNull(prepared);
        var compiled = ScriptCompiler.Compile(realm, source, options, prepared);
        Assert.False(compiled.FromCache);
        Assert.Equal(Expected, compiled.Run().ToString());
        ScriptCompiler.PersistCodeCache(realm);

        var second = NewRealm(cache);
        var fromImage = await Task.Run(() => ScriptCompiler.Prepare(second, source, options));
        var cached = ScriptCompiler.Compile(second, source, options, fromImage);
        Assert.True(cached.FromCache);
        Assert.Equal(Expected, cached.Run().ToString());

        string broken = Padded("var x = ;");
        Assert.Null(await Task.Run(() => ScriptCompiler.Prepare(realm, broken, options)));
        var error = Assert.Throws<JsException>(() => ScriptCompiler.Compile(realm, broken, options, null));
        Assert.Equal(ErrorKind.SyntaxError, error.Kind);
    }

    /// <summary>The pre-parse's names of a skipped function are its own and its children's, an assignment marked where
    /// any of them assigns.</summary>
    [Fact]
    public void ASkippedFunctionsNamesHoldItsChildren()
    {
        const string source = "function a(p) { q = 1; function b() { r++; function c() { s += t; for (u in v) {} } } } function d() { w; }";
        var top = PreParser.Scan(source);
        Assert.Equal(2, top.Count);
        var b = top[0].Children.Single();
        var c = b.Children.Single();
        Assert.Equal(["c", "s", "t", "u", "v"], Names(c).Order());
        Assert.Equal(["s", "u"], Assigned(c).Order());
        Assert.Superset(Names(c), Names(b));
        Assert.Contains("r", Assigned(b));
        Assert.Superset(Names(b), Names(top[0]));
        Assert.Equal(["q", "r", "s", "u"], Assigned(top[0]).Order());
        Assert.Equal(["d", "w"], Names(top[1]).Order());
        // Once each, in source order.
        Assert.Equal(["a", "p", "q", "b", "r", "c", "s", "t", "u", "v"], List(top[0]).Select(n => n.Name));
    }

    static List<(string Name, bool Assigned)> List(LazyFunction f)
    {
        var names = new List<(string, bool)>();
        f.VisitNames((n, assigned) => names.Add((n, assigned)));
        return names;
    }

    internal static HashSet<string> Names(LazyFunction f) => [.. List(f).Select(n => n.Name)];

    static HashSet<string> Assigned(LazyFunction f) => [.. List(f).Where(n => n.Assigned).Select(n => n.Name)];

    /// <summary>A unit with a direct eval promotes its hot functions in the background like any other, its eval code
    /// analysed under the unit's lock: the results stay those of the eval code while promotions are emitted beside it.</summary>
    [Fact]
    public void UnitsWithDirectEvalPromoteInTheBackground()
    {
        var realm = NewRealm();
        var options = new CompileOptions { Tier0 = true, BackgroundPromotion = true };
        var script = ScriptCompiler.Compile(realm, """
            function viaEval(x) { var local = x * 2; return eval('local + x'); }
            function hot(n) { var s = 0; for (var i = 0; i < n; i++) s += i % 3; return s; }
            function run() { var t = 0; for (var k = 0; k < 200; k++) t += viaEval(k) + hot(50); return t; }
            run
            """, options);
        var run = (ScriptFunction)script.Run().O;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        do
            Assert.Equal("69500", Conversions.ToDisplayString(run.Call0(JsValue.Undefined)));
        while (script.Statistics.Promotions == 0 && stopwatch.ElapsedMilliseconds < 10_000);
        Assert.True(script.Statistics.Promotions > 0);
        for (int i = 0; i < 20; i++)
            Assert.Equal("69500", Conversions.ToDisplayString(run.Call0(JsValue.Undefined)));
    }

    /// <summary>A function never called keeps no node of the skeleton it was found in, and its first call still parses it;
    /// a unit that records no image keeps no count of its codes (Memory-Plan ME22).</summary>
    [Fact]
    public void ANeverCalledFunctionKeepsNoNode()
    {
        var realm = NewRealm();
        var unit = new CompilationUnit(realm, """
            function plain(a, b) { return a + b; }
            var o = { method(a) { return a * 2; }, get g() { return 7; } }, arrow = (a) => { return a - 1; };
            class C { m(a) { return this.#p + a; } #p = 5; }
            """, new CompileOptions { CodeCache = new MemoryCodeCache() });
        CodeCaching.StartRecorder(unit, "never called");
        var root = unit.CompileScript();
        unit.Recorder.Root = root;
        var skipped = unit.Script.Children.Where(f => f.Lazy is not null).ToList();
        Assert.Equal(5, skipped.Count);
        Assert.All(skipped, f => Assert.Null(f.Node));
        var counts = typeof(CompilationUnit).GetField("keyCounts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Assert.NotNull(counts.GetValue(unit));
        new CompiledScript(realm, root, unit.Statistics).Run();
        unit.Persist();
        Assert.Null(counts.GetValue(unit));
        Assert.Equal("5,8,7,2,9", ScriptCompiler.Evaluate(realm, "[plain(2, 3), o.method(4), o.g, arrow(3), new C().m(4)].join()").ToString());
        Assert.All(skipped, f => Assert.Null(f.Lazy));
    }

    /// <summary>An optimised method keeps no generator once its delegate is made, and one token for each member it names
    /// however often (Memory-Plan ME23), a try's and a generator's among them.</summary>
    [Fact]
    public void AnOptimisedMethodKeepsNoGenerator()
    {
        Assert.True(DynamicTokens.Supported);
        var realm = NewRealm();
        var unit = new CompilationUnit(realm, """
            function f(o) { var s = ''; try { s += o.a + o.b + o.c + o.d; o.x.y; } catch (e) { s += e.name; } finally { s += '!'; } return s; }
            function* g(o) { yield o.a; yield o.b; yield* [o.c, new Date(o.d).getTime()]; }
            f({ a: 1, b: 2, c: 3, d: 4 }) + [...g({ a: 1, b: 2, c: 3, d: 4 })].join();
            """, new CompileOptions { Tier0 = false, CodeCache = null });
        Assert.Equal("10TypeError!1,2,3,4", new CompiledScript(realm, unit.CompileScript(), unit.Statistics).Run().ToString());
        const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var type = typeof(System.Reflection.Emit.DynamicMethod);
        var methods = unit.Script.Children.ToList().ConvertAll(f => (System.Reflection.Emit.DynamicMethod)f.Method);
        Assert.Equal(2, methods.Count);
        Assert.All(methods, m =>
        {
            Assert.Null(type.GetField("_ilGenerator", Private).GetValue(m));
            var resolver = type.GetField("_resolver", Private).GetValue(m);
            var scope = resolver.GetType().GetField("m_scope", Private).GetValue(resolver);
            var entries = ((List<object>)scope.GetType().GetField("m_tokens", Private).GetValue(scope)).Where(e => e is not (null or string)).ToList();
            Assert.Equal(entries.Count, entries.Distinct(ReferenceEqualityComparer.Instance).Count());
        });
    }
}
