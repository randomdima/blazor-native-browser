using System.Text;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Tests.JavaScript;

/// <summary>Long bodies split into chunks (Youtube-Plan YT2): the same results as one method, and methods of bounded size.</summary>
public class ChunkTests
{
    static string Run(string source, int chunkChars, bool lazy, bool tier0 = true)
    {
        var options = new CompileOptions { Lazy = lazy, Tier0 = tier0, ChunkChars = chunkChars, CodeCache = null };
        var realm = new Realm();
        ScriptCompiler.Install(realm, options);
        return Conversions.ToDisplayString(ScriptCompiler.Compile(realm, source, options).Run());
    }

    /// <summary>Each source split at nearly every statement (a chunk of 8 characters) gives what it gives whole.</summary>
    [Theory]
    // Bindings of every kind across chunks, a return from a try with a finally, arguments, this and a class.
    [InlineData("""
        var out = [];
        function f(a, b) {
          'use strict';
          var x = 1; let y = 2; const z = 3;
          out.push(a + b + x + y + z);
          x++; y++;
          if (a > 100) { return 'early'; }
          try {
            var t = 10;
            out.push(t + x);
            if (b === 7) return 'in-try';
            out.push('after');
          } finally { out.push('finally'); }
          class K { m() { return z * 2; } }
          out.push(new K().m());
          function hoisted() { return x + y; }
          out.push(hoisted());
          { let inner = 5; out.push(inner + y); function blockFn() { return inner; } out.push(blockFn()); }
          out.push(this === undefined, arguments.length);
          var g = () => x + arguments[0];
          out.push(g());
          label: { out.push('l'); if (x) break label; out.push('not'); }
          for (var i = 0; i < 3; i++) { if (i === 1) continue; out.push('i' + i); }
          return x * 100 + y;
        }
        out.push(f(1, 2), f(1, 7), f(200, 1));
        out.join();
        """)]
    // The temporal dead zone across chunks, a var read before its statement, a sloppy function's mapped arguments.
    [InlineData("""
        var out = [];
        function g() {
          out.push(typeof later);
          try { out.push(tdz); } catch (e) { out.push(e.constructor.name); }
          let tdz = 1;
          out.push(tdz);
          var later = function () { return 1; };
          var read = () => late;
          try { read(); } catch (e) { out.push(e.constructor.name); }
          let late = 2;
          out.push(read());
        }
        g();
        function sloppy(a) { arguments[0] = 9; var q = a; return q; }
        out.push(sloppy(1));
        out.join();
        """)]
    // Methods: this, super; a return from nested try blocks; a module wrapper's try around everything.
    [InlineData("""
        var out = [];
        var o = { m() { var a1 = 1; var a2 = this === o; return a1 + '' + a2; } };
        class Base { hi() { return 'hi'; } }
        class D extends Base { hi() { var r = super.hi(); var s = r + '!'; return s; } }
        function deep() {
          try {
            var a = 1;
            try { var b = 2; if (a + b === 3) return 'deep'; } catch (e) { out.push(e); }
          } catch (e2) { out.push(e2); }
          return 'no';
        }
        (function (_) {
          var window = this;
          try { var r = _.r; _.f = function () { return r + 1; }; out.push(_.f()); } catch (e) { out.push('x'); }
          try { var C = _.missing.c; out.push('not'); } catch (e) { out.push(e.constructor.name); }
          try { _.g = function () { return C; }; out.push(String(_.g())); } catch (e) { out.push('y'); }
        }).call(this, { r: 41 });
        out.push(o.m(), new D().hi(), deep());
        out.join();
        """)]
    // A script's completion value through chunks, and top-level lexical and var declarations.
    [InlineData("""
        let a = 1;
        const b = 2;
        var c = a + b;
        class E { get v() { return c; } }
        if (c === 3) { 'branch'; } else { 'other'; }
        var d = new E().v;
        d + 'x';
        var e = 5;
        """)]
    public void SplitBodiesGiveTheSameResults(string source)
    {
        foreach (bool lazy in (bool[])[true, false])
        {
            string whole = Run(source, 0, lazy);
            Assert.Equal(whole, Run(source, 8, lazy));
            Assert.Equal(whole, Run(source, 8, lazy, tier0: false));
        }
    }

    [Fact]
    public void AnErrorInAChunkShowsTheFunctionsFrameOnce()
    {
        const string source = """
            function wrapper(o) {
              var a = 1;
              var b = 2;
              {
                var c = a + b;
                return o.missing.value + c;
              }
            }
            var stack;
            try { wrapper({}); } catch (e) { stack = e.stack; }
            stack;
            """;
        string expected = "TypeError: Cannot read properties of undefined (reading 'value')\n    at wrapper (t.js:6:22)\n    at t.js:10:7";
        foreach (int chunkChars in (int[])[0, 8])
        {
            var options = new CompileOptions { ChunkChars = chunkChars, SourceName = "t.js", CodeCache = null };
            var realm = new Realm();
            ScriptCompiler.Install(realm, options);
            Assert.Equal(expected, Conversions.ToString(ScriptCompiler.Compile(realm, source, options).Run()));
        }
    }

    [Fact]
    public void ASplitScriptRunsTheSameFromACodeCacheImage()
    {
        var cache = new MemoryCodeCache();
        var options = new CompileOptions { ChunkChars = 8, CodeCache = cache, SourceName = "t.js" };
        // Past the cache's minimum size; the padding shares the first line, so the frames' lines stay.
        string source = "/*" + new string('-', ScriptCompiler.CodeCacheMinChars) + "*/" + """
            function wrapper(o) {
              var a = 1;
              let b = 2;
              {
                var c = a + b;
                return o.missing.value + c;
              }
            }
            var stack, sum = 0;
            for (var i = 0; i < 3; i++) sum += i;
            try { wrapper({}); } catch (e) { stack = e.stack; }
            sum + '|' + stack;
            """;
        const string expected = "3|TypeError: Cannot read properties of undefined (reading 'value')\n    at wrapper (t.js:6:22)\n    at t.js:11:7";
        var first = new Realm();
        ScriptCompiler.Install(first, options);
        var compiled = ScriptCompiler.Compile(first, source, options);
        Assert.False(compiled.FromCache);
        Assert.Equal(expected, Conversions.ToString(compiled.Run()));
        ScriptCompiler.PersistCodeCache(first);
        var second = new Realm();
        ScriptCompiler.Install(second, options);
        var cached = ScriptCompiler.Compile(second, source, options);
        Assert.True(cached.FromCache);
        Assert.Equal(expected, Conversions.ToString(cached.Run()));
    }

    [Fact]
    public void AModuleSplitKeepsItsExports()
    {
        var options = new CompileOptions { ChunkChars = 8, CodeCache = null };
        var realm = new Realm { ModuleLoader = new OneModule("""
            export let count = 1;
            export function bump() { count++; return count; }
            var local = bump();
            export default local * 10;
            export const late = count + local;
            """) };
        ScriptCompiler.Install(realm, options);
        var promise = (PromiseObject)ScriptCompiler.ImportModule(realm, "m.js").O;
        ((MicrotaskQueue)realm.Jobs).RunJobs();
        var ns = promise.Result.AsObject;
        string exports = string.Join(",", new[] { "count", "default", "late" }.Select(k => Conversions.ToString(ns.Get(k))));
        Assert.Equal("2,20,4", exports);
        Assert.Equal("3", Conversions.ToString(((JsFunction)ns.Get("bump").O).Call0(JsValue.Undefined)));
    }

    sealed class OneModule(string text) : IModuleLoader
    {
        public string Resolve(string specifier, string referrerUrl) => specifier;
        public void Fetch(string url, ModuleType type, Action<string> loaded, Action<JsValue> failed) => loaded(text);
    }

    /// <summary>A module wrapper in Closure Compiler's form, as YouTube's app script is: one function called once whose
    /// body is <paramref name="modules"/> <c>try</c> blocks of definitions.</summary>
    static string Wrapper(int modules)
    {
        var sb = new StringBuilder("var log = [];\n(function (_) {\n  var window = this;\n");
        for (int m = 0; m < modules; m++)
        {
            sb.Append("  try {\n");
            sb.Append($"    var a{m} = _.base + {m}, b{m};\n");
            for (int i = 0; i < 20; i++)
                sb.Append($"    _.f{m}_{i} = function (x) {{ return x + a{m} + {i}; }};\n");
            sb.Append($"    b{m} = _.f{m}_18(a{m});\n");
            sb.Append($"    if (b{m} % 2 === 0) log.push(b{m}); else _.odd = (_.odd || 0) + 1;\n");
            sb.Append("  } catch (e) { _.dump(e); }\n");
        }
        sb.Append("}).call(this, { base: 1, dump: function (e) { log.push('error ' + e); } });\nlog.length + ',' + log[log.length - 1];\n");
        return sb.ToString();
    }

    /// <summary>The JIT's cost grows with the square of a method's size (YouTube's 7 MB wrapper body took 44 s, 41 of it
    /// encoding its GC information): split, the wrapper's largest method stays small however many modules it holds, and
    /// its compile time grows about linearly.</summary>
    [Fact]
    public void ALongWrapperCompilesInBoundedMethodsAndLinearTime()
    {
        (string Result, int Largest, double JitMs) Measure(int modules)
        {
            var options = new CompileOptions { ChunkChars = 2048, CodeCache = null };
            var realm = new Realm();
            ScriptCompiler.Install(realm, options);
            var jit = System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
            var script = ScriptCompiler.Compile(realm, Wrapper(modules), options);
            string result = Conversions.ToDisplayString(script.Run());
            return (result, script.Statistics.LargestMethodIl, (System.Runtime.JitInfo.GetCompilationTime(currentThread: true) - jit).TotalMilliseconds);
        }
        Measure(20);
        var small = Measure(100);
        var large = Measure(800);
        Assert.Equal("100,218", small.Result);
        Assert.Equal("800,1618", large.Result);
        Assert.InRange(large.Largest, 1, 64 * 1024);
        Assert.InRange(large.Largest, 1, 2 * small.Largest);
        Assert.InRange(large.JitMs, 0, 16 * Math.Max(small.JitMs, 5));
    }

    /// <summary>A bundle's wrapper, called in place, and its chunks run once: they get no promoter and keep no nodes, while
    /// the functions in it do, and one called in place inside a loop or with a loop of its own (Memory-Plan ME14).</summary>
    [Theory]
    [InlineData("(function (w) { STATEMENTS })(globalThis);")]
    [InlineData("(function (w) { STATEMENTS }).call(this, globalThis);")]
    [InlineData("(w => { (function () { STATEMENTS })(); })(globalThis);")]
    [InlineData("{ let w = globalThis; STATEMENTS }")]
    public void CodeThatRunsOnceKeepsNoNodes(string wrapper)
    {
        var statements = string.Join('\n', Enumerable.Range(0, 40).Select(i => $"w.v{i} = [{i}, {i}, {i}].length + (w.v{i - 1} || 0);"));
        const string kept = """
            w.hot = function (x) { var y = x + 1; return y * 2; };
            for (var i = 0; i < 2; i++) (function (n) { w['f' + n] = n; })(i);
            (function () { var t = 0; for (var k = 0; k < 9; k++) t += k; w.t = t; })();
            w.hot(1);
            """;
        var options = new CompileOptions { Lazy = true, Tier0 = true, Tier0Loops = true, ChunkChars = 200, PrefetchChunks = false, BackgroundPromotion = false, CodeCache = null };
        var realm = new Realm();
        ScriptCompiler.Install(realm, options);
        var unit = new CompilationUnit(realm, wrapper.Replace("STATEMENTS", statements + kept), options);
        new CompiledScript(realm, unit.CompileScript(), unit.Statistics).Run();
        Assert.Equal("120,36,0,1", Conversions.ToDisplayString(ScriptCompiler.Evaluate(realm, "[v39, t, f0, f1].join()", options)));

        var functions = new List<FunctionInfo>();
        void Collect(FunctionInfo f)
        {
            functions.Add(f);
            foreach (var child in f.Children)
                Collect(child);
        }
        Collect(unit.Script);
        Assert.True(functions.Count(f => f.ChunkOf is not null) > 5);
        var chunksWithLoops = functions.Where(f => f.ChunkOf is not null && f.Node is not null).ToList();
        Assert.True(chunksWithLoops.Count <= 1);
        var called = functions.Where(f => f.Kind == FunctionKind.Normal && f.ChunkOf is null && f.Children.Count == 0 && f.Tier0).ToList();
        Assert.Equal(3, called.Count);
        Assert.All(called, f => Assert.NotNull(f.Code.Promoter));
        Assert.All(called, f => Assert.NotNull(f.Node));
    }
}
