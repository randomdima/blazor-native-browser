using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Tests.JavaScript;

/// <summary>The code cache (Browser-Plan JS9): a script compiled, its image saved and loaded into a fresh realm, run there
/// with the same results, whether the image holds every function that ran or only the top level.</summary>
public class CodeCacheTests
{
    /// <summary>Past <see cref="ScriptCompiler.CodeCacheMinChars"/>, so the cache takes the source.</summary>
    static string Padded(string source) => "/*" + new string('-', ScriptCompiler.CodeCacheMinChars) + "*/\n" + source;

    const string Program = """
        var log = [];
        function fib(n) { return n < 2 ? n : fib(n - 1) + fib(n - 2); }
        function makeCounter() { let c = 0; return { inc: () => ++c, get value() { return c; } }; }
        class Point {
            #x;
            constructor(x, y) { this.#x = x; this.y = y; }
            get x() { return this.#x; }
            static origin() { return new Point(0, 0); }
            norm() { return Math.hypot(this.#x, this.y); }
        }
        class Point3 extends Point { z = 3; static count = 1; static { Point3.count++; } }
        function* range(n) { for (let i = 0; i < n; i++) yield i; }
        async function later(v) { await null; log.push(v); return v * 2; }
        function tag(strings, ...values) { return strings.raw.join('|') + values.join(','); }
        function sum(arr) { let s = 0; for (const x of arr) s += x; return s; }
        function lazyOuter(a) { function inner(b) { return function deepest(c) { return a + b + c; }; } return inner(a * 2); }
        function loop() { let s = 0; for (let i = 0; i < 2000; i++) s += helper(i); return s; }
        function helper(i) { return i % 7; }
        function withArgs() { return arguments.length + [...arguments].join(''); }
        function evalUser(x) { return eval('x + 1'); }
        function run(k) {
            const c = makeCounter();
            for (let i = 0; i < 50; i++) c.inc();
            later(k);
            return [fib(12), c.value, new Point3(3, 4).norm(), Point3.count, Point.origin().x, new Point3(1, 1).z, [...range(5)].join(''),
                tag`a${1}b${2}c`, sum([1, 2, 3]), lazyOuter(1)(10), loop(), /a(b+)c/.exec('xabbbc')[1], String(10n ** 20n),
                JSON.stringify({ a: 1, b: [2] }), withArgs(1, 2, 3), evalUser(k)].join(';');
        }
        var r = '';
        for (let k = 0; k < 40; k++) r = run(k);
        r;
        """;

    static Realm NewRealm(ICodeCache cache)
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm, new CompileOptions { CodeCache = cache });
        return realm;
    }

    static string Run(Realm realm, CompiledScript script)
    {
        var result = script.Run().ToString();
        ((MicrotaskQueue)realm.Jobs).RunJobs();
        return result + "|" + ScriptCompiler.Evaluate(realm, "log.join(',')", new CompileOptions { CodeCache = null });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ScriptRunsTheSameFromItsImage(bool persistAfterRunning)
    {
        var cache = new MemoryCodeCache();
        var options = new CompileOptions { CodeCache = cache };
        string source = Padded(Program);
        var first = NewRealm(cache);
        var compiled = ScriptCompiler.Compile(first, source, options);
        Assert.False(compiled.FromCache);
        string expected = null;
        if (persistAfterRunning)
            expected = Run(first, compiled);
        ScriptCompiler.PersistCodeCache(first);
        expected ??= Run(first, compiled);

        var second = NewRealm(cache);
        var cached = ScriptCompiler.Compile(second, source, options);
        Assert.True(cached.FromCache);
        Assert.Equal(expected, Run(second, cached));

        // A third realm shares the loaded image with the second.
        var third = NewRealm(cache);
        var again = ScriptCompiler.Compile(third, source, options);
        Assert.True(again.FromCache);
        Assert.Equal(expected, Run(third, again));
    }

    /// <summary>A function the image lacks, compiled by the fallback, calling directly a cached function that the
    /// fallback's lazy analysis had not parsed: the call was emitted with no parameters for two arguments, invalid IL
    /// (Tech-Debt J27: TodoMVC Vue's toggle on its second run).</summary>
    [Fact]
    public void FallbackCallsACachedFunctionNotParsedYet()
    {
        var cache = new MemoryCodeCache();
        var options = new CompileOptions { CodeCache = cache, Lazy = true };
        string source = Padded("""
            function q(a, b) { var t = a + b; return t * 2; }
            function caller() { return q(1, 2) + q(3, 4); }
            var first = q(5, 6);
            typeof second !== 'undefined' ? globalThis.caller() : first;
            """);
        var one = NewRealm(cache);
        Assert.Equal(22.0, ScriptCompiler.Compile(one, source, options).Run().D);
        ScriptCompiler.PersistCodeCache(one);
        var two = NewRealm(cache);
        two.GlobalObject.FastSet("second", JsValue.True);
        var cached = ScriptCompiler.Compile(two, source, options);
        Assert.True(cached.FromCache);
        Assert.Equal(20.0, cached.Run().D);
    }

    /// <summary>Once a recording is saved nothing keeps its builders, though the script lives on: a function's IL locals
    /// did, each reaching its whole recording (Memory-Plan ME10).</summary>
    [Fact]
    public void ASavedRecordingIsReleasedWhileItsScriptLives()
    {
        var realm = NewRealm(null);
        var unit = new CompilationUnit(realm, Padded(Program), new CompileOptions { CodeCache = new MemoryCodeCache() });
        var assembly = RunAndSave(realm, unit);
        for (int i = 0; i < 10 && assembly.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.False(assembly.IsAlive);
        Assert.Equal("377", ScriptCompiler.Evaluate(realm, "fib(14)", new CompileOptions { CodeCache = null }).ToString());
        GC.KeepAlive(unit);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static WeakReference RunAndSave(Realm realm, CompilationUnit unit)
    {
        CodeCaching.StartRecorder(unit, "recording");
        var root = unit.CompileScript();
        unit.Recorder.Root = root;
        new CompiledScript(realm, root, unit.Statistics).Run();
        var assembly = new WeakReference(typeof(CodeRecorder).GetField("assembly", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(unit.Recorder));
        unit.Persist();
        Assert.NotNull(unit.Options.CodeCache.Load("recording"));
        return assembly;
    }

    /// <summary>An image is kept while a realm that loaded it lives, unloaded once none has used it for the time given,
    /// and loaded again after that (Memory-Plan ME27).</summary>
    [Fact]
    public void AKeptImageIsReleasedOnceNoRealmUsesIt()
    {
        var cache = new MemoryCodeCache();
        string source = Padded(Program + "\n// " + Guid.NewGuid());
        var recorded = NewRealm(cache);
        ScriptCompiler.Compile(recorded, source, new CompileOptions { CodeCache = cache }).Run();
        ScriptCompiler.PersistCodeCache(recorded);

        var assembly = UsedPastTheQuietTime(cache, source);
        Collect(assembly);
        Assert.True(assembly.IsAlive);
        ScriptCompiler.ReleaseUnusedCodeImages(TimeSpan.Zero);
        Collect(assembly);
        Assert.False(assembly.IsAlive);
        Assert.True(LoadedImage(cache, source).Assembly.IsAlive);
    }

    /// <summary>An image whose realm lives past the time after which an unused one is released, then is let go.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static WeakReference UsedPastTheQuietTime(ICodeCache cache, string source)
    {
        var (realm, assembly) = LoadedImage(cache, source);
        Thread.Sleep(50);
        ScriptCompiler.ReleaseUnusedCodeImages(TimeSpan.FromMilliseconds(40));
        GC.KeepAlive(realm);
        return assembly;
    }

    static void Collect(WeakReference until)
    {
        for (int i = 0; i < 10 && until.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    /// <summary>A new realm that ran <paramref name="source"/> from its image, and the image's assembly.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static (Realm Realm, WeakReference Assembly) LoadedImage(ICodeCache cache, string source)
    {
        var realm = NewRealm(cache);
        var options = new CompileOptions { CodeCache = cache };
        var script = ScriptCompiler.Compile(realm, source, options);
        Assert.True(script.FromCache);
        script.Run();
        var image = CodeImage.Open(cache.Load(CodeImage.Key(source, options, module: false)), realm).Image;
        return (realm, new WeakReference(image.Method(0).Module.Assembly));
    }

    /// <summary>A cache that keeps the keys stored in it.</summary>
    sealed class KeyedCache : ICodeCache
    {
        readonly MemoryCodeCache inner = new();
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Stored = new();
        public byte[] Load(string key) => inner.Load(key);
        public void Store(string key, byte[] image)
        {
            Stored.Enqueue(key);
            inner.Store(key, image);
        }
    }

    /// <summary>A large script's image whose load needed a fallback unit is marked so in the cache, once, for later
    /// processes to begin that analysis ahead (Tech-Debt J25); a small script's is not.</summary>
    [Theory]
    [InlineData(70_000, true)]
    [InlineData(0, false)]
    public void AFallbackIsMarkedForLaterLoads(int padding, bool marked)
    {
        var cache = new KeyedCache();
        var options = new CompileOptions { CodeCache = cache, Lazy = true, BackgroundPromotion = true };
        string source = Padded("/*" + new string('-', padding) + """
            */
            function q(a, b) { return a + b; }
            function caller() { return q(1, 2) + q(3, 4); }
            typeof second !== 'undefined' ? globalThis.caller() : q(5, 6);
            """);
        var one = NewRealm(cache);
        Assert.Equal(11.0, ScriptCompiler.Compile(one, source, options).Run().D);
        ScriptCompiler.PersistCodeCache(one);
        for (int visit = 0; visit < 2; visit++)
        {
            var next = NewRealm(cache);
            next.GlobalObject.FastSet("second", JsValue.True);
            var cached = ScriptCompiler.Compile(next, source, options);
            Assert.True(cached.FromCache);
            Assert.Equal(10.0, cached.Run().D);
        }
        for (int i = 0; i < 200 && marked && !cache.Stored.Any(k => k.StartsWith("fallback-", StringComparison.Ordinal)); i++)
            Thread.Sleep(10);
        Assert.Equal(marked ? 1 : 0, cache.Stored.Count(k => k.StartsWith("fallback-", StringComparison.Ordinal)));
    }

    /// <summary>A cached tier-0 function promoted on the second run, its promotion not recorded: the fallback had not
    /// parsed it (Tech-Debt J27, the NullReferenceException that followed the first fix on TodoMVC Vue).</summary>
    [Fact]
    public void FallbackPromotesACachedFunctionNotParsedYet()
    {
        var cache = new MemoryCodeCache();
        var options = new CompileOptions { CodeCache = cache, Lazy = true, Tier0 = true };
        string source = Padded("""
            function hot(x) { var y = x + 1; return y * 2; }
            var s = 0, n = typeof second !== 'undefined' ? 200 : 3;
            for (var i = 0; i < n; i++) s += hot(i);
            s;
            """);
        var one = NewRealm(cache);
        Assert.Equal(12.0, ScriptCompiler.Compile(one, source, options).Run().D);
        ScriptCompiler.PersistCodeCache(one);
        var two = NewRealm(cache);
        two.GlobalObject.FastSet("second", JsValue.True);
        var cached = ScriptCompiler.Compile(two, source, options);
        Assert.True(cached.FromCache);
        Assert.Equal(40200.0, cached.Run().D);
    }

    [Fact]
    public void DamagedImageCompilesAgain()
    {
        var cache = new MemoryCodeCache();
        var options = new CompileOptions { CodeCache = cache };
        string source = Padded("function f(x) { return x * 3; } f(14);");
        var first = NewRealm(cache);
        Assert.Equal(42.0, ScriptCompiler.Compile(first, source, options).Run().D);
        ScriptCompiler.PersistCodeCache(first);
        string key = Assert.Single(KeysOf(cache));
        var data = cache.Load(key);
        cache.Store(key, data[..(data.Length / 2)]);
        var second = NewRealm(cache);
        var script = ScriptCompiler.Compile(second, source, options);
        Assert.False(script.FromCache);
        Assert.Equal(42.0, script.Run().D);
    }

    static IEnumerable<string> KeysOf(MemoryCodeCache cache)
    {
        var field = typeof(MemoryCodeCache).GetField("entries", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        return ((Dictionary<string, LinkedListNode<(string, byte[])>>)field.GetValue(cache)).Keys.ToList();
    }

    sealed class MemoryLoader(Dictionary<string, string> files) : IModuleLoader
    {
        public string Resolve(string specifier, string referrerUrl) => specifier.TrimStart('.', '/');

        public void Fetch(string url, ModuleType type, Action<string> loaded, Action<JsValue> failed) => loaded(files[url]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ModuleRunsTheSameFromItsImage(bool persistAfterRunning)
    {
        var files = new Dictionary<string, string>
        {
            ["main.js"] = Padded("""
                import { count, increment } from './counter.js';
                import * as ns from './counter.js';
                export function twice() { increment(); increment(); return count; }
                export const meta = typeof import.meta.url;
                let total = 0;
                for (let i = 0; i < 40; i++) total += twice();
                export default total + ns.count;
                """),
            ["counter.js"] = Padded("""
                export let count = 0;
                export function increment() { count++; }
                """),
        };
        var cache = new MemoryCodeCache();
        string Load(bool persist)
        {
            var realm = new Realm { ModuleLoader = new MemoryLoader(files) };
            ScriptCompiler.Install(realm, new CompileOptions { CodeCache = cache });
            var promise = (PromiseObject)ScriptCompiler.ImportModule(realm, "main.js").O;
            ((MicrotaskQueue)realm.Jobs).RunJobs();
            Assert.Equal(PromiseState.Fulfilled, promise.State);
            var ns = (JsObject)promise.Result.O;
            string result = $"{ns.Get("default")};{ns.Get("meta")};{((JsFunction)ns.Get("twice").O).Call(JsValue.Undefined, [])}";
            if (persist)
                ScriptCompiler.PersistCodeCache(realm);
            return result;
        }
        string expected;
        if (persistAfterRunning)
            expected = Load(persist: true);
        else
        {
            // Saved with only the top levels compiled.
            var realm = new Realm { ModuleLoader = new MemoryLoader(files) };
            // Recordings are held weakly: a module nothing keeps can be collected before it is saved.
            var modules = files.Select(f => ScriptCompiler.CompileModule(realm, f.Key, f.Value, new CompileOptions { CodeCache = cache, SourceName = f.Key })).ToList();
            ScriptCompiler.PersistCodeCache(realm);
            GC.KeepAlive(modules);
            expected = Load(persist: false);
        }
        int hits = ScriptCompiler.CodeCacheStatistics.Hits;
        Assert.Equal(expected, Load(persist: false));
        Assert.True(ScriptCompiler.CodeCacheStatistics.Hits >= hits + 2);
    }

    [Fact]
    public void MemoryCacheKeepsItsBound()
    {
        var memory = new MemoryCodeCache(maxBytes: 1500);
        memory.Store("a", new byte[1000]);
        memory.Store("b", new byte[1000]);
        Assert.Equal(1000, memory.Bytes);
        Assert.Null(memory.Load("a"));
        Assert.NotNull(memory.Load("b"));
    }

    [Fact]
    public void DiskCacheKeepsItsBound()
    {
        string directory = Path.Combine(Path.GetTempPath(), "bnb-code-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            var disk = new DiskCodeCache(directory, maxBytes: 3000);
            for (int i = 0; i < 5; i++)
                disk.Store("k" + i, new byte[1000]);
            Assert.True(Directory.GetFiles(directory).Sum(f => new FileInfo(f).Length) <= 3000);
            Assert.NotNull(disk.Load("k4"));
            Assert.Null(disk.Load("k0"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
