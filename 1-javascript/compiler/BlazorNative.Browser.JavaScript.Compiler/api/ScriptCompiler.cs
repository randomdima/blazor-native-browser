using System.Diagnostics;

namespace BlazorNative.Browser.JavaScript.Compiler;

public sealed class CompileOptions
{
    /// <summary>Skip plain functions' bodies at load and parse each at its first call (Browser-Plan §4.1, step 1).
    /// Early errors inside a skipped body then surface at that call (Tech-Debt J1).</summary>
    public bool Lazy { get; init; } = true;
    /// <summary>Emit a check of <see cref="ScriptCompiler.Deadline"/> at function entries and loop back edges, so a host
    /// (the test262 runner) can stop code that does not end.</summary>
    public bool InterruptChecks { get; init; }
    /// <summary>Call known callees with a direct IL <c>call</c> (Browser-Plan §4.1).</summary>
    public bool DirectCalls { get; init; } = true;
    /// <summary>Compile a function first as a tier-0 method (marked NoOptimization in a collectible assembly, so the JIT
    /// compiles it at minimal optimisation) and again optimised once hot (Tech-Debt J22).</summary>
    /// <remarks>Off where the runtime tiers <see cref="System.Reflection.Emit.DynamicMethod"/>s itself, which it says
    /// with the AppContext switch <c>BlazorNative.Browser.JavaScript.RuntimeTiersDynamicMethods</c> (os.net, whose
    /// DynamicMethods start at its tier 0 and whose emitted types cost 205 µs each: there the engine's tiers made GitHub
    /// settle about 3 s later and a benchmark's first iteration twice as slow, J22). The environment variable
    /// <c>BNB_JS_TIER0</c> overrides both ways, for measuring.</remarks>
    public bool Tier0 { get; init; } = Environment.GetEnvironmentVariable("BNB_JS_TIER0") is { } tier0
        ? tier0 != "0"
        : !(AppContext.TryGetSwitch("BlazorNative.Browser.JavaScript.RuntimeTiersDynamicMethods", out bool runtimeTiers) && runtimeTiers);
    /// <summary>With <see cref="Tier0"/>, functions with loops start at tier 0 too, their hot loops left for optimised
    /// code by <see cref="Osr"/> (J23, Jsfiddle-Plan JF7); otherwise they are compiled optimised from the start.</summary>
    /// <remarks>The environment variable <c>BNB_JS_TIER0_LOOPS=0</c> turns it off, for measuring.</remarks>
    public bool Tier0Loops { get; init; } = Environment.GetEnvironmentVariable("BNB_JS_TIER0_LOOPS") != "0";
    /// <summary>A tier-0 method's hot loop is left for an optimised method starting at its head (on-stack replacement,
    /// J23), so a long first call does not run to its end at tier 0.</summary>
    /// <remarks>The environment variable <c>BNB_JS_OSR=0</c> turns it off, for measuring.</remarks>
    public bool Osr { get; init; } = Environment.GetEnvironmentVariable("BNB_JS_OSR") != "0";
    /// <summary>With <see cref="Tier0"/>, generators and async functions start at tier 0 too, their calling and body
    /// methods promoted together; a suspended one resumes in the body it started in (J35, Jsfiddle-Plan JF7).</summary>
    /// <remarks>The environment variable <c>BNB_JS_TIER0_SUSPENDING=0</c> turns it off, for measuring.</remarks>
    public bool Tier0Suspending { get; init; } = Environment.GetEnvironmentVariable("BNB_JS_TIER0_SUSPENDING") != "0";
    /// <summary>With <see cref="Tier0"/>, a hot function's promotion is emitted and compiled by the JIT on a background
    /// thread, the function running its tier-0 method until the optimised one is ready (J22), as CoreCLR's own tier-1
    /// compiles run beside the code they replace; otherwise on the thread that made it hot.</summary>
    /// <remarks>The environment variable <c>BNB_JS_BACKGROUND_PROMOTION=0</c> turns it off, for measuring; the test262
    /// gate's tier pass does, so its promotions at every first call run what they compile.</remarks>
    public bool BackgroundPromotion { get; init; } = Environment.GetEnvironmentVariable("BNB_JS_BACKGROUND_PROMOTION") != "0";
    /// <summary>Keep locals that only ever hold numbers as <c>double</c> IL locals.</summary>
    public bool InferNumbers { get; init; } = true;
    /// <summary>A function body of at least twice this many characters (of its parse: skipped functions' bodies are not
    /// counted) runs as chunks of about this size, each a method of its own compiled at its first call (Youtube-Plan
    /// YT2): the JIT's cost grows with the square of a method's size. 0 never splits.</summary>
    /// <remarks>The environment variable <c>BNB_JS_CHUNK_CHARS</c> sets it, for measuring.</remarks>
    public int ChunkChars { get; init; } = int.TryParse(Environment.GetEnvironmentVariable("BNB_JS_CHUNK_CHARS"), out int chunk) ? chunk : 2048;
    /// <summary>A function's chunks are emitted and compiled on background threads once it is emitted, in source order,
    /// ahead of their calls (<see cref="ChunkPrefetch"/>).</summary>
    /// <remarks>The environment variable <c>BNB_JS_CHUNK_PREFETCH=0</c> turns it off, for measuring.</remarks>
    public bool PrefetchChunks { get; init; } = Environment.GetEnvironmentVariable("BNB_JS_CHUNK_PREFETCH") != "0";
    /// <summary>A code cache image's tier-0 methods compiled by the JIT ahead of their first calls, in the order they were
    /// emitted when the image was recorded, at its first load (<c>BNB_JS_IMAGE_PREFETCH=0</c> turns it off).</summary>
    public bool PrefetchImages { get; init; } = Environment.GetEnvironmentVariable("BNB_JS_IMAGE_PREFETCH") != "0";
    /// <summary>Let go of a function's nodes once nothing will emit it again (Memory-Plan ME3; <c>BNB_JS_DROP_NODES=0</c>
    /// keeps them, for measuring).</summary>
    public bool DropNodes { get; init; } = Environment.GetEnvironmentVariable("BNB_JS_DROP_NODES") != "0";
    /// <summary>Emit async functions' bodies as runtime-async methods instead of state machines. Off: measured slower
    /// to make and to compile at a first call, no faster per <c>await</c> (Browser-Plan JS3's results, "Runtime async").</summary>
    /// <remarks>The environment variable <c>BNB_JS_RUNTIME_ASYNC=1</c> turns it on by default, for measuring the two.</remarks>
    public bool RuntimeAsync { get; init; } = Environment.GetEnvironmentVariable("BNB_JS_RUNTIME_ASYNC") == "1";
    public string SourceName { get; init; } = "script";
    /// <summary>The URL <c>import()</c> in a script resolves against (the host's module loader decides what null means).</summary>
    public string BaseUrl { get; init; }
    /// <summary>The host keeps the source's string for as long as the script lives (an inline script's text node), so the
    /// engine shares it instead of keeping its own narrower copy (<see cref="ScriptSource"/>).</summary>
    public bool SourceShared { get; init; }
    /// <summary>Indirect eval code (or a direct one's fallback): its lexical declarations are its own, its vars and
    /// functions deletable globals (EvalDeclarationInstantiation).</summary>
    public bool IsEval { get; init; }
    /// <summary>Strict eval code: parsed as strict code, its top-level declarations its own, not the global object's.</summary>
    public bool StrictEval { get; init; }
    /// <summary>Where compiled scripts and modules are kept for a repeat visit (JS9); null compiles every time. Eval code
    /// and sources under <see cref="ScriptCompiler.CodeCacheMinChars"/> are never cached.</summary>
    public ICodeCache CodeCache { get; init; } = ScriptCompiler.DefaultCodeCache;
}

/// <summary>What one script's compilation cost, the compiler's own work only (the JIT's is not in it).</summary>
public sealed class CompilerStatistics
{
    public int SourceChars;
    /// <summary>The lazy pre-parse: the tokenizer pass that finds skippable functions.</summary>
    public double PreParseMs;
    /// <summary>Acornima's parses: the script (its skeleton when lazy) and each skipped function at its first call.</summary>
    public double ParseMs;
    public double AnalyzeMs;
    /// <summary>IL emission, up to the delegate's creation (whose cost is the runtime's).</summary>
    public double EmitMs;
    /// <summary>Functions emitted (compiled at their first call), the script's top level included.</summary>
    public int FunctionsCompiled;
    /// <summary>Functions the script holds, skipped ones counted once parsed.</summary>
    public int FunctionsSeen;
    public int IlBytes;
    /// <summary>The IL of the largest method emitted: the JIT's cost per method grows with the square of its size (YT2).</summary>
    public int LargestMethodIl;
    public double AssemblyMs, CreateTypeMs, FlushMs;
    public int Batches, Promotions;
    /// <summary>Loop entries made for tier-0 frames to leave hot loops by (J23).</summary>
    public int OsrEntries;
    /// <summary>Functions whose nodes were let go once nothing would emit them again (Memory-Plan ME3).</summary>
    public int NodesDropped;

    public double CompilerMs => PreParseMs + ParseMs + AnalyzeMs + EmitMs;
    public double MsPerFunction => FunctionsCompiled == 0 ? 0 : CompilerMs / FunctionsCompiled;

    public void Add(CompilerStatistics other)
    {
        SourceChars += other.SourceChars;
        PreParseMs += other.PreParseMs;
        ParseMs += other.ParseMs;
        AnalyzeMs += other.AnalyzeMs;
        EmitMs += other.EmitMs;
        FunctionsCompiled += other.FunctionsCompiled;
        FunctionsSeen += other.FunctionsSeen;
        IlBytes += other.IlBytes;
        LargestMethodIl = Math.Max(LargestMethodIl, other.LargestMethodIl);
        AssemblyMs += other.AssemblyMs;
        CreateTypeMs += other.CreateTypeMs;
        FlushMs += other.FlushMs;
        Batches += other.Batches;
        Promotions += other.Promotions;
        OsrEntries += other.OsrEntries;
        NodesDropped += other.NodesDropped;
    }
}

/// <summary>A script's source as <see cref="ScriptCompiler.Prepare"/> left it: its stored image, or its unit analysed.</summary>
public sealed class PreparedScript
{
    internal readonly string Source;
    internal readonly CompileOptions Options;
    internal readonly string Key;
    internal readonly byte[] Image;
    internal readonly CompilationUnit Unit;
    internal readonly FunctionInfo Script;

    internal PreparedScript(string source, CompileOptions options, string key, byte[] image, CompilationUnit unit, FunctionInfo script)
    {
        Source = source;
        Options = options;
        Key = key;
        Image = image;
        Unit = unit;
        Script = script;
    }
}

/// <summary>A compiled script, ready to run in its realm.</summary>
public sealed class CompiledScript
{
    readonly Realm realm;
    readonly FunctionCode code;

    /// <summary>Loaded from the code cache rather than compiled.</summary>
    public bool FromCache { get; init; }

    internal CompiledScript(Realm realm, FunctionCode code, CompilerStatistics statistics)
    {
        this.realm = realm;
        this.code = code;
        Statistics = statistics;
    }

    /// <summary>Grows as the script's functions compile at their first calls.</summary>
    public CompilerStatistics Statistics { get; }

    /// <summary>Runs the top level with the realm current on this thread; returns the last top-level expression statement's value.</summary>
    public JsValue Run()
    {
        var previous = Realm.CurrentOrNull;
        Realm.Current = realm;
        try
        {
            var f = new ScriptFunction(Shape.Root(realm.FunctionPrototype, 0), realm, code, null);
            return f.Call0(new JsValue(realm.GlobalObject));
        }
        finally
        {
            Realm.Current = previous;
        }
    }
}

/// <summary>JavaScript source to IL (Browser-Plan §3.1, §4.1): one <see cref="System.Reflection.Emit.DynamicMethod"/>
/// per function, emitted at the function's first call.</summary>
public static class ScriptCompiler
{
    /// <summary>With <see cref="CompileOptions.InterruptChecks"/>: compiled code on this thread throws once
    /// <see cref="Environment.TickCount64"/> passes this.</summary>
    [ThreadStatic] public static long Deadline;

    public static void ThrowInterrupted()
    {
        if (Deadline != 0 && Environment.TickCount64 > Deadline)
            throw new TimeoutException("script interrupted: deadline passed");
    }

    /// <summary>Parses and compiles <paramref name="source"/>'s top level; a syntax error is thrown as a JavaScript SyntaxError.</summary>
    public static CompiledScript Compile(Realm realm, string source, CompileOptions options = null)
    {
        options ??= new CompileOptions();
        if (CodeCaching.TryLoad(realm, source, options, module: false, out string key) is { } cached)
            return new CompiledScript(realm, (FunctionCode)cached.Root, cached.Statistics) { FromCache = true };
        var unit = new CompilationUnit(realm, source, options);
        CodeCaching.Record(unit, key);
        var code = unit.CompileScript();
        if (unit.Recorder is { } recorder)
            recorder.Root = code;
        return new CompiledScript(realm, code, unit.Statistics);
    }

    /// <summary>
    /// Does what <see cref="Compile(Realm, string, CompileOptions)"/> can do off the realm's thread, on the calling
    /// thread: the code cache's look-up, or the pre-parse, the parse and the analysis. A host calls it once a script's
    /// source has arrived and before its turn to run, as browsers parse scripts while they download (Youtube-Plan YT18:
    /// YouTube's 9.6 MB app script took 0.4–0.5 s of this on the page's thread, while the script before it ran).
    /// </summary>
    /// <returns>What <see cref="Compile(Realm, string, CompileOptions, PreparedScript)"/> continues from; null when
    /// anything failed (a syntax error included), which the realm's thread then meets and reports itself.</returns>
    public static PreparedScript Prepare(Realm realm, string source, CompileOptions options)
    {
        try
        {
            if (CodeCaching.Lookup(source, options, module: false, out string key) is { } data)
                return new PreparedScript(source, options, key, data, null, null);
            var unit = new CompilationUnit(realm, source, options, onRealmThread: false);
            CodeCaching.StartRecorder(unit, key);
            return new PreparedScript(source, options, key, null, unit, unit.AnalyzeScript());
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary><see cref="Compile(Realm, string, CompileOptions)"/> continued from <paramref name="prepared"/> (made by
    /// <see cref="Prepare"/> for the same source and options), or from the start when it is null.</summary>
    public static CompiledScript Compile(Realm realm, string source, CompileOptions options, PreparedScript prepared)
    {
        if (prepared is null || !ReferenceEquals(prepared.Source, source) || prepared.Options != options || prepared.Unit?.Realm is { } r && r != realm)
            return Compile(realm, source, options);
        if (prepared.Image is { } image)
        {
            if (CodeCaching.Load(realm, source, options, image) is { } cached)
                return new CompiledScript(realm, (FunctionCode)cached.Root, cached.Statistics) { FromCache = true };
            var again = new CompilationUnit(realm, source, options);
            CodeCaching.Record(again, prepared.Key);
            return Finish(realm, again, again.CompileScript());
        }
        var unit = prepared.Unit;
        CodeCaching.Track(unit);
        return Finish(realm, unit, unit.CompileAnalyzedScript(prepared.Script));
    }

    static CompiledScript Finish(Realm realm, CompilationUnit unit, FunctionCode code)
    {
        if (unit.Recorder is { } recorder)
            recorder.Root = code;
        return new CompiledScript(realm, code, unit.Statistics);
    }

    /// <summary>The cache <see cref="CompileOptions.CodeCache"/> starts with: from the environment variable
    /// <c>BNB_JS_CODE_CACHE</c>, <c>memory</c> or a directory for files; none when unset.</summary>
    public static ICodeCache DefaultCodeCache { get; set; } = Environment.GetEnvironmentVariable("BNB_JS_CODE_CACHE") switch
    {
        null or "" => null,
        "memory" => new MemoryCodeCache(),
        string directory => new DiskCodeCache(directory),
    };

    /// <summary>How long a script compiles nothing before its code cache image is saved: its page's load and first calls
    /// over, so the image holds the functions they ran.</summary>
    public static TimeSpan CodeCacheDelay { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Sources shorter than this are compiled every time: their image's load would cost about what their
    /// compilation does.</summary>
    public static int CodeCacheMinChars { get; set; } = 4096;

    public static readonly CodeCacheStatistics CodeCacheStatistics = new();

    /// <summary>Saves the code cache images of <paramref name="realm"/>'s scripts now, without waiting for
    /// <see cref="CodeCacheDelay"/> (every realm's when null): for a page being left, or a test.</summary>
    public static void PersistCodeCache(Realm realm = null) => CodeCaching.PersistAll(realm);

    /// <summary>Whether a script's code cache image is still to be saved (<see cref="CodeCacheDelay"/>): what it is made
    /// from is let go only then.</summary>
    public static bool CodeCachePending => CodeCaching.Pending;

    /// <summary>Lets go of the code cache images kept loaded for a later load that no living realm has used for
    /// <paramref name="quiet"/>, and returns how many: their compiled code and types are freed by the full collections that
    /// follow, which are the caller's to start.</summary>
    public static int ReleaseUnusedCodeImages(TimeSpan quiet) => CodeImage.ReleaseUnused(quiet);

    /// <summary>Ends the compiler's threads and the code cache's timer for good, at the end of the app whose scripts they
    /// compiled: scripts still run, with nothing promoted or compiled ahead any more. Waits a few seconds at most for
    /// the compilations in progress.</summary>
    public static void StopBackgroundWork()
    {
        CodeCaching.Stop();
        ChunkPrefetch.Stop(StopWait);
        BackgroundPromotions.Stop(StopWait);
    }

    static readonly TimeSpan StopWait = TimeSpan.FromSeconds(1);

    public static JsValue Evaluate(Realm realm, string source, CompileOptions options = null) => Compile(realm, source, options).Run();

    /// <summary>ParseModule: compiles a module's source into its record, at <paramref name="url"/> in the realm's module
    /// map's terms; a syntax error is thrown as a JavaScript SyntaxError.</summary>
    public static ModuleRecord CompileModule(Realm realm, string url, string source, CompileOptions options = null)
    {
        options ??= new CompileOptions { SourceName = url };
        if (CodeCaching.TryLoad(realm, source, options, module: true, out string key) is { } cached)
            return ModuleRecord.FromSource(realm, url, (ModuleCode)cached.Root);
        var unit = new CompilationUnit(realm, source, options);
        CodeCaching.Record(unit, key);
        var code = unit.CompileModule();
        if (unit.Recorder is { } recorder)
            recorder.Root = code;
        return ModuleRecord.FromSource(realm, url, code);
    }

    /// <summary>Loads, links and evaluates the module graph at <paramref name="specifier"/> through the realm's module
    /// loader, as a top-level <c>import()</c>: a promise of the module's namespace.</summary>
    public static JsValue ImportModule(Realm realm, string specifier, string referrerUrl = null)
    {
        var previous = Realm.CurrentOrNull;
        Realm.Current = realm;
        try
        {
            return ModuleRecord.DynamicImport(realm, referrerUrl, specifier, JsValue.Undefined);
        }
        finally
        {
            Realm.Current = previous;
        }
    }

    /// <summary>The lazy pre-parse alone (Browser-Plan §4.1, step 1): the tokenizer pass finding skippable functions, then
    /// Acornima's parse of the script's skeleton; no analysis. Times in ms; the top-level functions skipped.</summary>
    public static (double ScanMs, double SkeletonParseMs, int Skipped) PreParse(string source)
    {
        long t0 = Stopwatch.GetTimestamp();
        var lazy = PreParser.Scan(source);
        double scan = Elapsed(t0);
        long t1 = Stopwatch.GetTimestamp();
        var skeleton = PreParser.Build(source, 0, lazy);
        new Acornima.Parser(new Acornima.ParserOptions { EcmaVersion = Acornima.EcmaVersion.Latest }).ParseScript(skeleton.Text);
        return (scan, Elapsed(t1), lazy.Count);
    }

    /// <summary>Compiles every function of <paramref name="source"/> without running it (no JIT): what the compiler's own
    /// work costs per function (Browser-Plan §5's budget). Functions using features of later stages are counted in
    /// <paramref name="unsupported"/> and left out.</summary>
    public static CompilerStatistics CompileEverything(Realm realm, string source, CompileOptions options, out int unsupported)
    {
        var unit = new CompilationUnit(realm, source, options ?? new CompileOptions());
        unit.CompileScript();
        unsupported = unit.EmitAll(unit.Script);
        return unit.Statistics;
    }

    /// <summary>Gives a realm the compiler's services: <c>new Function</c> and script evaluation for hosts.</summary>
    public static void Install(Realm realm, CompileOptions options = null)
    {
        realm.ModuleCompiler = (r, url, text) => CompileModule(r, url, text, new CompileOptions
        {
            SourceName = url,
            CodeCache = options is null ? DefaultCodeCache : options.CodeCache,
            Lazy = options?.Lazy ?? true,
            InterruptChecks = options?.InterruptChecks ?? false,
        });
        realm.ScriptEvaluator = (r, text) => Evaluate(r, text, options);
        realm.EvalEvaluator = (r, text, strict, baseUrl, scope) =>
        {
            var evalOptions = new CompileOptions
            {
                IsEval = true,
                SourceName = "<anonymous>",
                BaseUrl = baseUrl,
                CodeCache = null,
                Lazy = false,
                InterruptChecks = options?.InterruptChecks ?? false,
                StrictEval = strict || HasUseStrict(text),
            };
            if (scope?.Site is not EvalSite site)
                return Evaluate(r, text, evalOptions);
            var code = new CompilationUnit(r, text, evalOptions).CompileEval(site);
            var f = (ScriptFunction)Op.MakeArrow(code, scope.Env, scope.Function, "").O;
            return f.Call0(JsValue.Undefined);
        };
        realm.EvalFunction = realm.Method(realm.GlobalObject, "eval", 1, (_, a) =>
        {
            if (a.Length == 0)
                return JsValue.Undefined;
            return a[0].O is string code ? realm.EvalEvaluator(realm, code, false, options?.BaseUrl, null) : a[0];
        });
        realm.DynamicFunction = (r, kind, parameters, body) =>
        {
            string text = "(" + kind + " anonymous(" + string.Join(",", parameters) + "\n) {\n" + body + "\n})";
            var result = Compile(r, text, new CompileOptions { Lazy = false, InterruptChecks = options?.InterruptChecks ?? false, CodeCache = null, SourceName = "<anonymous>" }).Run();
            return (JsFunction)result.O;
        };
    }

    static bool HasUseStrict(string text)
    {
        string t = text.TrimStart();
        return t.StartsWith("\"use strict\"", StringComparison.Ordinal) || t.StartsWith("'use strict'", StringComparison.Ordinal);
    }

    internal static double Elapsed(long start) => Stopwatch.GetElapsedTime(start).TotalMilliseconds;
}
