using System.Runtime.CompilerServices;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Tests.JavaScript;

/// <summary>Error stacks (Browser-Plan "Error stacks"): V8's string, each frame's function and position, in every tier.</summary>
public class ErrorStackTests
{
    static Realm NewRealm(CompileOptions options = null)
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm, options);
        return realm;
    }

    static string Run(Realm realm, string source, CompileOptions options) =>
        Conversions.ToString(ScriptCompiler.Compile(realm, source, options).Run());

    /// <summary>A property read of undefined three calls deep, caught two frames below: <c>looping</c> has a loop, so it
    /// is optimised from the start; the others are tier-0 methods, or promoted after <c>warm</c> calls.</summary>
    const string Nested = """
        function leaf(o) {
          var k = 1;
          return o.missing.value + k;
        }
        function middle(o) {
          var r = leaf(o);
          return r;
        }
        function looping(o) {
          var s = 0;
          for (var i = 0; i < 2; i++)
            s += middle(o);
          return s;
        }
        function report(warm) {
          for (var i = 0; i < warm; i++) middle({ missing: { value: 1 } });
          try { looping({}); } catch (e) { String(e); return e.stack; }
        }
        report(WARM);
        """;

    const string NestedStack = """
        TypeError: Cannot read properties of undefined (reading 'value')
            at leaf (https://example.test/a.js:3:20)
            at middle (https://example.test/a.js:6:11)
            at looping (https://example.test/a.js:12:10)
            at report (https://example.test/a.js:17:9)
        """;

    [Theory]
    [InlineData(true, true, 0)]
    [InlineData(true, true, 200)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 0)]
    [InlineData(false, false, 200)]
    public void FramesNameTheFunctionsAndTheirPositionsInEveryTier(bool tier0, bool lazy, int warm)
    {
        var options = new CompileOptions { Tier0 = tier0, Lazy = lazy, SourceName = "https://example.test/a.js", CodeCache = null };
        Assert.Equal(NestedStack.ReplaceLineEndings("\n"), Run(NewRealm(options), Nested.Replace("WARM", warm.ToString()), options));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FramesAreTheSameFromACodeCacheImage(bool tier0)
    {
        var cache = new MemoryCodeCache();
        var options = new CompileOptions { Tier0 = tier0, CodeCache = cache, SourceName = "https://example.test/a.js" };
        // Past the cache's minimum size; the padding shares the first line, so the frames' lines stay.
        string source = "/*" + new string('-', ScriptCompiler.CodeCacheMinChars) + "*/" + Nested.Replace("WARM", "200");
        var first = NewRealm(options);
        var compiled = ScriptCompiler.Compile(first, source, options);
        Assert.False(compiled.FromCache);
        Assert.Equal(NestedStack.ReplaceLineEndings("\n"), Conversions.ToString(compiled.Run()));
        ScriptCompiler.PersistCodeCache(first);
        var second = NewRealm(options);
        var cached = ScriptCompiler.Compile(second, source, options);
        Assert.True(cached.FromCache);
        Assert.Equal(NestedStack.ReplaceLineEndings("\n"), Conversions.ToString(cached.Run()));
    }

    [Fact]
    public void AnErrorNotThrownHasTheStackItWasMadeIn()
    {
        var realm = NewRealm();
        string stack = Run(realm, """
            function make(m) { var e = new Error(m); return e; }
            function outer() { var e = make("x"); return e; }
            var made = outer();
            made.message = "read later";
            made.stack;
            """, new CompileOptions { SourceName = "t.js" });
        Assert.Equal("Error: read later\n    at make (t.js:1:28)\n    at outer (t.js:2:28)\n    at t.js:3:12", stack);
    }

    [Fact]
    public void ThrowsKeepTheirOwnPositionsAndAFinallyFrameOnce()
    {
        var realm = NewRealm();
        string stacks = Run(realm, """
            function thrower() { var a = 1; throw new RangeError("r" + a); }
            function viaFinally() { try { thrower(); } finally { String(1); } }
            function missing() { var b = 2; return undefinedName + b; }
            var log = [];
            try { viaFinally(); } catch (e) { log.push(e.stack); }
            try { missing(); } catch (e) { log.push(e.stack); }
            try { (void 0)(); } catch (e) { log.push(e.stack); }
            log.join("\n--\n");
            """, new CompileOptions { SourceName = "t.js" });
        Assert.Equal("""
            RangeError: r1
                at thrower (t.js:1:39)
                at viaFinally (t.js:2:31)
                at t.js:5:7
            --
            ReferenceError: undefinedName is not defined
                at missing (t.js:3:40)
                at t.js:6:7
            --
            TypeError: undefined is not a function
                at t.js:7:8
            """.ReplaceLineEndings("\n"), stacks);
    }

    [Fact]
    public void GeneratorAndAsyncFramesAreOneFrameEach()
    {
        var realm = NewRealm();
        string stacks = Run(realm, """
            var log = [];
            function* gen() { yield 1; var x = 2; throw new Error("gen" + x); }
            function drive() { var g = gen(); g.next(); g.next(); }
            try { drive(); } catch (e) { log.push(e.stack); }
            async function later() { await null; var y = 3; throw new Error("async" + y); }
            later().catch(e => log.push(e.stack));
            0;
            """, new CompileOptions { SourceName = "t.js" });
        ((MicrotaskQueue)realm.Jobs).RunJobs();
        Assert.Equal("""
            Error: gen2
                at gen (t.js:2:45)
                at drive (t.js:3:47)
                at t.js:4:7
            --
            Error: async3
                at later (t.js:5:55)
            """.ReplaceLineEndings("\n"), Run(realm, "log.join('\\n--\\n')", new CompileOptions()));
    }

    [Fact]
    public void UncaughtErrorsHaveTheirStackForTheHost()
    {
        var realm = NewRealm();
        var e = Assert.Throws<JsException>(() => Run(realm, """
            function inner(o) { var z = 0; return o.p.q + z; }
            function outer() { var v = inner({}); return v; }
            outer();
            """, new CompileOptions { SourceName = "t.js" }));
        var error = (JsObject)e.GetValue(realm).O;
        Assert.Equal("TypeError: Cannot read properties of undefined (reading 'q')\n    at inner (t.js:1:43)\n    at outer (t.js:2:28)\n    at t.js:3:1",
            Conversions.ToString(error.Get("stack")));
    }

    [Fact]
    public void CaptureStackTraceAndTheLimitFollowV8()
    {
        var realm = NewRealm();
        string result = Run(realm, """
            var log = [];
            function MyError(m) { this.message = m; Error.captureStackTrace(this, MyError); }
            MyError.prototype = Object.create(Error.prototype);
            MyError.prototype.name = "MyError";
            function a() { var e = new MyError("m"); return e; }
            function b() { var e = a(); return e; }
            log.push(b().stack);
            var plain = {};
            function c() { Error.captureStackTrace(plain); return 0; }
            c();
            log.push(plain.stack, Object.getOwnPropertyDescriptor(plain, "stack").enumerable);
            Error.stackTraceLimit = 1;
            log.push(b().stack);
            Error.stackTraceLimit = "none";
            log.push(String(new Error("x").stack));
            Error.stackTraceLimit = 0;
            log.push(new Error("y").stack);
            log.join("\n--\n");
            """, new CompileOptions { SourceName = "t.js" });
        Assert.Equal("""
            MyError: m
                at a (t.js:5:24)
                at b (t.js:6:24)
                at t.js:7:10
            --
            Error
                at c (t.js:9:22)
                at t.js:10:1
            --
            false
            --
            MyError: m
                at a (t.js:5:24)
            --
            undefined
            --
            Error: y
            """.ReplaceLineEndings("\n"), result);
    }

    [Fact]
    public void StackIsAnAccessorOnErrorPrototype()
    {
        var realm = NewRealm();
        Assert.Equal("false|function|function|true|written|true|undefined|undefined", Run(realm, """
            var e = new TypeError("t");
            var d = Object.getOwnPropertyDescriptor(Error.prototype, "stack");
            var before = Object.prototype.hasOwnProperty.call(e, "stack");
            var isString = typeof e.stack === "string";
            e.stack = "written";
            var own = Object.getOwnPropertyDescriptor(e, "stack");
            [before, typeof d.get, typeof d.set, isString, e.stack, own.writable, String(d.get.call({})), String(Error.prototype.stack)].join("|");
            """, new CompileOptions()));
    }

    /// <summary>The tables naming a method's function, and reflection's caches of the emitted types, go with their realm
    /// (Memory-Plan ME25).</summary>
    [Fact]
    public void TheMethodsOfARealmLeftAreCollected()
    {
        var left = RunAndLeave();
        Assert.Contains(left, static l => l.What == "type");
        Assert.Contains(left, static l => l.What == "dynamic method");
        for (int i = 0; i < 10 && left.Any(static l => l.Kept.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.Empty(left.Where(static l => l.Kept.IsAlive).Select(static l => l.What));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static List<(string What, WeakReference Kept)> RunAndLeave()
    {
        var options = new CompileOptions { Tier0 = true, Lazy = true, SourceName = "left.js", CodeCache = null, BackgroundPromotion = false };
        var realm = NewRealm(options);
        Assert.Contains("at cold (left.js:", Run(realm, """
            function cold(o) { var k = 1; return o.missing.value + k; }
            function hot(a) { var b = a + 1; return b; }
            function run() { for (var i = 0; i < 100; i++) hot(i); }
            function* gen() { yield 1; }
            run(); run(); run();
            [...gen()];
            var stack; try { cold({}); } catch (e) { stack = e.stack; } stack;
            """, options));
        var left = new List<(string, WeakReference)> { ("realm", new(realm)) };
        foreach (string name in (string[])["cold", "run", "gen"])
        {
            var code = ((ScriptFunction)realm.GlobalObject.Get(name).O).Code;
            left.Add(("code", new(code)));
            left.Add(code.Delegate.Method.DeclaringType is { } type ? ("type", new(type)) : ("dynamic method", new(code.Delegate)));
        }
        return left;
    }
}
