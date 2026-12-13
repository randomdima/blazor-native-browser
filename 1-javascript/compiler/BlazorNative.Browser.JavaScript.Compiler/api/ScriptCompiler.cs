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
    /// <remarks>Off by default until its steady-state cost is settled (Tech-Debt J23: air 13% slower); the environment
    /// variable <c>BNB_JS_TIER0=1</c> turns it on.</remarks>
    public bool Tier0 { get; init; } = Environment.GetEnvironmentVariable("BNB_JS_TIER0") == "1";
    /// <summary>With <see cref="Tier0"/>, functions with loops start at tier 0 too; otherwise they are compiled optimised
    /// from the start, as a long loop in tier-0 code is not promoted until the next call.</summary>
    public bool Tier0Loops { get; init; } = Environment.GetEnvironmentVariable("BNB_JS_TIER0_LOOPS") == "1";
    /// <summary>Keep locals that only ever hold numbers as <c>double</c> IL locals.</summary>
    public bool InferNumbers { get; init; } = true;
    /// <summary>Emit async functions' bodies as runtime-async methods instead of state machines. Off: measured slower
    /// to make and to compile at a first call, no faster per <c>await</c> (Browser-Plan JS3's results, "Runtime async").</summary>
    /// <remarks>The environment variable <c>BNB_JS_RUNTIME_ASYNC=1</c> turns it on by default, for measuring the two.</remarks>
    public bool RuntimeAsync { get; init; } = Environment.GetEnvironmentVariable("BNB_JS_RUNTIME_ASYNC") == "1";
    public string SourceName { get; init; } = "script";
    /// <summary>The URL <c>import()</c> in a script resolves against (the host's module loader decides what null means).</summary>
    public string BaseUrl { get; init; }
    /// <summary>Indirect eval code (or a direct one's fallback): its lexical declarations are its own, its vars and
    /// functions deletable globals (EvalDeclarationInstantiation).</summary>
    public bool IsEval { get; init; }
    /// <summary>Strict eval code: parsed as strict code, its top-level declarations its own, not the global object's.</summary>
    public bool StrictEval { get; init; }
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
    public double AssemblyMs, CreateTypeMs, FlushMs;
    public int Batches, Promotions;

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
        AssemblyMs += other.AssemblyMs;
        CreateTypeMs += other.CreateTypeMs;
        FlushMs += other.FlushMs;
        Batches += other.Batches;
        Promotions += other.Promotions;
    }
}

/// <summary>A compiled script, ready to run in its realm.</summary>
public sealed class CompiledScript
{
    readonly Realm realm;
    readonly FunctionCode code;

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
        var unit = new CompilationUnit(realm, source, options);
        var code = unit.CompileScript();
        return new CompiledScript(realm, code, unit.Statistics);
    }

    public static JsValue Evaluate(Realm realm, string source, CompileOptions options = null) => Compile(realm, source, options).Run();

    /// <summary>ParseModule: compiles a module's source into its record, at <paramref name="url"/> in the realm's module
    /// map's terms; a syntax error is thrown as a JavaScript SyntaxError.</summary>
    public static ModuleRecord CompileModule(Realm realm, string url, string source, CompileOptions options = null)
    {
        var unit = new CompilationUnit(realm, source, options ?? new CompileOptions { SourceName = url });
        return ModuleRecord.FromSource(realm, url, unit.CompileModule());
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
        var skeleton = PreParser.Build(source, 0, source.Length, lazy);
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
            Lazy = options?.Lazy ?? true,
            InterruptChecks = options?.InterruptChecks ?? false,
        });
        realm.ScriptEvaluator = (r, text) => Evaluate(r, text, options);
        realm.EvalEvaluator = (r, text, strict, baseUrl, scope) =>
        {
            var evalOptions = new CompileOptions
            {
                IsEval = true,
                BaseUrl = baseUrl,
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
            var result = Compile(r, text, new CompileOptions { Lazy = false, InterruptChecks = options?.InterruptChecks ?? false }).Run();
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
