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
    public readonly CompilerStatistics Statistics = new();
    GlobalDeclarations globals;
    readonly Parser parser;
    readonly List<FunctionInfo> unfinished = [];
    readonly Lock gate = new();
    int depth;

    /// <summary>A literal's pattern is checked by the engine's own parser (Browser-Plan §3.6), its early errors reported as
    /// the script's: the hook replaces Acornima's validation.</summary>
    static readonly ParserOptions ParserOptions = new() { EcmaVersion = EcmaVersion.Latest, OnRegExp = ValidateRegExp };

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

    public CompilationUnit(Realm realm, string source, CompileOptions options)
    {
        Realm = realm;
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
        };
        var range = info.Class?.Node is Node classNode ? classNode : info.Node;
        if (info.Lazy is not null)
            (code.SourceStart, code.SourceEnd) = (info.Lazy.Start, info.Lazy.End);
        else if (range is not null && info.Skeleton is { } sk)
            (code.SourceStart, code.SourceEnd) = (sk.ToOriginal(range.Start), sk.ToOriginal(range.End));
        return code;
    }

    /// <summary>Parses the script (its skeleton when lazy), analyses it and emits its top level.</summary>
    public FunctionCode CompileScript()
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
        lock (gate)
        {
            DirectCallBudget = 32;
            Emit(info);
            Flush();
        }
        Script = info;
        return info.Code;
    }

    /// <summary>Parses the module (its skeleton when lazy), analyses it, emits its top level and lays out its record's code.</summary>
    public ModuleCode CompileModule()
    {
        long t0 = Stopwatch.GetTimestamp();
        var skeleton = PreParser.Build(Source, 0, Source.Length, Options.Lazy ? PreParser.Scan(Source) : []);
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
        var analysis = new ModuleAnalysis();
        currentSkeleton = skeleton;
        var info = new Analyzer(this, skeleton).AnalyzeModule(module, analysis);
        info.Module = analysis;
        LayOutTree(info);
        var code = ModuleCodeOf(info, analysis);
        Referrer = code;
        Statistics.AnalyzeMs += ScriptCompiler.Elapsed(t2);
        lock (gate)
        {
            DirectCallBudget = 32;
            Emit(info);
            Flush();
        }
        Script = info;
        return code;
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
                Emit((FunctionInfo)code.Pending);
                Flush();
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
        info.Method = new DynamicMethod("js:" + (info.Name.Length == 0 ? "anonymous" : info.Name), typeof(JsValue), R.ParameterTypes(signature), typeof(CompilationUnit).Module, skipVisibility: true);
        if (info.UsesRuntimeAsync(Options))
            info.BodyMethod = AsyncType().DefineMethod("js:" + info.Name + "*" + asyncMethods++, MethodAttributes.Public | MethodAttributes.Static,
                typeof(Task<JsValue>), R.AsyncBodyParameterTypes);
        else if (info.IsSuspending)
            info.BodyMethod = new DynamicMethod(info.Method.Name + "*", typeof(JsValue), R.BodyParameterTypes, typeof(CompilationUnit).Module, skipVisibility: true);
        if (info.BodyMethod is MethodBuilder async)
            async.SetImplementationFlags(MethodImplAttributes.Async);
        depth++;
        try
        {
            var emitter = new FunctionEmitter(this, info);
            emitter.Emit();
            Statistics.IlBytes += info.Method.GetILGenerator().ILOffset;
            if (info.IsSuspending)
            {
                new FunctionEmitter(this, info, bodyMode: true).Emit();
                Statistics.IlBytes += BodyIl(info).ILOffset;
            }
        }
        finally
        {
            depth--;
        }
        unfinished.Add(info);
        Statistics.FunctionsCompiled++;
        Statistics.EmitMs += ScriptCompiler.Elapsed(t);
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
        var asyncType = asyncTypeBuilder?.CreateType();
        asyncTypeBuilder = null;
        foreach (var f in unfinished)
        {
            if (f.BodyMethod is MethodBuilder builder)
                f.Code.Body = asyncType.GetMethod(builder.Name).CreateDelegate(typeof(AsyncBody));
            else if (f.BodyMethod is not null)
                f.Code.Body = f.BodyMethod.CreateDelegate(typeof(CodeBody));
            f.Code.Delegate = f.Method.CreateDelegate(R.DelegateType(f.Code.Signature));
            f.Code.Pending = null;
        }
        unfinished.Clear();
    }

    /// <summary>Parses a function the pre-parse skipped, with its own lazy children skipped, and analyses it.</summary>
    void ParseLazy(FunctionInfo info)
    {
        var lazy = info.Lazy;
        long t0 = Stopwatch.GetTimestamp();
        var skeleton = PreParser.Build(Source, lazy.Start, lazy.End, lazy.Children);
        Expression node;
        try
        {
            node = parser.ParseExpression(skeleton.Text, Options.SourceName, info.Strict);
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
        new Analyzer(this, skeleton).AnalyzeLazy(info, (IFunction)node);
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
