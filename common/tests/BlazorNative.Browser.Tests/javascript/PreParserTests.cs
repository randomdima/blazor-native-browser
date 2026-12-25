using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Tests.JavaScript;

public class PreParserTests
{
    [Fact]
    public void FindsPlainFunctionsAndTheirNames()
    {
        const string source = "function a(x) { var y = z; function b() { return w; } } var o = { function() {}, m() { function c() {} } };";
        var top = PreParser.Scan(source);
        Assert.Equal(2, top.Count);
        Assert.Single(top[0].Children);
        Assert.Contains("z", LoadCostTests.Names(top[0]));
        Assert.Contains("w", LoadCostTests.Names(top[0]));
        // The method named `function` is left to the parse; `m` is skipped, with `c` inside it.
        Assert.Equal((LazyKind.Method, source.IndexOf("m()", StringComparison.Ordinal)), (top[1].Kind, top[1].Start));
        Assert.Equal(source.IndexOf("function c", StringComparison.Ordinal), Assert.Single(top[1].Children).Start);
    }

    [Theory]
    [InlineData("var f = (a, b) => { return a; };", "Arrow", "(a, b)")]
    [InlineData("var f = x => { return x; };", "Arrow", "x =>")]
    [InlineData("g(async (a) => { await a; });", "Arrow", "async (a)")]
    [InlineData("g(async x => { await x; });", "Arrow", "async x")]
    [InlineData("var o = { m(a) { return a; } };", "Method", "m(a)")]
    [InlineData("var o = { a: 1, get g() { return 1; } };", "Method", "get g")]
    [InlineData("class A { x = 1; static async *s() { yield 1; } }", "Method", "async *s")]
    [InlineData("class A { #p() { return 1; } }", "Method", "#p")]
    [InlineData("class A { delete(k) { return k; } }", "Method", "delete")]
    [InlineData("class A { async\n m() {} n() { } }", "Method", "n()")]
    public void SkipsArrowsAndMethods(string source, string kind, string head)
    {
        var f = Assert.Single(PreParser.Scan(source));
        Assert.Equal((kind, source.IndexOf(head, StringComparison.Ordinal)), (f.Kind.ToString(), f.Start));
        Assert.Equal('{', source[f.BodyOpen]);
        Assert.Equal('}', source[f.BodyClose]);
    }

    [Theory]
    [InlineData("if (x) { y(); } while (x) { y(); } for (;;) { } switch (x) { } try { } catch (e) { } with (o) { }")]
    [InlineData("class A extends mix(B) { } class C extends (D) { }")]
    [InlineData("{ f(x)\n{ g(); } }")]
    [InlineData("class A { constructor(a) { this.a = a; } }")]
    [InlineData("async function g() { for await (x of y) { } }; var h = x => x + 1;")]
    public void LeavesStatementsAndConstructorsToTheParse(string source)
    {
        Assert.All(PreParser.Scan(source), f => Assert.Equal(LazyKind.Function, f.Kind));
    }

    [Fact]
    public void SkeletonCutsBodiesAndMapsPositions()
    {
        const string source = "f(); function f() { return 1; } g;";
        var top = PreParser.Scan(source);
        var skeleton = PreParser.Build(source, 0, top);
        Assert.Equal("f(); function f() {} g;", skeleton.Text);
        Assert.Equal(source.IndexOf('g'), skeleton.ToOriginal(skeleton.Text.IndexOf('g')));
    }

    [Fact]
    public void CompactedNamesKeepEveryNameAndMark()
    {
        // 150 names, every third assigned: the marks span several words of bits.
        string body = string.Join(" ", Enumerable.Range(0, 150).Select(i => i % 3 == 0 ? $"v{i} = 1;" : $"use(v{i});"));
        var top = PreParser.Scan("function f() { " + body + " }");
        var names = new List<(string Name, bool Assigned)>();
        top[0].VisitNames((name, assigned) => names.Add((name, assigned)));
        // Its own name is among its tokens.
        Assert.Equal(152, names.Count);
        Assert.Contains(("use", false), names);
        Assert.Contains(("f", false), names);
        Assert.All(names.Where(n => n.Name is not ("use" or "f")), n => Assert.Equal(int.Parse(n.Name[1..]) % 3 == 0, n.Assigned));
    }

    /// <summary>A skipped arrow takes <c>this</c>, <c>arguments</c>, <c>new.target</c> and <c>super</c> from its
    /// enclosing function, whose layout comes before the arrow's parse; skipped methods keep their home object, private
    /// names and kind.</summary>
    [Theory]
    [InlineData("function F() { var f = () => { return this.v + arguments[0]; }; return f(); } F.call({ v: 1 }, 2)", "3")]
    [InlineData("function F() { const g = () => { const h = () => { return new.target === F; }; return h(); }; this.r = g(); } new F().r", "true")]
    [InlineData("class B { m() { return 'b'; } } class C extends B { m() { const f = () => { return super.m() + 'c'; }; return f(); } } new C().m()", "bc")]
    [InlineData("class B { constructor(x) { this.x = x; } } class C extends B { constructor() { const f = () => { super(5); }; f(); } } new C().x", "5")]
    [InlineData("class A { #n = 2; #p() { return this.#n; } get q() { return this.#p() * 3; } static s() { return 'S'; } } new A().q + A.s()", "6S")]
    [InlineData("var base = { m() { return 'base'; } }; var o = { __proto__: base, m() { return super.m() + '!'; }, get g() { return 7; }, set g(v) { this.v = v; } }; o.g = 3; o.m() + o.g + o.v", "base!73")]
    [InlineData("function outer(a) { var x = 1; var f = (b) => { return eval('x + a + b'); }; return f(3); } outer(2)", "6")]
    [InlineData("var o = { async m(a) { return await a; }, *g() { yield 1; yield 2; } }; [...o.g()].join() + typeof o.m(1).then", "1,2function")]
    [InlineData("var fs = []; for (let i = 0; i < 3; i++) fs.push(() => { return i; }); fs.map(f => { return f(); }).join()", "0,1,2")]
    [InlineData("var o = { m(a, b = () => { return a; }) { return b(); } }; o.m(4)", "4")]
    // Without its name, as Tech-Debt J8 has it for a method parsed with its parent.
    [InlineData("var o = { m() { return 1; } }; o.m.toString()", "() { return 1; }")]
    public void SkippedArrowsAndMethodsRunAsEagerOnes(string source, string expected)
    {
        foreach (bool lazy in new[] { false, true })
        {
            var realm = new Realm();
            ScriptCompiler.Install(realm);
            Assert.Equal(expected, Conversions.ToDisplayString(ScriptCompiler.Evaluate(realm, source, new CompileOptions { Lazy = lazy })));
        }
    }

    /// <summary>A skipped arrow's or method's early error is the script's, at its load, as before they were skipped (a
    /// plain function's waits for its first call, Tech-Debt J1).</summary>
    [Theory]
    [InlineData("var f = () => { let a; let a; };")]
    [InlineData("var o = { m() { super(); } };")]
    [InlineData("class A { m() { with (x) {} } }")]
    [InlineData("class A { static async *s() { await: 1; } }")]
    public void SkippedArrowsAndMethodsReportEarlyErrorsAtLoad(string source)
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        var e = Assert.Throws<JsException>(() => ScriptCompiler.Compile(realm, source, new CompileOptions { Lazy = true }));
        Assert.Equal(ErrorKind.SyntaxError, e.Kind);
    }

    [Fact]
    public void RegexAndTemplatesDoNotConfuseBraces()
    {
        var top = PreParser.Scan("var r = /}/; var t = `${ {a: 1} }`; function f() { return '}'; }");
        Assert.Single(top);
    }
}

/// <summary>A script's source kept a byte a character (Memory-Plan ME17): every read gives what the string gave.</summary>
public class ScriptSourceTests
{
    /// <summary>40,000 characters of code, with the given ones at given places: at both ends of a segment, across one, and in the last.</summary>
    static string Text(params (int At, string What)[] marks)
    {
        var text = new System.Text.StringBuilder();
        while (text.Length < 40_000)
            text.Append("var é").Append(text.Length).Append(" = 1;\r\n");
        text.Length = 40_000;
        foreach (var (at, what) in marks)
            text.Remove(at, what.Length).Insert(at, what);
        return text.ToString();
    }

    public static TheoryData<string> Texts => new()
    {
        "",
        "short → wide",
        Text(),
        Text((0, "→")),
        Text((4095, "😀"), (39_999, "\u2028")),
        Text(Enumerable.Range(0, 10).Select(i => (i * 4096, "→")).ToArray()),      // every segment wide: kept as it is
    };

    [Theory, MemberData(nameof(Texts))]
    public void ReadsAsTheStringDoes(string text)
    {
        var source = new ScriptSource(text);
        Assert.Equal(text.Length, source.Length);
        Assert.Equal(text, source.ToString());
        for (int i = 0; i < text.Length; i += i % 4096 is > 2 and < 4090 ? 7 : 1)
            Assert.Equal(text[i], source[i]);
        foreach (int start in (int[])[0, 1, 4090, 4095, 4096, 8191, 12_288])
            foreach (int length in (int[])[0, 1, 2, 4096, 9000])
                if (start + length <= text.Length)
                    Assert.Equal(text.Substring(start, length), source.Substring(start, length));
    }

    [Fact]
    public void LatinTextTakesAByteACharacter()
    {
        string text = Text((20_000, "→"));
        new ScriptSource(text);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var source = new ScriptSource(text);
        long kept = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.InRange(kept, 40_000, 40_000 + 3 * 4096);
        GC.KeepAlive(source);
    }

    /// <summary>toString, a lazy parse, a cached script's fallback and an error's position all read the kept source.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ScriptsReadTheirSourceBack(bool wide)
    {
        string padding = "/* " + new string('é', 10_000) + (wide ? "→" : "") + " */\n";
        string function = "function late(a) { /* ü */ 'use strict'; return typeof this + a + (wide => 'ÿ" + (wide ? "→" : "") + "')(); }";
        string script = padding + function + "\nvar text = late.toString();\nfunction fail() { return new Error('x').stack; }";
        var cache = new MemoryCodeCache();
        for (int visit = 0; visit < 2; visit++)
        {
            var realm = new Realm();
            ScriptCompiler.Install(realm);
            var options = new CompileOptions { Lazy = true, CodeCache = cache, SourceName = "s.js" };
            ScriptCompiler.Compile(realm, script, options).Run();
            ScriptCompiler.PersistCodeCache(realm);
            Assert.Equal(function, ScriptCompiler.Evaluate(realm, "text").O);
            Assert.Equal("undefined1ÿ" + (wide ? "→" : ""), ScriptCompiler.Evaluate(realm, "late(1)").O);
            Assert.Contains("s.js:4:26", (string)ScriptCompiler.Evaluate(realm, "fail()").O);
        }
    }
}
