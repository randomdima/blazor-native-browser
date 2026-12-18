using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using Acornima;
using Acornima.Ast;
using BlazorNative.Browser.JavaScript.RegularExpressions;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>The names a script declares at its top level (for GlobalDeclarationInstantiation), in source order.</summary>
sealed class GlobalDeclarations
{
    public readonly List<string> Vars = [];
    public readonly List<string> Functions = [];
    public readonly List<string> Lets = [];
    public readonly List<string> Consts = [];
}

/// <summary>
/// One script's compilation: its source, its parse (a skeleton when lazy), and the functions found so far. A function is
/// emitted at its first call (<see cref="FunctionCode.Compiler"/>), after being parsed and analysed if the pre-parse
/// skipped it; known callees it calls directly are emitted with it, since a direct <c>call</c> needs the callee's method.
/// </summary>
sealed class CompilationUnit
{
    public readonly Realm Realm;
    public readonly string Source;
    public readonly CompileOptions Options;
    public readonly CompilerStatistics Statistics;
    GlobalDeclarations globals;
    readonly Parser parser;
    readonly List<FunctionInfo> unfinished = [];
    readonly Lock gate = new();
    int depth;

    /// <summary>What every parse, analysis and emission of the unit holds: a background promotion emits from its analysis
    /// while the page's thread may prepare more of it (a cached script's fallback).</summary>
    internal Lock Gate => gate;

    /// <summary>A literal's pattern is checked by the engine's own parser (Browser-Plan §3.6), its early errors reported as
    /// the script's: the hook replaces Acornima's validation.</summary>
    static readonly ParserOptions ParserOptions = new() { EcmaVersion = EcmaVersion.Latest, OnRegExp = ValidateRegExp };

    /// <summary>A skipped function's own parse: its enclosing classes' private names are not in its text, so the
    /// analysis checks them (as for eval code).</summary>
    static readonly ParserOptions LazyParserOptions = new() { EcmaVersion = EcmaVersion.Latest, OnRegExp = ValidateRegExp, CheckPrivateFields = false };
    Parser lazyParser;
    Parser LazyParser => lazyParser ??= new Parser(LazyParserOptions);

    FunctionDeclaration ParseDeclaration(string text, bool strict)
    {
        try
        {
            return LazyParser.ParseScript(text, Options.SourceName, strict).Body is [FunctionDeclaration d] ? d : null;
        }
        catch (ParseErrorException)
        {
            return null;
        }
    }

    static RegExpParseResult ValidateRegExp(in RegExpParsingContext context)
    {
        try
        {
            RegExpProgram.For(context.Pattern, context.Flags);
        }
        catch (RegExpSyntaxException e)
        {
            // Acornima formats the message: a pattern's braces are escaped.
            context.ReportSyntaxError(0, e.Message.Replace("{", "{{").Replace("}", "}}"));
        }
        return default;
    }

    public CompilationUnit(Realm realm, string source, CompileOptions options, CompilerStatistics statistics = null)
    {
        Statistics = statistics ?? new();
        Realm = realm;
        // Every root shape an object literal's allocation site may take, made here on the realm's thread: an emission
        // off it (a background promotion) only reads them (Shape.Root writes the prototype's table at first).
        foreach (int capacity in PresetObjects.Capacities)
            Shape.Root(realm.ObjectPrototype, capacity);
        Source = source;
        Options = options;
        parser = new Parser(ParserOptions);
        Statistics.SourceChars = source.Length;
        Referrer = new ModuleCode { BaseUrl = options.BaseUrl };
    }

    public GlobalDeclarations Globals(FunctionInfo script) =>
        script.Kind == FunctionKind.Script ? globals ??= new GlobalDeclarations() : throw new InvalidOperationException("not a script");

    public GlobalDeclarations ScriptGlobals => globals ?? new GlobalDeclarations();

    /// <summary>What <c>import()</c> and <c>import.meta</c> in this unit refer to: a module's code, or for a script a
    /// holder of its base URL.</summary>
    public ModuleCode Referrer;

    /// <summary>The script's top-level function declarations: a call by that global name is direct while the global
    /// still holds a closure of the same code (a guard at the call).</summary>
    public readonly Dictionary<string, FunctionInfo> TopLevelFunctions = new(StringComparer.Ordinal);

    /// <summary>How many more not-yet-emitted callees a compilation may emit for direct calls: past it, calls go
    /// through the function object, so one first call does not compile a whole call graph.</summary>
    public int DirectCallBudget;

    public FunctionCode NewCode(FunctionInfo info)
    {
        Statistics.FunctionsSeen++;
        var range = info.Class?.Node is Node classNode ? classNode : info.Node;
        int start = 0, end = 0;
        if (info.Lazy is not null)
            (start, end) = (info.Lazy.Start, info.Lazy.End);
        else if (range is not null && info.Skeleton is { } sk)
            (start, end) = (sk.ToOriginal(range.Start), sk.ToOriginal(range.End));
        int duplicate = 0;
        if (Recorder is not null || CachedCodes is not null)
        {
            var shared = (start, end, info.Kind, info.Name);
            keyCounts ??= [];
            duplicate = keyCounts.GetValueOrDefault(shared);
            keyCounts[shared] = duplicate + 1;
            // The cached script's code of this function: the one its cached methods' constants already refer to.
            if (CachedCodes is not null && CachedCodes.TryGetValue(new FunctionKey(start, end, info.Kind, info.Name, duplicate), out var cached))
            {
                cached.Pending = info;
                return cached;
            }
        }
        var code = new FunctionCode
        {
            Name = info.Name,
            Kind = info.Kind,
            Strict = info.Strict,
            IsGenerator = info.IsGenerator,
            IsAsync = info.IsAsync,
            Compiler = Compile,
            Pending = info,
            Source = Source,
            SourceStart = start,
            SourceEnd = end,
            SourceName = Options.SourceName,
        };
        if (duplicate > 0)
            (duplicates ??= new(ReferenceEqualityComparer.Instance))[code] = duplicate;
        return code;
    }

    // ---- JS9: the code cache

    /// <summary>The image this unit's emission is also recorded into, until saved; null when not caching.</summary>
    internal CodeRecorder Recorder;
    /// <summary>For the unit compiling what a cached script's image lacks: the cached codes its analysis takes over.</summary>
    internal Dictionary<FunctionKey, FunctionCode> CachedCodes;
    Dictionary<(int, int, FunctionKind, string), int> keyCounts;
    Dictionary<FunctionCode, int> duplicates;

    /// <summary>A code's rank among the unit's codes of the same range, kind and name (<see cref="FunctionKey"/>).</summary>
    public int DuplicateOf(FunctionCode code) => duplicates?.GetValueOrDefault(code) ?? 0;

    /// <summary>Whether a call can reach <paramref name="target"/>'s cached method through its delegate: it is the
    /// image's, not this unit's to emit.</summary>
    public bool HasCachedMethod(FunctionInfo target) => CachedCodes is not null && target.Method is null && target.Code.Delegate is not null;

    /// <summary>Analyses the cached script again, emitting nothing: its import bindings read the cached record's cells.</summary>
    public void AnalyzeForCache(ModuleCode module)
    {
        if (module is null)
        {
            Script = AnalyzeScript();
            return;
        }
        Script = AnalyzeModule(out var analysis);
        for (int i = 0; i < analysis.Imports.Count; i++)
            analysis.Imports[i].Binding.ImportCell = module.Imports[i].Cell;
    }

    public Delegate CompileCode(FunctionCode code) => Compile(code);

    /// <summary>Saves the recorded image to its cache, and stops recording.</summary>
    internal void Persist()
    {
        CodeRecorder recorder;
        lock (gate)
        {
            recorder = Recorder;
            Recorder = null;
        }
        if (recorder?.Root is null)
            return;
        CodeCaching.Store(recorder, () =>
        {
            lock (gate)
                return recorder.Save(this);
        });
    }

    /// <summary>Parses the script (its skeleton when lazy), analyses it and emits its top level.</summary>
    public FunctionCode CompileScript()
    {
        var info = AnalyzeScript();
        lock (gate)
        {
            DirectCallBudget = 32;
            EmitBatch(info);
        }
        Script = info;
        return info.Code;
    }

    FunctionInfo AnalyzeScript()
    {
        long t0 = Stopwatch.GetTimestamp();
        Skeleton skeleton;
        if (Options.Lazy)
        {
            var lazy = PreParser.Scan(Source);
            Statistics.PreParseMs += ScriptCompiler.Elapsed(t0);
            skeleton = PreParser.Build(Source, 0, Source.Length, lazy);
        }
        else
            skeleton = PreParser.Build(Source, 0, Source.Length, []);
        long t1 = Stopwatch.GetTimestamp();
        Script script;
        try
        {
            script = parser.ParseScript(skeleton.Text, Options.SourceName, Options.StrictEval);
        }
        catch (ParseErrorException e)
        {
            throw JsException.SyntaxError(e.Message);
        }
        Statistics.ParseMs += ScriptCompiler.Elapsed(t1);

        long t2 = Stopwatch.GetTimestamp();
        var analyzer = new Analyzer(this, skeleton);
        currentSkeleton = skeleton;
        var info = analyzer.AnalyzeScript(script);
        LayOutTree(info);
        Statistics.AnalyzeMs += ScriptCompiler.Elapsed(t2);
        return info;
    }

    /// <summary>Parses the module (its skeleton when lazy), analyses it, emits its top level and lays out its record's code.</summary>
    public ModuleCode CompileModule()
    {
        var info = AnalyzeModule(out var analysis);
        long t2 = Stopwatch.GetTimestamp();
        var code = ModuleCodeOf(info, analysis);
        Referrer = code;
        Statistics.AnalyzeMs += ScriptCompiler.Elapsed(t2);
        lock (gate)
        {
            DirectCallBudget = 32;
            EmitBatch(info);
        }
        Script = info;
        return code;
    }

    FunctionInfo AnalyzeModule(out ModuleAnalysis analysis)
    {
        long t0 = Stopwatch.GetTimestamp();
        var skeleton = PreParser.Build(Source, 0, Source.Length, Options.Lazy ? PreParser.ForModule(PreParser.Scan(Source)) : []);
        Statistics.PreParseMs += ScriptCompiler.Elapsed(t0);
        long t1 = Stopwatch.GetTimestamp();
        Acornima.Ast.Module module;
        try
        {
            module = parser.ParseModule(skeleton.Text, Options.SourceName);
        }
        catch (ParseErrorException e)
        {
            throw JsException.SyntaxError(e.Message);
        }
        Statistics.ParseMs += ScriptCompiler.Elapsed(t1);
        long t2 = Stopwatch.GetTimestamp();
        analysis = new ModuleAnalysis();
        currentSkeleton = skeleton;
        var info = new Analyzer(this, skeleton).AnalyzeModule(module, analysis);
        info.Module = analysis;
        LayOutTree(info);
        Statistics.AnalyzeMs += ScriptCompiler.Elapsed(t2);
        return info;
    }

    /// <summary>The module's record code from its analysis, the module scope's bindings now in their slots.</summary>
    static ModuleCode ModuleCodeOf(FunctionInfo info, ModuleAnalysis analysis)
    {
        var code = new ModuleCode
        {
            Body = info.Code,
            EnvironmentSize = info.Scope.EnvironmentSize,
            HasTopLevelAwait = analysis.HasTopLevelAwait,
        };
        code.RequestedModules.AddRange(analysis.Requests);
        var namespaces = analysis.NamespaceImports.Select(n => n.Binding).ToHashSet();
        foreach (var b in info.Scope.Bindings)
        {
            if (b.Kind is BindingKind.Import or BindingKind.This || b.Slot < 0 || namespaces.Contains(b))
                continue;
            var kind = b.Kind switch
            {
                BindingKind.Var => ModuleSlotKind.Var,
                BindingKind.Function => ModuleSlotKind.Function,
                _ => ModuleSlotKind.Lexical,
            };
            string name = b == analysis.Default ? "default" : b.Name;
            code.Slots.Add((b.Slot, kind, kind == ModuleSlotKind.Function ? b.Function.Code : null, name));
        }
        foreach (var (request, importName, binding) in analysis.Imports)
            code.Imports.Add(new ImportEntry(request, importName, binding.ImportCell));
        foreach (var (request, binding) in analysis.NamespaceImports)
            code.NamespaceImports.Add((request, binding.Slot));
        foreach (var (exportName, binding) in analysis.LocalExports)
        {
            // Re-exporting an import is an indirect export of the imported module's binding, or of its namespace, so two
            // modules re-exporting the same one do not make a star export ambiguous.
            if (binding.Kind == BindingKind.Import)
            {
                var (request, importName, _) = analysis.Imports.First(i => i.Binding == binding);
                code.IndirectExports.Add(new ExportEntry(exportName, request, importName, -1));
            }
            else if (namespaces.Contains(binding))
                code.IndirectExports.Add(new ExportEntry(exportName, analysis.NamespaceImports.First(n => n.Binding == binding).Request, null, -1));
            else
                code.LocalExports.Add(new ExportEntry(exportName, null, null, binding.Slot));
        }
        code.IndirectExports.AddRange(analysis.IndirectExports);
        code.StarExports.AddRange(analysis.StarExports);
        return code;
    }

    /// <summary>Some function of this unit has a direct eval or a <c>with</c>: identifiers may be resolved at run time.</summary>
    public bool HasDynamicScopes;

    /// <summary>Direct eval code: parsed (strict as its caller or its directive makes it), analysed against the caller's
    /// scopes at <paramref name="site"/>, and emitted as an arrow-like function over the caller's environment.</summary>
    public FunctionCode CompileEval(EvalSite site)
    {
        // The caller's context decides what eval code may name (§19.2.1.1 PerformEval): new.target in a function,
        // super in a method, private names the enclosing classes declare (checked by the analysis).
        var owner = site.Function.ThisOwner;
        bool inFunction = owner.Kind is not (FunctionKind.Script or FunctionKind.Module);
        bool inMethod = owner.Kind is FunctionKind.Method or FunctionKind.Getter or FunctionKind.Setter or FunctionKind.BaseConstructor
            or FunctionKind.DerivedConstructor or FunctionKind.Initializer;
        var evalParser = new Parser(new ParserOptions
        {
            EcmaVersion = EcmaVersion.Latest,
            OnRegExp = ValidateRegExp,
            CheckPrivateFields = false,
            AllowNewTargetOutsideFunction = inFunction,
            AllowSuperOutsideMethod = inMethod,
        });
        Script script;
        try
        {
            script = evalParser.ParseScript(Source, Options.SourceName, site.Strict);
        }
        catch (ParseErrorException e)
        {
            throw JsException.SyntaxError(e.Message);
        }
        var declarations = new EvalDeclarations();
        var skeleton = PreParser.Build(Source, 0, Source.Length, []);
        currentSkeleton = skeleton;
        var info = new Analyzer(this, skeleton).AnalyzeEval(script, site, declarations);
        info.EvalDeclarations = declarations;
        LayOutTree(info);
        lock (gate)
        {
            DirectCallBudget = 32;
            Emit(info);
            Flush();
        }
        Script = info;
        return info.Code;
    }

    /// <summary>The skeleton the analysis in progress reads (for source positions of the functions it finds).</summary>
    internal Skeleton currentSkeleton;

    /// <summary>The first call of a function: emits it (and its direct callees) and makes the delegates.</summary>
    Delegate Compile(FunctionCode code)
    {
        lock (gate)
        {
            if (code.Delegate is null)
            {
                DirectCallBudget = 32;
                EmitBatch((FunctionInfo)code.Pending);
            }
            return code.Delegate;
        }
    }

    /// <summary>Emits <paramref name="info"/> unless it already is; its method exists from the start of its emission, so
    /// a direct call to a function being emitted (recursion) is fine.</summary>
    public void Emit(FunctionInfo info)
    {
        if (info.Method is not null)
            return;
        if (info.Lazy is not null)
            ParseLazy(info);
        long t = Stopwatch.GetTimestamp();
        int signature = info.UsesArgumentArray ? FunctionCode.ArraySignature : info.Parameters.Count;
        info.Code.Signature = signature;
        string name = "js:" + (info.Name.Length == 0 ? "anonymous" : info.Name);
        started.Add(info);
        if (UsesTier0(info))
        {
            var type = BatchType();
            info.Batch = batch;
            info.Tier0 = true;
            var method = type.DefineMethod(name + "#" + batchMethods++, MethodAttributes.Public | MethodAttributes.Static, typeof(JsValue), R.ParameterTypes(signature));
            method.SetImplementationFlags(MethodImplAttributes.NoOptimization);
            info.Method = method;
            info.Code.Promoter = RunsOnce(info) ? null : Options.BackgroundPromotion ? QueuePromotion : Promote;
        }
        else
        {
            info.Method = new DynamicMethod(name, typeof(JsValue), R.ParameterTypes(signature), typeof(CompilationUnit).Module, skipVisibility: true);
            if (info.UsesRuntimeAsync(Options))
                info.BodyMethod = AsyncType().DefineMethod("js:" + info.Name + "*" + asyncMethods++, MethodAttributes.Public | MethodAttributes.Static,
                    typeof(Task<JsValue>), R.AsyncBodyParameterTypes);
            else if (info.IsSuspending)
                info.BodyMethod = new DynamicMethod(info.Method.Name + "*", typeof(JsValue), R.BodyParameterTypes, typeof(CompilationUnit).Module, skipVisibility: true);
        }
        if (info.BodyMethod is MethodBuilder async && info.UsesRuntimeAsync(Options))
            async.SetImplementationFlags(MethodImplAttributes.Async);
        Recorder?.Define(info);
        // A function with loops starts optimised and is treated as hot: the tier-0 functions it calls directly are
        // promoted and the ones it emits optimised, so its calls to them stay direct (air ran 23% slower through cells).
        bool hotRoot = Options.Tier0 && !info.Tier0 && !info.IsSuspending && info.Kind != FunctionKind.Script && HasLoop(info.Node);
        depth++;
        if (hotRoot && promoting++ == 0)
            PromotionBudget = 64;
        try
        {
            // Emitting a function again (a cached one from a fallback's direct call, one whose batch failed): its earlier
            // method may still run, reading the constants it was made with, so the new ones follow them.
            bool again = info.Code.Constants is not null;
            new FunctionEmitter(this, info, constants: again ? [.. info.Code.Constants] : null).Emit();
            int il = MainIl(info).ILOffset;
            Statistics.IlBytes += il;
            if (info.Tier0)
            {
                batchIl += il;
                // The JIT compiles a method this large at minimal optimisation whatever it is asked (its MinOpts limits),
                // so a promotion would compile it again for nothing: air's 100–250 KB payload builders cost 290 ms so.
                if (il > MaxPromotedIl)
                    info.Code.Promoter = null;
            }
            if (info.IsSuspending)
            {
                new FunctionEmitter(this, info, bodyMode: true, constants: again && info.Code.BodyConstants is { } bc ? [.. bc] : null).Emit();
                Statistics.IlBytes += BodyIl(info).ILOffset;
            }
        }
        finally
        {
            depth--;
            if (hotRoot)
                promoting--;
        }
        unfinished.Add(info);
        CodeCaching.LastEmit = Stopwatch.GetTimestamp();
        Statistics.FunctionsCompiled++;
        Statistics.EmitMs += ScriptCompiler.Elapsed(t);
    }

    public static ILGenerator MainIl(FunctionInfo info) => info.Method switch
    {
        DynamicMethod d => d.GetILGenerator(),
        MethodBuilder b => b.GetILGenerator(),
        _ => throw new InvalidOperationException("no method"),
    };

    // ---- SP5: assemblies instead of DynamicMethods

    /// <summary>The batch being emitted (0: none).</summary>
    public int batch;
    static int batches;
    int batchMethods;
    TypeBuilder batchType;
    ModuleBuilder batchModule;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Realm, ModuleBuilder> RealmModules = [];
    /// <summary>The IL bytes of the batch in progress, for its memory pressure.</summary>
    long batchIl;
    readonly List<FunctionInfo> started = [];

    /// <summary>Whether <paramref name="target"/> is a tier-0 method of the batch being emitted (a tier-0 method can call
    /// it directly: neither kind of method can name the other kind's).</summary>
    public bool SameBatch(FunctionInfo target) => target.Tier0 && target.Batch == batch && target.RuntimeMethod is null;

    /// <summary>Whether <paramref name="info"/> starts at tier 0 (J22): not a generator or async function (a suspended
    /// one resumes in its own body method), and, unless <see cref="CompileOptions.Tier0Loops"/>, without loops, as a
    /// loop running long in a tier-0 method is promoted only at the next call.</summary>
    /// <remarks>A script's or module's top level runs once, so it is compiled at tier 0 whatever it holds, never promoted,
    /// and where the engine's tiers are off too (a runtime that tiers dynamic methods may still compile one with loops
    /// fully optimised: jsfiddle's module body, 991 KB of IL, took os.net's JIT 2.3 s and 350 MiB, Jsfiddle-Plan JF6).</remarks>
    bool UsesTier0(FunctionInfo info) => promoting == 0 && !info.IsSuspending && !IsEvalCode(info) && EmittedAssembliesSupportedFor(info)
        && (RunsOnce(info) || Options.Tier0 && (Options.Tier0Loops || !HasLoop(info.Node)));

    /// <summary>A script's or module's top level: called once, so never worth an optimised compile.</summary>
    static bool RunsOnce(FunctionInfo info) => info.Kind is FunctionKind.Script or FunctionKind.Module;

    /// <summary><see cref="EmittedAssembliesSupported"/>, asked only for what may use them, so a runtime with the engine's
    /// tiers off makes no assembly for functions it compiles as <see cref="DynamicMethod"/>s anyway.</summary>
    bool EmittedAssembliesSupportedFor(FunctionInfo info) => (Options.Tier0 || RunsOnce(info)) && EmittedAssembliesSupported;

    /// <summary>Eval code's own top level: run once, often tiny and often many (test262's files eval 65,536 scripts), it
    /// costs less as an optimised method than as a batch of its own.</summary>
    bool IsEvalCode(FunctionInfo info) => info.IsEval || Options.IsEval && info.Kind == FunctionKind.Script;

    /// <summary>A promotion is being emitted: functions it emits are optimised, and the tier-0 functions it calls
    /// directly are promoted with it, so its calls to them are direct calls of optimised code.</summary>
    public bool Promoting => promoting > 0;

    /// <summary>CoreCLR's IL size past which the JIT compiles at minimal optimisation regardless (DEFAULT_MIN_OPTS_CODE_SIZE).</summary>
    const int MaxPromotedIl = 60000;
    /// <summary>How many more tier-0 callees the promotion in progress may promote with it: apart from
    /// <see cref="DirectCallBudget"/>, which counts first compiles, so promoting compiled callees leaves the direct calls
    /// a first compile would make.</summary>
    public int PromotionBudget;
    int promoting;
    readonly List<FunctionInfo> promoted = [];

    static bool HasLoop(Node node)
    {
        foreach (var c in node.ChildNodes)
        {
            if (c is IFunction or ClassDeclaration or ClassExpression)
                continue;
            if (c is ForStatement or ForInStatement or ForOfStatement or WhileStatement or DoWhileStatement || HasLoop(c))
                return true;
        }
        return false;
    }

    /// <summary>Compiles a hot tier-0 function again as an optimised <see cref="DynamicMethod"/> and makes it the
    /// function's entry (J22). Its constants start with the tier-0 method's, which a call still running there keeps
    /// reading.</summary>
    public void Promote(FunctionCode code)
    {
        lock (gate)
        {
            if (code.Promoter is null || code.Pending is not FunctionInfo info || code.Constants is null)
                return;
            code.Promoter = null;
            // A cached function promoted by the fallback may not be parsed there yet (J27).
            if (info.Lazy is not null && !TryPrepare(info))
                return;
            try
            {
                PromoteNow(code, info);
            }
            catch
            {
                if (depth == 0)
                    Abandon();
                throw;
            }
        }
    }

    /// <summary>Promotions emitted off the page's thread, waiting to be compiled and installed; null when promoting on it.</summary>
    List<(FunctionCode Code, DynamicMethod Method, Delegate Delegate)> deferredInstalls;

    /// <summary>A hot tier-0 function's promoter with <see cref="CompileOptions.BackgroundPromotion"/>: the promotion is
    /// queued for <see cref="BackgroundPromotions"/>' thread, and the function runs its tier-0 method meanwhile.</summary>
    internal void QueuePromotion(FunctionCode code)
    {
        if (code.Promoter is null)
            return;
        if (HasDynamicScopes)
        {
            // Direct eval code is analysed against this unit's scopes on the page's thread, outside its lock.
            Promote(code);
            return;
        }
        code.Promoter = null;
        BackgroundPromotions.Enqueue(() => PromoteQueued(code));
    }

    /// <summary>
    /// A queued promotion, on <see cref="BackgroundPromotions"/>' thread: emitted under the unit's lock as on the page's
    /// thread, then its optimised methods (the function's and those of the tier-0 callees promoted with it) compiled by
    /// the JIT there, and only then made the functions' entries, so the page's thread never waits for a full-optimisation
    /// compile (GitHub's load spent 4.5 s in them, jsfiddle's first keys up to 2.6 s: J22, Jsfiddle-Plan JF6).
    /// </summary>
    void PromoteQueued(FunctionCode code)
    {
        List<(FunctionCode Code, DynamicMethod Method, Delegate Delegate)> installs = [];
        lock (gate)
        {
            if (code.Pending is not FunctionInfo info || code.Constants is null || info.Lazy is not null && !TryPrepare(info))
                return;
            deferredInstalls = installs;
            try
            {
                PromoteNow(code, info);
            }
            catch
            {
                if (depth == 0)
                    Abandon();
                return;
            }
            finally
            {
                deferredInstalls = null;
            }
        }
        foreach (var (_, method, _) in installs)
            BackgroundPromotions.Compile(method);
        lock (gate)
        {
            foreach (var (promotedCode, _, promotedDelegate) in installs)
            {
                promotedCode.Delegate = promotedDelegate;
                promotedCode.Pending = null;
            }
        }
    }

    /// <summary>Drops the IL locals an emission gave the function's bindings, before another emission of it.</summary>
    static void ForgetLocals(FunctionInfo info)
    {
        foreach (var s in info.AllScopes)
        {
            s.EnvironmentLocal = null;
            foreach (var b in s.Bindings)
            {
                b.Local = null;
                b.Argument = -1;
            }
        }
    }

    void PromoteNow(FunctionCode code, FunctionInfo info)
    {
        started.Add(info);
        long t = Stopwatch.GetTimestamp();
        ForgetLocals(info);
        info.Tier0 = false;
        info.Batch = 0;
        info.RuntimeMethod = null;
        var method = new DynamicMethod("js:" + (info.Name.Length == 0 ? "anonymous" : info.Name), typeof(JsValue), R.ParameterTypes(code.Signature), typeof(CompilationUnit).Module, skipVisibility: true);
        info.Method = method;
        Recorder?.DefinePromoted(info, method);
        depth++;
        promoting++;
        try
        {
            if (promoting == 1)
            {
                DirectCallBudget = 32;
                PromotionBudget = 64;
            }
            new FunctionEmitter(this, info, constants: [.. code.Constants]).Emit();
        }
        catch
        {
            // Its image method is half emitted.
            Recorder = null;
            throw;
        }
        finally
        {
            depth--;
            promoting--;
        }
        promoted.Add(info);
        Flush();
        CodeCaching.LastEmit = Stopwatch.GetTimestamp();
        Statistics.Promotions++;
        Statistics.EmitMs += ScriptCompiler.Elapsed(t);
    }

    static CustomAttributeBuilder[] ignoredAccess;
    static bool emittedAssembliesUnsupported;

    /// <summary>The <c>IgnoresAccessChecksTo</c> attributes an emitted assembly carries, built at the first one: never in
    /// the type's initializer, as a runtime without <see cref="CustomAttributeBuilder"/> (os.net, its E58) would then fail
    /// every compile, plain scripts' included.</summary>
    /// <exception cref="PlatformNotSupportedException">The runtime cannot build them; <see cref="EmittedAssembliesSupported"/>
    /// is false from then on.</exception>
    internal static CustomAttributeBuilder[] IgnoredAccess
    {
        get
        {
            if (ignoredAccess is { } built)
                return built;
            try
            {
                return ignoredAccess = [.. new[] { typeof(CompilationUnit).Assembly, typeof(JsValue).Assembly }.Select(a =>
                    new CustomAttributeBuilder(typeof(System.Runtime.CompilerServices.IgnoresAccessChecksToAttribute).GetConstructor([typeof(string)]), [a.GetName().Name]))];
            }
            catch (PlatformNotSupportedException)
            {
                emittedAssembliesUnsupported = true;
                throw;
            }
        }
    }

    /// <summary>Whether this runtime can make the emitted assemblies tier-0 methods live in; without them every function is
    /// a <c>DynamicMethod</c> (chosen by capability, at the first use).</summary>
    static bool EmittedAssembliesSupported
    {
        get
        {
            if (ignoredAccess is null && !emittedAssembliesUnsupported)
            {
                try
                {
                    _ = IgnoredAccess;
                }
                catch (PlatformNotSupportedException)
                {
                }
            }
            return !emittedAssembliesUnsupported;
        }
    }

    TypeBuilder BatchType()
    {
        if (batchType is not null)
            return batchType;
        long t = Stopwatch.GetTimestamp();
        batch = Interlocked.Increment(ref batches);
        batchMethods = 0;
        // One collectible assembly per realm, a type per batch: an assembly per batch exhausted the process's memory
        // mappings (vm.max_map_count) on test262's subsets, and one per script made each eval pay for an assembly (test262's
        // files that eval 65,536 scripts timed out). A realm compiles on its own thread, so its module is not shared.
        batchModule ??= RealmModules.GetValue(Realm, static _ =>
        {
            var name = new AssemblyName("js-" + Interlocked.Increment(ref batches));
            var assembly = AssemblyBuilder.DefineDynamicAssembly(name, AssemblyBuilderAccess.RunAndCollect);
            // A DynamicMethod skips visibility checks; a tier-0 method reaches the compiler's and the runtime's internals so.
            foreach (var friend in IgnoredAccess)
                assembly.SetCustomAttribute(friend);
            return assembly.DefineDynamicModule(name.Name);
        });
        batchType = batchModule.DefineType("Batch" + batch, TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        Statistics.AssemblyMs += ScriptCompiler.Elapsed(t);
        Statistics.Batches++;
        return batchType;
    }

    /// <summary>A batch whose emission failed is dropped whole: its type is never made, and no method emitted in it is
    /// kept, optimised ones included, since a later direct call would name a half-emitted method (GitHub's
    /// InvalidProgramExceptions). Promotions made in it are dropped too, as they may call those methods directly; their
    /// functions keep running their earlier delegates.</summary>
    void Abandon()
    {
        foreach (var f in started)
        {
            ForgetLocals(f);
            f.Method = null;
            f.BodyMethod = null;
            f.Batch = 0;
            f.Tier0 = false;
            if (f.Code.Delegate is null)
                f.Code.Promoter = null;
        }
        foreach (var f in promoted)
        {
            f.Method = null;
            f.Tier0 = false;
        }
        promoted.Clear();
        asyncTypeBuilder = null;
        started.Clear();
        unfinished.Clear();
        // Its image methods are half emitted.
        Recorder = null;
        batchType = null;
        batch = 0;
        depth = 0;
    }

    /// <summary>Emits <paramref name="root"/> (and the direct callees it emits) and makes their delegates; a failed
    /// emission drops the batch whole, as its type is never made.</summary>
    void EmitBatch(FunctionInfo root)
    {
        try
        {
            Emit(root);
            Flush();
        }
        catch (Exception)
        {
            Abandon();
            throw;
        }
    }

    /// <summary>Emits every function of the script, parsing skipped ones, without running anything (so without the JIT):
    /// the compiler's whole cost for a file. A function using what the compiler does not support yet is left out.</summary>
    public int EmitAll(FunctionInfo root)
    {
        int unsupported = 0;
        lock (gate)
        {
            var pending = new Stack<FunctionInfo>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var f = pending.Pop();
                try
                {
                    DirectCallBudget = 32;
                    Emit(f);
                }
                catch (NotSupportedException)
                {
                    unsupported++;
                    continue;
                }
                foreach (var child in f.Children)
                    pending.Push(child);
                if (f.Class is { } c && f.IsClassConstructor)
                {
                    if (c.InstanceInitializer is { } ii)
                        pending.Push(ii);
                    foreach (var s in c.StaticInitializers)
                        pending.Push(s);
                }
            }
            Flush();
        }
        return unsupported;
    }

    /// <summary>The script's top level, once compiled.</summary>
    public FunctionInfo Script;

    /// <summary>Parses and analyses a function the pre-parse skipped, without emitting it (a direct call's target).</summary>
    public bool Prepare(FunctionInfo info)
    {
        if (info.Lazy is not null)
            ParseLazy(info);
        return true;
    }

    /// <summary><see cref="Prepare"/> for a direct call's target: false when its body has an early error, which is
    /// thrown when it is called, not when its caller compiles (and fails the caller's whole batch).</summary>
    public bool TryPrepare(FunctionInfo info)
    {
        try
        {
            return Prepare(info);
        }
        catch (JsException e) when (e.Kind == ErrorKind.SyntaxError)
        {
            return false;
        }
    }

    /// <summary>The ILGenerator of a suspending function's body method.</summary>
    public static ILGenerator BodyIl(FunctionInfo info) => info.BodyMethod switch
    {
        DynamicMethod d => d.GetILGenerator(),
        MethodBuilder b => b.GetILGenerator(),
        _ => throw new InvalidOperationException("no body method"),
    };

    TypeBuilder asyncTypeBuilder;
    static int asyncAssemblies;
    int asyncMethods;

    /// <summary>The type the runtime-async bodies of the emission in progress go in: one collectible assembly per batch
    /// (a <c>DynamicMethod</c> cannot be async in .NET 11, dotnet/runtime#118074). Every method is defined before the
    /// type is made, and no emitted assembly refers to another (os.net loads one whole at <c>CreateType</c>).</summary>
    TypeBuilder AsyncType()
    {
        if (asyncTypeBuilder is not null)
            return asyncTypeBuilder;
        var name = new AssemblyName("js-async-" + Interlocked.Increment(ref asyncAssemblies));
        var assembly = AssemblyBuilder.DefineDynamicAssembly(name, AssemblyBuilderAccess.RunAndCollect);
        return asyncTypeBuilder = assembly.DefineDynamicModule(name.Name).DefineType("Bodies", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
    }

    /// <summary>Makes the delegates of everything emitted, once no emission is in progress (a method's callees must be
    /// complete before it is compiled).</summary>
    void Flush()
    {
        if (depth > 0)
            return;
        long t = Stopwatch.GetTimestamp();
        var asyncType = asyncTypeBuilder?.CreateType();
        asyncTypeBuilder = null;
        Dictionary<string, MethodInfo> made = null;
        if (batchType is not null)
        {
            long tc = Stopwatch.GetTimestamp();
            var type = batchType.CreateType();
            BatchPressure.Track(type, batchIl);
            batchIl = 0;
            Statistics.CreateTypeMs += ScriptCompiler.Elapsed(tc);
            made = type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).ToDictionary(m => m.Name);
            batchType = null;
            batch = 0;
        }
        started.Clear();
        foreach (var f in promoted)
        {
            var promotedDelegate = ((DynamicMethod)f.Method).CreateDelegate(R.DelegateType(f.Code.Signature));
            ErrorStacks.Register(f.Method, f.Code);
            if (deferredInstalls is not null)
            {
                // Installed once compiled, off the page's thread (PromoteQueued).
                deferredInstalls.Add((f.Code, (DynamicMethod)f.Method, promotedDelegate));
                continue;
            }
            f.Code.Delegate = promotedDelegate;
            f.Code.Pending = null;
        }
        promoted.Clear();
        foreach (var f in unfinished)
        {
            if (f.Tier0)
            {
                f.RuntimeMethod = made[f.Method.Name];
                f.Code.Delegate = f.RuntimeMethod.CreateDelegate(R.DelegateType(f.Code.Signature));
                ErrorStacks.Register(f.RuntimeMethod, f.Code);
                // Kept for its promotion: the analysis an optimised compile needs.
                continue;
            }
            if (f.BodyMethod is MethodBuilder builder)
            {
                var body = asyncType.GetMethod(builder.Name);
                f.Code.Body = body.CreateDelegate(typeof(AsyncBody));
                ErrorStacks.Register(body, f.Code, body: true);
            }
            else if (f.BodyMethod is not null)
            {
                f.Code.Body = f.BodyMethod.CreateDelegate(typeof(CodeBody));
                ErrorStacks.Register(f.BodyMethod, f.Code, body: true);
            }
            f.Code.Delegate = ((DynamicMethod)f.Method).CreateDelegate(R.DelegateType(f.Code.Signature));
            ErrorStacks.Register(f.Method, f.Code);
            f.Code.Pending = null;
        }
        unfinished.Clear();
        Statistics.FlushMs += ScriptCompiler.Elapsed(t);
    }

    /// <summary>Parses a function the pre-parse skipped, with its own lazy children skipped, and analyses it.</summary>
    void ParseLazy(FunctionInfo info)
    {
        var lazy = info.Lazy;
        long t0 = Stopwatch.GetTimestamp();
        var skeleton = PreParser.Build(Source, lazy.Start, lazy.End, lazy.Children);
        IFunction node;
        try
        {
            node = (IFunction)LazyParser.ParseExpression(skeleton.Text, Options.SourceName, info.Strict);
        }
        catch (ParseErrorException) when (info.IsDeclaration && ParseDeclaration(skeleton.Text, info.Strict) is { } declaration)
        {
            // A declaration may be what its expression form may not: a sloppy `function* yield() {}`.
            node = declaration;
        }
        catch (ParseErrorException e)
        {
            throw JsException.SyntaxError(e.Message);
        }
        Statistics.ParseMs += ScriptCompiler.Elapsed(t0);
        long t1 = Stopwatch.GetTimestamp();
        var saved = currentSkeleton;
        currentSkeleton = skeleton;
        info.Skeleton = skeleton;
        new Analyzer(this, skeleton).AnalyzeLazy(info, node);
        LayOutTree(info);
        currentSkeleton = saved;
        Statistics.AnalyzeMs += ScriptCompiler.Elapsed(t1);
    }

    static void LayOutTree(FunctionInfo info)
    {
        Analyzer.LayOut(info);
        foreach (var child in info.Children)
            if (child.Lazy is null && child.Method is null)
                LayOutTree(child);
    }
}

/// <summary>
/// A collectible assembly's memory outside the managed heap, told to the GC: a page or test that makes thousands of
/// batches would otherwise not trigger the collections that free them (test262's subsets ran out of memory). The
/// pressure is removed when the batch's type is collected.
/// </summary>
static class BatchPressure
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, Token> Tokens = [];

    sealed class Token(long bytes)
    {
        ~Token() => GC.RemoveMemoryPressure(bytes);
    }

    public static void Track(Type type, long il)
    {
        // An assembly, its module, type and methods' native structures and their code: a few kilobytes and some of each IL byte.
        long bytes = 16 * 1024 + 8 * il;
        GC.AddMemoryPressure(bytes);
        Tokens.Add(type, new Token(bytes));
    }
}
