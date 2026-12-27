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
    public readonly ScriptSource Source;
    /// <summary>The source as it came, which the scan and the parse read; null once the unit is analysed.</summary>
    string text;
    public readonly CompileOptions Options;
    public readonly CompilerStatistics Statistics;
    GlobalDeclarations globals;
    readonly List<FunctionInfo> unfinished = [];
    readonly Lock gate = new();
    int depth;

    /// <summary>What every parse, analysis and emission of the unit holds: a background promotion emits from its analysis
    /// while the page's thread may prepare more of it (a cached script's fallback).</summary>
    internal Lock Gate => gate;

    /// <summary>First calls on the page's thread waiting for <see cref="gate"/>: background work (chunks emitted ahead,
    /// promotions) lets them in first.</summary>
    int pageWaiting;

    /// <summary>Enters <see cref="gate"/> for a first call: the page's thread waits for no more than the background
    /// emission in progress.</summary>
    /// <remarks>The lock is not fair: the thread emitting YouTube's app script's chunks ahead took it again at once after
    /// each chunk, and its page's thread waited 2.5 s in all for it while compiling the functions the chunks called.</remarks>
    Lock.Scope EnterFirst()
    {
        Interlocked.Increment(ref pageWaiting);
        try
        {
            return gate.EnterScope();
        }
        finally
        {
            Interlocked.Decrement(ref pageWaiting);
        }
    }

    /// <summary>Enters <see cref="gate"/> for background work, once no first call waits for it.</summary>
    internal Lock.Scope EnterBackground()
    {
        var spin = new SpinWait();
        while (Volatile.Read(ref pageWaiting) > 0)
            spin.SpinOnce(sleep1Threshold: 20);
        return gate.EnterScope();
    }

    /// <summary>A literal's pattern is checked by the engine's own parser (Browser-Plan §3.6), its early errors reported as
    /// the script's: the hook replaces Acornima's validation.</summary>
    static readonly ParserOptions ParserOptions = new() { EcmaVersion = EcmaVersion.Latest, OnRegExp = ValidateRegExp };

    /// <summary>A skipped function's own parse: its enclosing classes' private names are not in its text, so the
    /// analysis checks them (as for eval code).</summary>
    static readonly ParserOptions LazyParserOptions = new() { EcmaVersion = EcmaVersion.Latest, OnRegExp = ValidateRegExp, CheckPrivateFields = false };
    Parser lazyParser;
    Parser LazyParser => lazyParser ??= new Parser(LazyParserOptions);

    /// <summary>A skipped arrow's own parse: its <c>super</c> and <c>new.target</c> are its enclosing function's, outside
    /// its text (checked there, as for eval code).</summary>
    static readonly ParserOptions LazyArrowParserOptions = new()
    {
        EcmaVersion = EcmaVersion.Latest,
        OnRegExp = ValidateRegExp,
        CheckPrivateFields = false,
        AllowNewTargetOutsideFunction = true,
        AllowSuperOutsideMethod = true,
        AllowSuperCallOutsideConstructor = true,
    };
    Parser lazyArrowParser;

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

    /// <param name="onRealmThread">False for a unit made off the realm's thread (<see cref="ScriptCompiler.Prepare"/>),
    /// which only parses and analyses until <see cref="CompileAnalyzedScript"/> on that thread.</param>
    public CompilationUnit(Realm realm, string source, CompileOptions options, CompilerStatistics statistics = null, bool onRealmThread = true)
        : this(realm, new ScriptSource(source, options.SourceShared), source, options, statistics, onRealmThread)
    {
    }

    /// <summary>A unit over a source already kept: a cached script's fallback.</summary>
    public CompilationUnit(Realm realm, ScriptSource source, CompileOptions options, CompilerStatistics statistics, bool onRealmThread)
        : this(realm, source, source.ToString(), options, statistics, onRealmThread)
    {
    }

    CompilationUnit(Realm realm, ScriptSource source, string text, CompileOptions options, CompilerStatistics statistics, bool onRealmThread)
    {
        Statistics = statistics ?? new();
        Realm = realm;
        if (onRealmThread)
            MakeRootShapes();
        this.text = text;
        Source = source;
        Options = options;
        Statistics.SourceChars = source.Length;
        Referrer = new ModuleCode { BaseUrl = options.BaseUrl };
    }

    /// <summary>Every root shape an object literal's allocation site may take, made on the realm's thread: an emission off
    /// it (a background promotion) only reads them (Shape.Root writes the prototype's table at first).</summary>
    /// <remarks>Called again for a unit made off the realm's thread, before its first emission; finds them made then.</remarks>
    internal void MakeRootShapes()
    {
        foreach (int capacity in PresetObjects.Capacities)
            Shape.Root(Realm.ObjectPrototype, capacity);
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

    /// <summary>Every code's <see cref="FunctionCode.Compiler"/> and <see cref="FunctionCode.Promoter"/>: one delegate each
    /// for the unit, not one per function (Memory-Plan ME8).</summary>
    Func<FunctionCode, Delegate> compiler;
    Action<FunctionCode> promote, queuePromotion;

    public FunctionCode NewCode(FunctionInfo info)
    {
        Statistics.FunctionsSeen++;
        var range = info.Class?.Node is Node classNode ? classNode : info.Node;
        int start = 0, end = 0;
        if (info.Lazy is { Kind: LazyKind.Method } method && info.Node is not null && info.Skeleton is { } methodSkeleton)
            // From its parameters, as a method parsed with its parent gives (Tech-Debt J8), whose key it is.
            (start, end) = (methodSkeleton.ToOriginal(info.Node.Start), method.End);
        else if (info.Lazy is not null)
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
            Compiler = compiler ??= Compile,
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
    /// <summary>Codes made by range, kind and name, for their ranks; null while nothing records or matches them.</summary>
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
            StopRecording();
        }
        if (recorder?.Root is null)
            return;
        CodeCaching.Store(recorder, () =>
        {
            lock (gate)
                return recorder.Save(this);
        });
    }

    /// <summary>Codes made from now on are ranked only for a cached script's fallback (<see cref="CachedCodes"/>).</summary>
    void StopRecording()
    {
        Recorder = null;
        if (CachedCodes is null)
            keyCounts = null;
    }

    /// <summary>Parses the script (its skeleton when lazy), analyses it and emits its top level.</summary>
    public FunctionCode CompileScript() => EmitScript(AnalyzeScript());

    /// <summary>On the realm's thread, emits the top level of a script <see cref="AnalyzeScript"/> analysed off it.</summary>
    public FunctionCode CompileAnalyzedScript(FunctionInfo info)
    {
        MakeRootShapes();
        return EmitScript(info);
    }

    FunctionCode EmitScript(FunctionInfo info)
    {
        using (EnterFirst())
        {
            DirectCallBudget = 32;
            EmitBatch(info);
        }
        Script = info;
        return info.Code;
    }

    /// <summary>Parses the script (its skeleton when lazy) and analyses it; on any thread while nothing else uses the unit.</summary>
    internal FunctionInfo AnalyzeScript()
    {
        long t0 = Stopwatch.GetTimestamp();
        Skeleton skeleton;
        List<LazyFunction> lazy = [];
        if (Options.Lazy)
        {
            lazy = PreParser.Scan(text);
            Statistics.PreParseMs += ScriptCompiler.Elapsed(t0);
            skeleton = PreParser.Build(text, 0, lazy);
        }
        else
            skeleton = PreParser.Build(text, 0, []);
        long t1 = Stopwatch.GetTimestamp();
        var validation = StartValidation(lazy, module: false);
        text = null;
        Script script;
        FunctionInfo info;
        try
        {
            try
            {
                // Not a parser kept with the unit: it would keep the skeleton's text.
                script = new Parser(ParserOptions).ParseScript(skeleton.Text, Options.SourceName, Options.StrictEval);
            }
            catch (ParseErrorException e)
            {
                throw JsException.SyntaxError(e.Message);
            }
            Statistics.ParseMs += ScriptCompiler.Elapsed(t1);

            long t2 = Stopwatch.GetTimestamp();
            var analyzer = new Analyzer(this, skeleton);
            currentSkeleton = skeleton;
            info = analyzer.AnalyzeScript(script);
            LayOutTree(info);
            Statistics.AnalyzeMs += ScriptCompiler.Elapsed(t2);
        }
        catch (JsException)
        {
            ThrowIfInvalid(validation);
            throw;
        }
        ThrowIfInvalid(validation);
        skeleton.Parsed();
        return info;
    }

    /// <summary>
    /// The parse that reports a skipped arrow's or method's early errors at load (<see cref="PreParser.PlainFunctions"/>):
    /// for a large script on a thread of its own beside the skeleton's parse and analysis, else done now; null when the
    /// skeleton hides none.
    /// </summary>
    /// <remarks>Run alone before the skeleton's parse, it cost Monaco's load a third more parse than before arrows and
    /// methods were skipped (Memory-Plan ME7). Not on the thread pool: a script prepared on a pool thread waits for it,
    /// which can starve the pool where every pool thread compiles (test262's runner).</remarks>
    Task<string> StartValidation(List<LazyFunction> lazy, bool module)
    {
        if (!PreParser.HidesEarlyErrors(lazy))
            return null;
        string plain = PreParser.Build(text, 0, PreParser.PlainFunctions(lazy)).Text;
        var (name, strict) = (Options.SourceName, Options.StrictEval);
        string Validate()
        {
            try
            {
                if (module)
                    new Parser(ParserOptions).ParseModule(plain, name);
                else
                    new Parser(ParserOptions).ParseScript(plain, name, strict);
                return null;
            }
            catch (ParseErrorException e)
            {
                return e.Message;
            }
        }
        return plain.Length < ParallelValidationChars ? Task.FromResult(Validate())
            : Task.Factory.StartNew(Validate, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>Below this, a validation parse costs less than the thread it would run on.</summary>
    const int ParallelValidationChars = 64 * 1024;

    /// <summary>The validation's error, which comes before any of the skeleton's: its text is what the load parsed before.</summary>
    static void ThrowIfInvalid(Task<string> validation)
    {
        if (validation?.GetAwaiter().GetResult() is { } error)
            throw JsException.SyntaxError(error);
    }

    /// <summary>Parses the module (its skeleton when lazy), analyses it, emits its top level and lays out its record's code.</summary>
    public ModuleCode CompileModule()
    {
        var info = AnalyzeModule(out var analysis);
        long t2 = Stopwatch.GetTimestamp();
        var code = ModuleCodeOf(info, analysis);
        Referrer = code;
        Statistics.AnalyzeMs += ScriptCompiler.Elapsed(t2);
        using (EnterFirst())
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
        var lazy = Options.Lazy ? PreParser.ForModule(PreParser.Scan(text)) : [];
        var skeleton = PreParser.Build(text, 0, lazy);
        Statistics.PreParseMs += ScriptCompiler.Elapsed(t0);
        long t1 = Stopwatch.GetTimestamp();
        var validation = StartValidation(lazy, module: true);
        text = null;
        FunctionInfo info;
        try
        {
            info = AnalyzeModuleSkeleton(skeleton, t1, out analysis);
        }
        catch (JsException)
        {
            ThrowIfInvalid(validation);
            throw;
        }
        ThrowIfInvalid(validation);
        return info;
    }

    FunctionInfo AnalyzeModuleSkeleton(Skeleton skeleton, long t1, out ModuleAnalysis analysis)
    {
        Acornima.Ast.Module module;
        try
        {
            module = new Parser(ParserOptions).ParseModule(skeleton.Text, Options.SourceName);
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
        skeleton.Parsed();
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
    /// <remarks>Under the caller's unit's lock, as its promotions and chunks are emitted from those scopes on other threads.</remarks>
    public FunctionCode CompileEval(EvalSite site)
    {
        using (site.Unit.EnterFirst())
            return CompileEvalCode(site);
    }

    FunctionCode CompileEvalCode(EvalSite site)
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
            script = evalParser.ParseScript(text, Options.SourceName, site.Strict);
        }
        catch (ParseErrorException e)
        {
            throw JsException.SyntaxError(e.Message);
        }
        var declarations = new EvalDeclarations();
        var skeleton = PreParser.Build(text, 0, []);
        text = null;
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
        using (EnterFirst())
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
            if (info.IsSuspending)
            {
                var body = type.DefineMethod(name + "*#" + batchMethods++, MethodAttributes.Public | MethodAttributes.Static, typeof(JsValue), R.BodyParameterTypes);
                body.SetImplementationFlags(MethodImplAttributes.NoOptimization);
                info.BodyMethod = body;
            }
            info.Code.Promoter = NeverHot(info) ? null : Options.BackgroundPromotion ? queuePromotion ??= QueuePromotion : promote ??= Promote;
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
        // A function with loops compiled optimised (Tier0Loops off, or emitted by a promotion) is treated as hot: the
        // tier-0 functions it calls directly are promoted and the ones it emits optimised, so its calls to them stay
        // direct (air ran 23% slower through cells).
        bool hotRoot = Options.Tier0 && !info.Tier0 && !info.IsSuspending && info.Kind != FunctionKind.Script && HasLoops(info);
        depth++;
        if (hotRoot && promoting++ == 0)
            PromotionBudget = 64;
        try
        {
            // Emitting a function again (a cached one from a fallback's direct call, one whose batch failed): its earlier
            // method may still run, reading the constants it was made with, so the new ones follow them.
            bool again = info.Code.Constants is not null;
            new FunctionEmitter(this, info, constants: again ? [.. info.Code.Constants] : null).Emit();
            int il = MainIl(info).ILOffset, bodyIl = 0;
            if (info.IsSuspending)
            {
                new FunctionEmitter(this, info, bodyMode: true, constants: again && info.Code.BodyConstants is { } bc ? [.. bc] : null).Emit();
                bodyIl = BodyIl(info).ILOffset;
            }
            Statistics.IlBytes += il + bodyIl;
            Statistics.LargestMethodIl = Math.Max(Statistics.LargestMethodIl, Math.Max(il, bodyIl));
            if (info.Tier0)
            {
                batchIl += il + bodyIl;
                // The JIT compiles a method this large at minimal optimisation whatever it is asked (its MinOpts limits),
                // so a promotion would compile it again for nothing: air's 100–250 KB payload builders cost 290 ms so.
                if (Math.Max(il, bodyIl) > MaxPromotedIl)
                    info.Code.Promoter = null;
                AllowOsr(info);
            }
        }
        finally
        {
            depth--;
            if (hotRoot)
                promoting--;
        }
        unfinished.Add(info);
        PrefetchChunks(info);
        CodeCaching.LastEmit = Stopwatch.GetTimestamp();
        Statistics.FunctionsCompiled++;
        Statistics.EmitMs += ScriptCompiler.Elapsed(t);
    }

    /// <summary>Queues the chunks <paramref name="info"/> calls to be emitted ahead (<see cref="ChunkPrefetch"/>).</summary>
    void PrefetchChunks(FunctionInfo info)
    {
        if (!Options.PrefetchChunks || Promoting)
            return;
        foreach (var s in info.AllScopes)
            if (s.Chunks is { } chunks)
                ChunkPrefetch.Enqueue(this, chunks);
    }

    /// <summary>A chunk emitted ahead of its first call, on <see cref="ChunkPrefetch"/>'s thread, as its call would: the
    /// method for the JIT to compile, or null when it was emitted already or its batch failed (its call then compiles it
    /// and reports the error).</summary>
    internal System.Reflection.MethodInfo EmitAhead(FunctionInfo chunk)
    {
        using (EnterBackground())
        {
            if (chunk.Method is not null || chunk.Code.Delegate is not null)
                return null;
            DirectCallBudget = 32;
            try
            {
                EmitBatch(chunk);
            }
            catch (Exception)
            {
                return null;
            }
            return chunk.Tier0 ? chunk.RuntimeMethod : chunk.Method;
        }
    }

    public static ILGenerator MainIl(FunctionInfo info) => info.Method switch
    {
        DynamicMethod d => DynamicTokens.For(d),
        MethodBuilder b => BatchILGenerator.For(b),
        _ => throw new InvalidOperationException("no method"),
    };

    // ---- SP5: assemblies instead of DynamicMethods

    /// <summary>The batch being emitted (0: none).</summary>
    public int batch;
    static int batches;
    int batchMethods;
    TypeBuilder batchType;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Realm, RealmBatches> RealmModules = [];

    /// <summary>The collectible assembly a realm's batches are types of, until it holds <see cref="TypesPerAssembly"/>.</summary>
    sealed class RealmBatches
    {
        public ModuleBuilder Module;
        public int Types;
    }

    /// <summary>Batches per collectible assembly: <c>TypeBuilder.CreateType</c> costs time linear in the types its module
    /// already holds (5 µs a type at 400, 117 µs at 6,000: jsfiddle's realm made 10,000), and an assembly about 120 µs
    /// (Tech-Debt J37).</summary>
    const int TypesPerAssembly = 512;
    /// <summary>The IL bytes of the batch in progress, for its memory pressure.</summary>
    long batchIl;
    readonly List<FunctionInfo> started = [];

    /// <summary>Whether <paramref name="target"/> is a tier-0 method of the batch being emitted (a tier-0 method can call
    /// it directly: neither kind of method can name the other kind's).</summary>
    public bool SameBatch(FunctionInfo target) => target.Tier0 && target.Batch == batch && target.RuntimeMethod is null;

    /// <summary>Whether <paramref name="info"/> starts at tier 0 (J22): with <see cref="CompileOptions.Tier0Loops"/> or
    /// without loops, and with <see cref="CompileOptions.Tier0Suspending"/> or not a generator or async function (a
    /// suspended one resumes in the body method it started in, J35). Never a runtime-async body, which lives in an
    /// assembly of its own.</summary>
    /// <remarks>A script's or module's top level runs once, so it is compiled at tier 0 whatever it holds, never promoted,
    /// and where the engine's tiers are off too (a runtime that tiers dynamic methods may still compile one with loops
    /// fully optimised: jsfiddle's module body, 991 KB of IL, took os.net's JIT 2.3 s and 350 MiB, Jsfiddle-Plan JF6);
    /// but not a module with a top-level <c>await</c>, which suspends.</remarks>
    bool UsesTier0(FunctionInfo info) => promoting == 0 && !IsEvalCode(info) && EmittedAssembliesSupportedFor(info)
        && (!info.IsSuspending || !RunsOnce(info) && Options.Tier0Suspending && !info.UsesRuntimeAsync(Options))
        && (RunsOnce(info) || Options.Tier0 && (Options.Tier0Loops || !HasLoops(info)));

    /// <summary>A script's or module's top level: called once, so never worth an optimised compile.</summary>
    static bool RunsOnce(FunctionInfo info) => info.Kind is FunctionKind.Script or FunctionKind.Module;

    /// <summary>
    /// Whether a tier-0 function will never be promoted: it is called once and its method has no loop, so it needs no
    /// promoter, and its nodes go at once (<see cref="DropNodesIfFinal"/>, Memory-Plan ME14). A script's top level, the
    /// functions called in place there and in each other (a bundle's wrapper), and their chunks.
    /// </summary>
    /// <remarks>One called again after all (through <c>arguments.callee</c>) stays at tier 0, only slower.</remarks>
    static bool NeverHot(FunctionInfo info)
    {
        if (RunsOnce(info))
            return true;
        if (info.IsSuspending)
            return false;
        var root = info.ChunkRoot;
        while (root.CalledInPlace)
            root = root.Parent.ChunkRoot;
        // The statements of a split list run in its chunks' methods, not in this one.
        return RunsOnce(root) && (info.Scope.Chunks is not null || !HasLoop(info.Node, own: true));
    }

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

    /// <summary>Whether <paramref name="info"/>'s own code has a loop (false while it is not parsed).</summary>
    internal static bool HasLoops(FunctionInfo info) => info.HasLoops ?? (info.Node is not null && (info.HasLoops = HasLoop(info.Node)).Value);

    /// <param name="own">Leaves out blocks split into chunks, whose loops are in the chunks' methods.</param>
    static bool HasLoop(Node node, bool own = false)
    {
        foreach (var c in node.ChildNodes)
        {
            if (c is IFunction or ClassDeclaration or ClassExpression)
                continue;
            if (own && c.UserData is Scope { Chunks: not null })
                continue;
            if (c is ForStatement or ForInStatement or ForOfStatement or WhileStatement or DoWhileStatement || HasLoop(c, own))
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
    List<PromotedInstall> deferredInstalls;

    /// <summary>A hot tier-0 function's promoter with <see cref="CompileOptions.BackgroundPromotion"/>: the promotion is
    /// queued for <see cref="BackgroundPromotions"/>' thread, and the function runs its tier-0 method meanwhile.</summary>
    /// <remarks>What is queued holds its unit and function weakly, here and for loop entries: the queue can be thousands of
    /// promotions behind, and each would keep its realm, a frame already left included (Memory-Plan ME11).</remarks>
    internal void QueuePromotion(FunctionCode code)
    {
        if (code.Promoter is null)
            return;
        code.Promoter = null;
        BackgroundPromotions.Enqueue(Weakly(this, code, static (unit, code) => unit.PromoteQueued(code)));
    }

    /// <summary>Work that does nothing once either of what it works on has been collected.</summary>
    static Action Weakly<T>(CompilationUnit unit, T target, Action<CompilationUnit, T> work) where T : class
    {
        var (weakUnit, weakTarget) = (new WeakReference<CompilationUnit>(unit), new WeakReference<T>(target));
        return () =>
        {
            if (weakUnit.TryGetTarget(out var u) && weakTarget.TryGetTarget(out var t))
                work(u, t);
        };
    }

    /// <summary>
    /// A queued promotion, on <see cref="BackgroundPromotions"/>' emitting thread: emitted under the unit's lock as on the
    /// page's thread, then its optimised methods (the function's and those of the tier-0 callees promoted with it)
    /// compiled by the JIT on one of its compiling threads, and only then made the functions' entries, so the page's
    /// thread never waits for a full-optimisation compile (GitHub's load spent 4.5 s in them, jsfiddle's first keys up to
    /// 2.6 s: J22, Jsfiddle-Plan JF6).
    /// </summary>
    void PromoteQueued(FunctionCode code)
    {
        List<PromotedInstall> installs = [];
        using (EnterBackground())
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
        BackgroundPromotions.CompileAndInstall(() =>
        {
            foreach (var install in installs)
                install.Compile();
            using (EnterBackground())
            {
                foreach (var install in installs)
                    install.Install();
            }
        });
    }

    /// <summary>A promotion's methods and their delegates, made by <see cref="Flush"/>; a suspending function's body with
    /// them (J35).</summary>
    readonly record struct PromotedInstall(FunctionCode Code, DynamicMethod Method, Delegate Delegate, DynamicMethod BodyMethod, Delegate Body)
    {
        public void Compile()
        {
            BackgroundPromotions.Compile(Method);
            if (BodyMethod is not null)
                BackgroundPromotions.Compile(BodyMethod);
        }

        /// <summary>The body first: a call of the new method may start a generator at once, and either body runs one
        /// that has not started.</summary>
        public void Install()
        {
            if (Body is not null)
                Code.Body = Body;
            Code.Delegate = Delegate;
            Code.Pending = null;
        }
    }

    // ---- J23: on-stack replacement

    /// <summary>Back edges a loop of a hot tier-0 function runs before its entry is made: loops that stop sooner are left
    /// to the promoted method's next call.</summary>
    static readonly int EntryAfterBackEdges = Math.Max(1, Op.PromoteAt / 16);

    /// <summary>Lets a tier-0 function just emitted leave its loops for entry methods, when it can be promoted.</summary>
    void AllowOsr(FunctionInfo info)
    {
        var code = info.Code;
        if (!Options.Osr || info.OsrLoops is not { Count: > 0 } loops || code.Promoter is null)
        {
            info.OsrLoops = null;
            code.OsrEntries = null;
            code.OnHotLoop = null;
            return;
        }
        code.OsrEntries = new Delegate[loops.Count];
        info.OsrLoopHeat = new int[loops.Count];
        code.OnHotLoop = (_, loop) => OnHotLoop(info, loop);
    }

    /// <summary>A hot function's tier-0 frame at a back edge of a loop with no entry yet: counts the loop's heat, and asks
    /// for its entry once, off the page's thread with background promotions; returns it when made here.</summary>
    /// <remarks>One entry is made at a time for a function: each is a full optimised compile of it, and a function of
    /// many short loops in a row (regexp-octane's blocks, 19 each) asked for one per loop while the first was compiled,
    /// which made the benchmark's next iterations 10% slower (Jsfiddle-Plan JF7).</remarks>
    Delegate OnHotLoop(FunctionInfo info, int loop)
    {
        if (info.OsrPending || ++info.OsrLoopHeat[loop] != EntryAfterBackEdges)
            return null;
        if (!Options.BackgroundPromotion)
            return MakeOsrEntry(info, loop, background: false);
        info.OsrPending = true;
        BackgroundPromotions.Enqueue(Weakly(this, info, (unit, info) =>
        {
            if (unit.MakeOsrEntry(info, loop, background: true) is null)
                info.OsrPending = false;
        }));
        return null;
    }

    /// <summary>
    /// Emits the entry method of <paramref name="info"/>'s loop number <paramref name="loop"/> once the function is
    /// promoted (its promotion is emitted before, so it is), and installs it with whatever it promoted; in the background
    /// that is done by a compiling thread, once the JIT has compiled them, which then clears
    /// <see cref="FunctionInfo.OsrPending"/>. Null when the function has no promoted method to call, or the emission
    /// failed: the tier-0 frame then runs on, only slower.
    /// </summary>
    Delegate MakeOsrEntry(FunctionInfo info, int loop, bool background)
    {
        var code = info.Code;
        List<PromotedInstall> installs = background ? [] : null;
        DynamicMethod entry;
        using (background ? EnterBackground() : gate.EnterScope())
        {
            if (info.Tier0 || info.Method is not DynamicMethod promotedMethod || code.Constants is null || info.OsrLoops is not { } loops)
                return null;
            long t = Stopwatch.GetTimestamp();
            ForgetLocals(info);
            entry = new DynamicMethod(promotedMethod.Name + "@" + loop, typeof(JsValue), R.ParameterTypes(code.Signature), typeof(CompilationUnit).Module, skipVisibility: true);
            deferredInstalls = installs;
            depth++;
            promoting++;
            try
            {
                if (promoting == 1)
                {
                    DirectCallBudget = 32;
                    PromotionBudget = 64;
                }
                info.Method = entry;
                var emitter = new FunctionEmitter(this, info, constants: [.. code.Constants], osrLoop: loops[loop]);
                // Its own calls of the function (a recursion) reach the promoted method.
                info.Method = promotedMethod;
                emitter.Emit();
            }
            catch
            {
                info.Method = promotedMethod;
                depth--;
                promoting--;
                deferredInstalls = null;
                if (depth == 0)
                    Abandon();
                return null;
            }
            depth--;
            promoting--;
            Flush();
            ReleaseBuilders(info);
            deferredInstalls = null;
            Statistics.OsrEntries++;
            Statistics.EmitMs += ScriptCompiler.Elapsed(t);
        }
        // Not registered for error stacks: the tier-0 frame that called it stands for the function.
        var entryDelegate = DynamicTokens.MakeDelegate(entry, R.DelegateType(code.Signature));
        if (!background)
            return code.OsrEntries[loop] = entryDelegate;
        BackgroundPromotions.CompileAndInstall(() =>
        {
            foreach (var install in installs)
                install.Compile();
            BackgroundPromotions.Compile(entry);
            using (EnterBackground())
            {
                foreach (var install in installs)
                    install.Install();
            }
            code.OsrEntries[loop] = entryDelegate;
            info.OsrPending = false;
        });
        return entryDelegate;
    }

    /// <summary>Drops what an emission gave the function's bindings, before another emission of it.</summary>
    static void ForgetLocals(FunctionInfo info)
    {
        ReleaseLocals(info);
        foreach (var s in info.AllScopes)
            foreach (var b in s.Bindings)
                b.Argument = -1;
    }

    static void ReleaseLocals(FunctionInfo info)
    {
        foreach (var s in info.AllScopes)
        {
            s.EnvironmentLocal = null;
            foreach (var b in s.Bindings)
            {
                b.Local = null;
                b.AccumulatorLocal = null;
            }
        }
    }

    /// <summary>Lets go of the Reflection.Emit builders of a function whose delegates are made (Memory-Plan ME10).</summary>
    /// <remarks>One IL local reaches its method's builder, and through it the module's: every method of the batch's
    /// assembly, and of the code cache's recording, saved or not. Both kinds of reference must go, as each alone keeps the
    /// graph.</remarks>
    static void ReleaseBuilders(FunctionInfo f)
    {
        ReleaseLocals(f);
        if (f.Tier0)
            f.Method = f.RuntimeMethod;
        f.BodyMethod = null;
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
        if (info.IsSuspending)
            info.BodyMethod = new DynamicMethod(method.Name + "*", typeof(JsValue), R.BodyParameterTypes, typeof(CompilationUnit).Module, skipVisibility: true);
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
            // A generator suspended in the tier-0 body resumes there, reading the body constants it was made with (J35).
            if (info.IsSuspending)
                new FunctionEmitter(this, info, bodyMode: true, constants: [.. code.BodyConstants]).Emit();
        }
        catch
        {
            // Its image method is half emitted.
            StopRecording();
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
        // A collectible assembly per realm's TypesPerAssembly batches, a type per batch: an assembly per batch exhausted the
        // process's memory mappings (vm.max_map_count) on test262's subsets, and one per script made each eval pay for an
        // assembly (test262's files that eval 65,536 scripts timed out). A realm compiles on its own thread, so its module
        // is not shared.
        var realmBatches = RealmModules.GetValue(Realm, static _ => new RealmBatches());
        if (realmBatches.Module is null || realmBatches.Types == TypesPerAssembly)
        {
            var name = new AssemblyName("js-" + Interlocked.Increment(ref batches));
            var assembly = AssemblyBuilder.DefineDynamicAssembly(name, AssemblyBuilderAccess.RunAndCollect);
            // A DynamicMethod skips visibility checks; a tier-0 method reaches the compiler's and the runtime's internals so.
            foreach (var friend in IgnoredAccess)
                assembly.SetCustomAttribute(friend);
            realmBatches.Module = assembly.DefineDynamicModule(name.Name);
            realmBatches.Types = 0;
        }
        realmBatches.Types++;
        batchType = realmBatches.Module.DefineType("Batch" + batch, TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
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
        StopRecording();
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
        DynamicMethod d => DynamicTokens.For(d),
        MethodBuilder b => BatchILGenerator.For(b),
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
        Func<string, MethodInfo> made = null;
        if (batchType is not null)
        {
            long tc = Stopwatch.GetTimestamp();
            var type = batchType.CreateType();
            BatchPressure.Track(type, batchIl);
            batchIl = 0;
            Statistics.CreateTypeMs += ScriptCompiler.Elapsed(tc);
            made = MethodsOf(type, unfinished.Count);
            batchType = null;
            batch = 0;
        }
        started.Clear();
        foreach (var f in promoted)
        {
            var (method, bodyMethod) = ((DynamicMethod)f.Method, f.BodyMethod as DynamicMethod);
            var install = new PromotedInstall(f.Code, method, DynamicTokens.MakeDelegate(method, R.DelegateType(f.Code.Signature)),
                bodyMethod, bodyMethod is null ? null : DynamicTokens.MakeDelegate(bodyMethod, typeof(CodeBody)));
            ErrorStacks.Register(f.Method, f.Code);
            if (install.BodyMethod is not null)
                ErrorStacks.Register(install.BodyMethod, f.Code, body: true);
            if (deferredInstalls is not null)
            {
                // Installed once compiled, off the page's thread (PromoteQueued).
                deferredInstalls.Add(install);
                continue;
            }
            install.Install();
        }
        foreach (var f in promoted)
        {
            DropNodesIfFinal(f);
            ReleaseBuilders(f);
        }
        promoted.Clear();
        foreach (var f in unfinished)
        {
            if (f.Tier0)
            {
                f.RuntimeMethod = made(f.Method.Name);
                if (f.BodyMethod is not null)
                {
                    var tier0Body = made(f.BodyMethod.Name);
                    f.Code.Body = tier0Body.CreateDelegate(typeof(CodeBody));
                    ErrorStacks.Register(tier0Body, f.Code, body: true);
                }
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
                f.Code.Body = DynamicTokens.MakeDelegate((DynamicMethod)f.BodyMethod, typeof(CodeBody));
                ErrorStacks.Register(f.BodyMethod, f.Code, body: true);
            }
            f.Code.Delegate = DynamicTokens.MakeDelegate((DynamicMethod)f.Method, R.DelegateType(f.Code.Signature));
            ErrorStacks.Register(f.Method, f.Code);
            f.Code.Pending = null;
        }
        foreach (var f in unfinished)
        {
            DropNodesIfFinal(f);
            ReleaseBuilders(f);
        }
        unfinished.Clear();
        Statistics.FlushMs += ScriptCompiler.Elapsed(t);
    }

    /// <summary>The methods of a batch's type by name. A few are asked for one by one: listing a type's methods leaves
    /// one reflection object for each, <see cref="object"/>'s own too, in the type's cache for its life (Memory-Plan ME25:
    /// most batches hold one method, and a page makes thousands).</summary>
    static Func<string, MethodInfo> MethodsOf(Type type, int functions)
    {
        const BindingFlags Declared = BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly;
        return functions <= 16
            ? name => type.GetMethod(name, Declared)
            : type.GetMethods(Declared).ToDictionary(m => m.Name, StringComparer.Ordinal).GetValueOrDefault;
    }

    /// <summary>
    /// Lets go of a function's own nodes once nothing will emit it again (Memory-Plan ME3): compiled optimised, or at tier 0
    /// with no promotion and no loop entries to make. Its children keep their own subtrees (Acornima nodes have no parent
    /// links); its scopes and bindings stay, as its children's code and later lazy analyses resolve names through them.
    /// </summary>
    /// <remarks>Kept: a unit with a direct eval or <c>with</c> (eval code is analysed against its callers' nodes and
    /// scopes), a function whose promoted method may still make loop entries, and a callee small enough to inline, which
    /// a later caller reads whole.</remarks>
    void DropNodesIfFinal(FunctionInfo f)
    {
        if (!Options.DropNodes || f.Node is null || HasDynamicScopes || f.Code.OnHotLoop is not null || IsInlinable(f))
            return;
        if (f.Tier0 ? f.Code.Promoter is not null : f.Method is not DynamicMethod)
            return;
        HasLoops(f);
        f.Node = null;
        f.OsrLoops = null;
        // A class's node is read by its analysis and by the emission of the function the class is in (through the class
        // node's own link to its ClassInfo); held by its constructor, it kept every method's nodes.
        foreach (var child in f.Children)
            if (child.IsClassConstructor && child.Class is { } c)
                c.Node = null;
        foreach (var s in f.AllScopes)
        {
            s.Node = null;
            s.HoistedFunctions.Clear();
            foreach (var b in s.Bindings)
            {
                b.Writes = null;
                b.References = null;
            }
        }
        Statistics.NodesDropped++;
    }

    /// <summary>The shape <c>FunctionEmitter.InlineBody</c> starts from: a plain function whose body is one <c>return</c>.</summary>
    static bool IsInlinable(FunctionInfo f) =>
        f.Kind == FunctionKind.Normal && f.Node is IFunction { Body: FunctionBody { Body: [ReturnStatement { Argument: not null }] } };

    /// <summary>Parses a function the pre-parse skipped, with its own lazy children skipped, and analyses it.</summary>
    void ParseLazy(FunctionInfo info)
    {
        var lazy = info.Lazy;
        long t0 = Stopwatch.GetTimestamp();
        // A method is no expression alone: it is parsed as the one member of an object literal or class.
        var (prefix, suffix) = lazy.Kind != LazyKind.Method ? ("", "") : lazy.InClass ? ("(class{", "})") : ("({", "})");
        var skeleton = PreParser.Build(Source.Substring(lazy.Start, lazy.End - lazy.Start), lazy.Start, [.. lazy.Children], prefix, suffix);
        IFunction node;
        try
        {
            var parser = lazy.Kind == LazyKind.Arrow ? lazyArrowParser ??= new Parser(LazyArrowParserOptions) : LazyParser;
            node = parser.ParseExpression(skeleton.Text, Options.SourceName, info.Strict) switch
            {
                ObjectExpression { Properties: [Property { Value: IFunction method }] } when lazy.Kind == LazyKind.Method => method,
                ClassExpression { Body.Body: [MethodDefinition { Value: IFunction method }] } when lazy.Kind == LazyKind.Method => method,
                IFunction f when lazy.Kind != LazyKind.Method => f,
                _ => throw JsException.SyntaxError("Unexpected token"),
            };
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
        skeleton.Parsed();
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
