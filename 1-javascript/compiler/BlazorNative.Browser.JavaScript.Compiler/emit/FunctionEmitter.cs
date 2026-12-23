using System.Reflection.Emit;
using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// Emits one function's IL (Browser-Plan §4.1, step 5). The method takes the function object, <c>this</c>,
/// <c>new.target</c> and its parameters; bindings are IL locals unless captured, then slots of their scope's
/// environment array. Values are <see cref="JsValue"/>s on the stack, or <c>double</c>s and <c>bool</c>s where the
/// expression is known to give one. This part: the prologue, bindings, scopes, control flow and statements.
/// </summary>
sealed partial class FunctionEmitter
{
    readonly CompilationUnit unit;
    readonly FunctionInfo info;
    readonly ILGenerator il;
    readonly List<object> constants;
    /// <summary>How many of <see cref="constants"/> an earlier method of the function made.</summary>
    readonly int inherited;
    readonly bool strict;
    Statement completionReset;
    LocalBuilder constantsLocal, realmLocal, codeLocal, returnLocal, storeTemp, storeTempNumber;
    /// <summary>The closure's environment (<see cref="ScriptFunction.Env"/>), read into a local at entry: its accesses were
    /// a tenth of YouTube's tier-0 IL as <c>ldarg.0; ldfld</c> each (Youtube-Plan YT18). Null: read where used.</summary>
    LocalBuilder closureEnvLocal;
    Label returnLabel;
    Scope scope;

    /// <param name="bodyMode">Emit a suspending function's body method instead of the method its calls reach.</param>
    /// <param name="constants">The constants to start from: a promoted method keeps its tier-0 method's (J22), so a call
    /// still in the tier-0 method finds its own at the same indexes.</param>
    /// <param name="osrLoop">Emit the entry method that starts at this loop's head (J23).</param>
    public FunctionEmitter(CompilationUnit unit, FunctionInfo info, bool bodyMode = false, List<object> constants = null, Node osrLoop = null)
    {
        this.osrLoop = osrLoop;
        this.constants = constants ?? [];
        inherited = this.constants.Count;
        this.unit = unit;
        this.info = info;
        this.bodyMode = bodyMode;
        runtimeAsync = bodyMode && info.UsesRuntimeAsync(unit.Options);
        var live = bodyMode ? CompilationUnit.BodyIl(info) : CompilationUnit.MainIl(info);
        // An entry method is never cached: a cached function's tier-0 method has no entries.
        il = osrLoop is null ? unit.Recorder?.Tee(info, bodyMode ? info.BodyMethod : info.Method, live) ?? live : live;
        strict = info.Strict;
    }

    // ---- kinds of values on the stack

    enum Kind { Value, Number, Bool }

    void Convert(Kind from, Kind to)
    {
        if (from == to)
            return;
        switch (from, to)
        {
            case (Kind.Number, Kind.Value):
                il.Emit(OpCodes.Newobj, R.NumberValue);
                break;
            case (Kind.Bool, Kind.Value):
                il.Emit(OpCodes.Call, R.Op(nameof(Op.Boxed)));
                break;
            case (Kind.Value, Kind.Number):
                il.Emit(OpCodes.Call, R.Op(nameof(Op.ToNumber)));
                break;
            case (Kind.Value, Kind.Bool):
                il.Emit(OpCodes.Call, R.Op(nameof(Op.ToBoolean)));
                break;
            case (Kind.Bool, Kind.Number):
                il.Emit(OpCodes.Conv_R8);
                break;
            case (Kind.Number, Kind.Bool):
                il.Emit(OpCodes.Newobj, R.NumberValue);
                il.Emit(OpCodes.Call, R.Op(nameof(Op.ToBoolean)));
                break;
        }
    }

    // ---- constants and temporaries

    /// <summary>Loads a constant of the method as its type for the IL that uses it.</summary>
    /// <remarks>An element of the constants' <c>object[]</c> used as a <typeparamref name="T"/> with no cast: the JIT
    /// does not verify the reference types of the stack, and an <c>Unsafe.As&lt;T&gt;</c> at each load was 9 % of
    /// YouTube's app script's IL, a call for the JIT to resolve at every one (Youtube-Plan YT18).</remarks>
    void EmitConstant<T>(T value) where T : class
    {
        int index = constants.Count;
        constants.Add(value);
        il.Emit(OpCodes.Ldloc, constantsLocal);
        il.Emit(OpCodes.Ldc_I4, index);
        il.Emit(OpCodes.Ldelem_Ref);
    }

    readonly Dictionary<Type, Stack<LocalBuilder>> temps = [];

    LocalBuilder Temp(Type t) => temps.TryGetValue(t, out var s) && s.Count > 0 ? s.Pop() : DeclareLocal(t);

    void Free(LocalBuilder local)
    {
        if (!temps.TryGetValue(local.LocalType, out var s))
            temps[local.LocalType] = s = new Stack<LocalBuilder>();
        s.Push(local);
    }

    void Undefined() => il.Emit(OpCodes.Ldsfld, R.Undefined);

    void Call(string op) => il.Emit(OpCodes.Call, R.Op(op));

    void LoadRealm() => il.Emit(OpCodes.Ldloc, realmLocal);

    PropertySite NewSite(object key, int position = -1) => new(key, strict, position, unit.Realm?.ObjectPrototype);

    // ---- source positions (ErrorStacks)

    /// <summary><paramref name="node"/>'s position in the script's source; -1 inside an inlined callee, whose source is
    /// not this function's.</summary>
    int Pos(Node node) => inlined is not null ? -1 : info.Skeleton is { } sk ? sk.ToOriginal(node.Start) : node.Start;

    /// <summary>Before a call: stores where it is in the function's code, the position an error stack shows for this
    /// function's frame while the call runs. One store per call is the whole cost of positions in optimised code, which
    /// has no IL offsets to map (DynamicMethods have no debug information).</summary>
    void MarkCall(Node node)
    {
        if (inlined is not null)
            return;
        MarkCallAt(Pos(node));
    }

    void MarkCallAt(int position)
    {
        il.Emit(OpCodes.Ldloc, codeLocal);
        il.Emit(OpCodes.Ldc_I4, position);
        il.Emit(OpCodes.Stfld, R.CodePosition);
    }

    /// <summary>Where a call's frame points: a method's name, otherwise the callee.</summary>
    static Node CallAt(Expression callee) => callee is MemberExpression { Computed: false } m ? m.Property : callee;

    // ---- the method

    public void Emit()
    {
        constantsLocal = DeclareLocal(typeof(object[]));
        realmLocal = DeclareLocal(typeof(Realm));
        codeLocal = DeclareLocal(typeof(FunctionCode));
        returnLocal = DeclareLocal(typeof(JsValue));
        storeTemp = DeclareLocal(typeof(JsValue));
        storeTempNumber = DeclareLocal(typeof(double));
        returnLabel = il.DefineLabel();
        if (unit.Options.InferNumbers && !bodyMode && !info.HasDynamicScope)
            NumericInference.Run(info);
        if (info.Code.IsConstructorKind && !bodyMode)
            info.Code.ThisProperties = ThisProperties.Count(info);

        if (unit.Options.InterruptChecks)
            il.Emit(OpCodes.Call, R.Interrupted);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, R.FunctionRealm);
        il.Emit(OpCodes.Stloc, realmLocal);
        LoadRealm();
        Call(nameof(Op.CheckStack));
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, R.CodeOfFunction);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Stloc, codeLocal);
        il.Emit(OpCodes.Ldfld, bodyMode ? R.BodyConstants : R.Constants);
        il.Emit(OpCodes.Stloc, constantsLocal);
        if (osrLoop is null && !bodyMode && OuterEnvironments(info))
        {
            closureEnvLocal = DeclareLocal(typeof(JsValue[]));
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, R.FunctionEnv);
            il.Emit(OpCodes.Stloc, closureEnvLocal);
        }
        if (info.Tier0)
            EmitHeat(!bodyMode && CompilationUnit.HasLoops(info) ? nameof(Op.Tier0LoopCall) : nameof(Op.Tier0Call));
        // A script's chunk gives the hole while no statement of it set the completion value.
        if (info.ChunkOf is not null && TracksCompletion)
            il.Emit(OpCodes.Ldsfld, R.Hole);
        else
            Undefined();
        il.Emit(OpCodes.Stloc, returnLocal);
        if (info.Tier0 && !bodyMode)
            info.OsrLoops = OsrFunction && unit.Options.Osr ? [] : null;
        if (osrLoop is not null)
            BeginOsrEntry();
        if (bodyMode)
        {
            EmitBody();
            info.Code.BodyConstants = constants.ToArray();
            return;
        }
        if (info.IsClassConstructor)
        {
            var ok = il.DefineLabel();
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Brtrue, ok);
            il.Emit(OpCodes.Ldarg_0);
            Call(nameof(Op.ThrowClassCall));
            il.MarkLabel(ok);
        }
        if (info.IsAsync && !info.IsGenerator)
            EnterAsyncFunctionScope();
        else
            EnterFunctionScope();

        switch (info.Node)
        {
            case not null when info.IsSuspending:
                EmitStart();
                break;
            case Script script when info.IsEval:
                EmitEvalBody(script);
                break;
            case Script script:
                EmitScriptBody(script);
                break;
            case Module module:
                EmitStatementsOrChunks(module.Body);
                break;
            case FunctionBody chunkBody when info.ChunkOf is not null:
                EmitStatementsOrChunks(chunkBody.Body);
                if (!TracksCompletion)
                {
                    il.Emit(OpCodes.Ldsfld, R.Hole);
                    il.Emit(OpCodes.Stloc, returnLocal);
                }
                break;
            case IFunction f when !info.IsDefaultConstructor:
                if (info.IsClassConstructor && info.Kind == FunctionKind.BaseConstructor)
                    EmitInitializeInstance();
                if (f.Body is FunctionBody body)
                    EmitStatementsOrChunks(body.Body);
                else
                {
                    EmitValue((Expression)f.Body);
                    il.Emit(OpCodes.Stloc, returnLocal);
                }
                break;
            default:
                if (info.Kind == FunctionKind.Initializer)
                    EmitInitializerBody();
                else
                    EmitDefaultConstructor();
                break;
        }

        il.MarkLabel(returnLabel);
        if (info.Kind == FunctionKind.DerivedConstructor)
            EmitDerivedReturn();
        il.Emit(OpCodes.Ldloc, returnLocal);
        il.Emit(OpCodes.Ret);
        if (osrLoop is not null)
            EndOsrEntry();
        info.Code.Constants = constants.ToArray();
    }

    // ---- this as an object

    /// <summary>The function's <c>this</c> as an object (null when it is not one), checked once at entry; null when not
    /// kept. A derived constructor's <c>this</c> is bound later, a suspending function's body runs in another method.</summary>
    LocalBuilder thisObject;
    /// <summary><see cref="thisObject"/> is never null: a sloppy function's <c>this</c> is made an object at entry, a
    /// base constructor's is the new object.</summary>
    bool thisIsObject;

    void CacheThisObject(Binding thisBinding)
    {
        if (bodyMode || info.IsSuspending || thisBinding.References is null || info.Kind is not (FunctionKind.Normal or FunctionKind.Method
            or FunctionKind.Getter or FunctionKind.Setter or FunctionKind.BaseConstructor))
            return;
        thisObject = DeclareLocal(typeof(JsObject));
        LoadBinding(thisBinding);
        Call(nameof(Op.ObjectOf));
        il.Emit(OpCodes.Stloc, thisObject);
        thisIsObject = !strict && info.Kind is not FunctionKind.BaseConstructor || info.Kind == FunctionKind.BaseConstructor;
    }

    /// <summary>The name of <c>this.name</c> when its read or write may go through <see cref="thisObject"/>.</summary>
    string ThisMember(MemberExpression me) =>
        thisObject is not null && inlined is null && me is { Object: ThisExpression, Optional: false, Computed: false, Property: Identifier { Name: var name } }
            && name != "length" && !Conversions.TryGetArrayIndex(name, out _) ? name : null;

    // ---- scopes and bindings

    /// <summary>The prologue's bindings: the function's environment, <c>this</c>, <c>new.target</c>, <c>arguments</c>,
    /// parameters, hoisted <c>var</c>s and function declarations.</summary>
    void EnterFunctionScope()
    {
        var fs = info.Scope;
        // A named function expression's own name, when captured, sits in an environment of its own above the parameters.
        if (fs.Parent is { } self && self.Function == info && self.HasEnvironment)
        {
            NewEnvironment(self, LoadClosureEnvironment);
            var b = self.Bindings[0];
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Newobj, R.ObjectValue);
            StoreBinding(b, Kind.Value);
        }
        scope = fs;
        if (info.Kind == FunctionKind.Module)
        {
            // The module environment, made and initialized by the module's record (InitializeEnvironment).
            fs.EnvironmentLocal = DeclareLocal(typeof(JsValue[]));
            LoadClosureEnvironment();
            il.Emit(OpCodes.Stloc, fs.EnvironmentLocal);
            if (info.This is { Captured: true } moduleThis)
            {
                Undefined();
                StoreBinding(moduleThis, Kind.Value);
            }
            return;
        }
        if (fs.HasEnvironment)
            NewEnvironment(fs, EmitParentEnvironment);
        if (info.This is { } thisBinding && (thisBinding.References is not null || thisBinding.Captured || info.IsClassConstructor || info.Kind == FunctionKind.Initializer))
        {
            if (info.Kind == FunctionKind.Script)
            {
                LoadRealm();
                il.Emit(OpCodes.Ldfld, typeof(Realm).GetField(nameof(Realm.GlobalObject)));
                il.Emit(OpCodes.Newobj, R.ObjectValue);
            }
            else if (!strict && info.Kind is FunctionKind.Normal or FunctionKind.Method or FunctionKind.Getter or FunctionKind.Setter)
            {
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldarg_0);
                Call(nameof(Op.SloppyThis));
            }
            else
                il.Emit(OpCodes.Ldarg_1);
            StoreBinding(thisBinding, Kind.Value);
            CacheThisObject(thisBinding);
        }
        if (info.NewTarget is { } nt)
        {
            il.Emit(OpCodes.Ldarg_2);
            Call(nameof(Op.NewTarget));
            StoreBinding(nt, Kind.Value);
        }
        bool array = info.Code.Signature == FunctionCode.ArraySignature;
        // Eval's vars object is empty before anything (a parameter's default may already run eval).
        if (fs.Find(Analyzer.EvalVarsBinding) is { } evalVars)
        {
            Undefined();
            StoreBinding(evalVars, Kind.Value);
        }
        if (info.Arguments is { } args)
        {
            il.Emit(OpCodes.Ldarg_3);
            LoadRealm();
            if (info.HasMappedArguments)
            {
                // Each parameter index maps to its binding's slot; a name repeated maps only its last occurrence.
                var slots = new int[info.Parameters.Count];
                for (int i = 0; i < slots.Length; i++)
                    slots[i] = info.Parameters.LastIndexOf(info.Parameters[i]) == i ? info.Parameters[i].Slot : -1;
                if (fs.EnvironmentLocal is null)
                    il.Emit(OpCodes.Ldnull);
                else
                    il.Emit(OpCodes.Ldloc, fs.EnvironmentLocal);
                EmitConstant(slots);
                il.Emit(OpCodes.Ldarg_0);
                Call(nameof(Op.CreateMappedArguments));
            }
            else
                Call(nameof(Op.CreateArguments));
            StoreBinding(args, Kind.Value);
        }
        if (info.HasParameterExpressions && info.Node is IFunction complex)
        {
            EmitComplexParameters(complex);
            InitializeScopeBindings(fs);
            if (info.Kind != FunctionKind.Script)
                HoistFunctions(fs);
            return;
        }
        for (int i = 0; i < info.Parameters.Count; i++)
        {
            var p = info.Parameters[i];
            if (array)
            {
                // args.Length > i ? args[i] : undefined
                var has = il.DefineLabel();
                var done = il.DefineLabel();
                il.Emit(OpCodes.Ldarg_3);
                il.Emit(OpCodes.Ldlen);
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Bgt, has);
                Undefined();
                il.Emit(OpCodes.Br, done);
                il.MarkLabel(has);
                il.Emit(OpCodes.Ldarg_3);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem, R.V);
                il.MarkLabel(done);
                StoreBinding(p, Kind.Value);
            }
            else if (p.Captured || ParameterHasDefault(i) || info.Parameters.IndexOf(p) != i)
            {
                il.Emit(OpCodes.Ldarg, 3 + i);
                StoreBinding(p, Kind.Value);
            }
            else
                p.Argument = 3 + i;
        }
        EmitParameterDefaults();
        InitializeScopeBindings(fs);
        if (info.Kind != FunctionKind.Script)
            HoistFunctions(fs);
    }

    /// <summary>An async function's parameters: an error binding them rejects its promise instead of throwing
    /// (EvaluateAsyncFunctionBody), so they are bound inside a try.</summary>
    void EnterAsyncFunctionScope()
    {
        var bound = il.DefineLabel();
        var failed = il.DefineLabel();
        var error = DeclareLocal(typeof(Exception));
        BeginTry();
        EnterFunctionScope();
        il.Emit(OpCodes.Leave, bound);
        EndTryBody(null);
        il.BeginCatchBlock(typeof(Exception));
        il.Emit(OpCodes.Stloc, error);
        il.Emit(OpCodes.Leave, failed);
        il.EndExceptionBlock();
        il.MarkLabel(failed);
        il.Emit(OpCodes.Ldloc, error);
        LoadRealm();
        Call(nameof(Op.RejectedPromise));
        il.Emit(OpCodes.Stloc, returnLocal);
        il.Emit(OpCodes.Br, returnLabel);
        il.MarkLabel(bound);
    }

    bool ParameterHasDefault(int i) => info.Node is IFunction f && i < f.Params.Count && f.Params[i] is AssignmentPattern;

    /// <summary><c>function f(a = x)</c>: an undefined argument takes the default, evaluated in order.</summary>
    void EmitParameterDefaults()
    {
        if (info.Node is not IFunction f || info.IsDefaultConstructor)
            return;
        for (int i = 0; i < f.Params.Count; i++)
        {
            if (f.Params[i] is not AssignmentPattern ap)
                continue;
            var p = info.Parameters[i];
            var skip = il.DefineLabel();
            LoadBinding(p);
            il.Emit(OpCodes.Ldfld, R.O);
            il.Emit(OpCodes.Ldsfld, typeof(Tag).GetField(nameof(Tag.Undefined)));
            il.Emit(OpCodes.Bne_Un, skip);
            EmitNamed(ap.Right, p.Name);
            StoreBinding(p, Kind.Value);
            il.MarkLabel(skip);
        }
    }

    /// <summary>A new environment array for <paramref name="s"/>: its slot 0 the parent environment.</summary>
    void NewEnvironment(Scope s, Action emitParent)
    {
        // The parent is read before this scope's local exists, so it is never this scope's own (older) environment.
        s.EnvironmentLocal = null;
        il.Emit(OpCodes.Ldc_I4, s.EnvironmentSize);
        il.Emit(OpCodes.Newarr, R.V);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldc_I4_0);
        emitParent();
        il.Emit(OpCodes.Newobj, R.ObjectValue);
        il.Emit(OpCodes.Stelem, R.V);
        s.EnvironmentLocal = DeclareLocal(typeof(JsValue[]));
        il.Emit(OpCodes.Stloc, s.EnvironmentLocal);
    }

    /// <summary>The environment new closures and scopes get as their parent: the innermost scope of this function that
    /// has one, else the function's own.</summary>
    void EmitParentEnvironment() => EmitEnvironmentAbove(scope);

    void EmitEnvironmentAbove(Scope from)
    {
        for (var s = from; s is not null && s.Function == info; s = s.Parent)
        {
            if (s.HasEnvironment && s.EnvironmentLocal is not null)
            {
                il.Emit(OpCodes.Ldloc, s.EnvironmentLocal);
                return;
            }
        }
        LoadClosureEnvironment();
    }

    /// <summary>The closure's environment, read once at entry where an outer scope has one (<see cref="closureEnvLocal"/>).</summary>
    void LoadClosureEnvironment()
    {
        if (closureEnvLocal is not null)
        {
            il.Emit(OpCodes.Ldloc, closureEnvLocal);
            return;
        }
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, R.FunctionEnv);
    }

    /// <summary>Whether a scope of an enclosing function has an environment, which this one may read through its closure's.</summary>
    static bool OuterEnvironments(FunctionInfo info)
    {
        for (var s = info.DefinitionScope; s is not null; s = s.Parent)
            if (s.HasEnvironment)
                return true;
        return false;
    }

    /// <summary>Enters a block-level scope: its environment, its uninitialized lexical bindings, its hoisted functions.</summary>
    void EnterScope(Scope s)
    {
        if (s is null)
            return;
        if (s.HasEnvironment)
            NewEnvironment(s, EmitParentEnvironment);
        scope = s;
        InitializeScopeBindings(s);
        HoistFunctions(s);
    }

    void ExitScope(Scope s)
    {
        if (s is not null)
            scope = s.Parent;
    }

    /// <summary>Runs of at least <see cref="FillRun"/> consecutive environment slots of captured vars, each set to
    /// undefined by one call; the bindings so set, or null.</summary>
    HashSet<Binding> FillUndefinedVars(Scope s)
    {
        if (s.EnvironmentLocal is null)
            return null;
        static bool Fillable(Binding b) => b is { Kind: BindingKind.Var, Captured: true, IsNumber: false } && b.Name != Analyzer.EvalVarsBinding;
        var slots = s.Bindings.Where(Fillable).OrderBy(b => b.Slot).ToList();
        HashSet<Binding> filled = null;
        for (int i = 0; i < slots.Count;)
        {
            int j = i + 1;
            while (j < slots.Count && slots[j].Slot == slots[j - 1].Slot + 1)
                j++;
            if (j - i >= FillRun)
            {
                il.Emit(OpCodes.Ldloc, s.EnvironmentLocal);
                il.Emit(OpCodes.Ldc_I4, slots[i].Slot);
                il.Emit(OpCodes.Ldc_I4, j - i);
                Call(nameof(Op.FillUndefined));
                filled ??= [];
                for (int k = i; k < j; k++)
                    filled.Add(slots[k]);
            }
            i = j;
        }
        return filled;
    }

    const int FillRun = 4;

    void InitializeScopeBindings(Scope s)
    {
        var filled = FillUndefinedVars(s);
        foreach (var b in s.Bindings)
        {
            if (b.Name == Analyzer.EvalVarsBinding || filled?.Contains(b) == true)
                continue;
            switch (b.Kind)
            {
                case BindingKind.Var:
                    if (b.IsNumber)
                    {
                        il.Emit(OpCodes.Ldc_R8, 0.0);
                        StoreBinding(b, Kind.Number);
                    }
                    else
                    {
                        Undefined();
                        StoreBinding(b, Kind.Value);
                    }
                    break;
                case BindingKind.Let or BindingKind.Const or BindingKind.Class or BindingKind.ClassInner:
                    if (b.Captured || b.NeedsTdz)
                    {
                        il.Emit(OpCodes.Ldsfld, R.Uninitialized);
                        StoreBinding(b, Kind.Value);
                    }
                    break;
            }
        }
    }

    void HoistFunctions(Scope s)
    {
        // Declarations whose bindings live in the scope's own environment: one helper call for them all.
        var batch = s.Kind == ScopeKind.Script || s.EnvironmentLocal is null ? null
            : s.HoistedFunctions.Where(fd => fd.Id.UserData is Binding { Captured: true, Slot: >= 0 } b && b.Scope == s).ToList();
        if (batch is { Count: >= 4 })
        {
            EmitConstant(batch.Select(fd => ((FunctionInfo)fd.UserData).Code).ToArray());
            EmitConstant(batch.Select(fd => fd.Id.Name).ToArray());
            EmitConstant(batch.Select(fd => ((Binding)fd.Id.UserData).Slot).ToArray());
            EmitParentEnvironment();
            il.Emit(OpCodes.Ldloc, s.EnvironmentLocal);
            LoadRealm();
            Call(nameof(Op.HoistFunctions));
        }
        var batched = batch is { Count: >= 4 } ? batch.ToHashSet() : null;
        foreach (var fd in s.HoistedFunctions)
        {
            if (batched is not null && batched.Contains(fd))
                continue;
            var child = (FunctionInfo)fd.UserData;
            EmitClosure(child, new JsValue(fd.Id.Name));
            if (s.Kind == ScopeKind.Script)
            {
                il.Emit(OpCodes.Stloc, storeTemp);
                LoadRealm();
                il.Emit(OpCodes.Ldstr, fd.Id.Name);
                il.Emit(OpCodes.Ldloc, storeTemp);
                il.Emit(unit.Options.IsEval ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                Call(nameof(Op.DeclareGlobalFunction));
            }
            else
                StoreBinding((Binding)fd.Id.UserData, Kind.Value);
        }
    }

    /// <summary>The binding's storage: its environment slot, IL argument or local.</summary>
    LocalBuilder LocalOf(Binding b) => b.Local ??= DeclareLocal(b.IsNumber ? typeof(double) : typeof(JsValue));

    /// <summary>Loads the environment array holding <paramref name="b"/>: this function's scope local, or a walk up
    /// from the closure's environment.</summary>
    void EmitEnvironmentOf(Binding b)
    {
        var target = b.Scope;
        if (b.Slot < 0)
            throw new InvalidOperationException($"binding {b.Name} was captured after its function was laid out");
        if (target.Function == info)
        {
            il.Emit(OpCodes.Ldloc, target.EnvironmentLocal ?? throw new InvalidOperationException($"scope of {b.Name} has no environment yet"));
            return;
        }
        LoadClosureEnvironment();
        for (var s = info.DefinitionScope; s != target; s = s.Parent)
        {
            if (s is null)
                throw new InvalidOperationException($"binding {b.Name} not on the scope chain");
            if (!s.HasEnvironment)
                continue;
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ldelem, R.V);
            il.Emit(OpCodes.Ldfld, R.O);
            il.Emit(OpCodes.Castclass, typeof(JsValue[]));
        }
    }

    /// <summary>Loads a binding in its natural kind (a number binding as a double), checking the TDZ if it needs it.</summary>
    Kind LoadBinding(Binding b, bool checkTdz = true)
    {
        if (b.Kind == BindingKind.Import)
        {
            EmitConstant(b.ImportCell);
            Call(nameof(Op.ReadImport));
            return Kind.Value;
        }
        if (inlined is not null && inlined.TryGetValue(b, out var arg))
        {
            il.Emit(OpCodes.Ldloc, arg.Local);
            return arg.Kind;
        }
        if (b.Accumulates)
        {
            EmitAccumulatorRefs(b);
            Call(nameof(Op.ReadAccumulated));
        }
        else if (b.Captured)
        {
            EmitEnvironmentOf(b);
            il.Emit(OpCodes.Ldc_I4, b.Slot);
            il.Emit(OpCodes.Ldelem, R.V);
        }
        else if (b.Kind == BindingKind.SelfName)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Newobj, R.ObjectValue);
            return Kind.Value;
        }
        else if (b.Argument >= 0)
            il.Emit(OpCodes.Ldarg, b.Argument);
        else
        {
            il.Emit(OpCodes.Ldloc, LocalOf(b));
            if (b.IsNumber)
                return Kind.Number;
        }
        if (checkTdz && (b.NeedsTdz || b.Captured && b.IsLexical && NeedsCapturedTdz(b)))
        {
            il.Emit(OpCodes.Ldstr, b.Name);
            Call(nameof(Op.CheckTdz));
        }
        return Kind.Value;
    }

    /// <summary>A captured lexical binding read from another function needs a check if that function can run before the
    /// binding is initialized (decided by the analysis, <see cref="Binding.NeedsTdz"/>).</summary>
    static bool NeedsCapturedTdz(Binding b) => b.NeedsTdz;

    /// <summary>Stores the value on the stack (of kind <paramref name="kind"/>) into the binding, no checks.</summary>
    void StoreBinding(Binding b, Kind kind)
    {
        if (b.Captured)
        {
            Convert(kind, Kind.Value);
            il.Emit(OpCodes.Stloc, storeTemp);
            EmitEnvironmentOf(b);
            il.Emit(OpCodes.Ldc_I4, b.Slot);
            il.Emit(OpCodes.Ldloc, storeTemp);
            il.Emit(OpCodes.Stelem, R.V);
        }
        else if (b.Argument >= 0)
        {
            Convert(kind, Kind.Value);
            il.Emit(OpCodes.Starg, b.Argument);
        }
        else if (b.Kind == BindingKind.SelfName)
            il.Emit(OpCodes.Pop);
        else
        {
            Convert(kind, b.IsNumber ? Kind.Number : Kind.Value);
            il.Emit(OpCodes.Stloc, LocalOf(b));
        }
        if (b.Accumulates)
        {
            EmitAccumulatorRef(b);
            Call(nameof(Op.DropAccumulated));
        }
    }

    /// <summary>The IL local holding a binding's accumulator when no closure captures it.</summary>
    LocalBuilder AccumulatorLocalOf(Binding b) => b.AccumulatorLocal ??= DeclareLocal(typeof(JsValue));

    /// <summary>A reference to an accumulating binding's accumulator: the environment slot after its own, or its local.</summary>
    void EmitAccumulatorRef(Binding b)
    {
        if (b.Captured)
        {
            EmitEnvironmentOf(b);
            il.Emit(OpCodes.Ldc_I4, b.Slot + 1);
            il.Emit(OpCodes.Ldelema, R.V);
        }
        else
            il.Emit(OpCodes.Ldloca, AccumulatorLocalOf(b));
    }

    /// <summary>References to an accumulating binding's value and its accumulator, as <c>Op</c>'s accumulator methods take them.</summary>
    void EmitAccumulatorRefs(Binding b)
    {
        if (b.Captured)
        {
            EmitEnvironmentOf(b);
            il.Emit(OpCodes.Ldc_I4, b.Slot);
            il.Emit(OpCodes.Ldelema, R.V);
        }
        else
            il.Emit(OpCodes.Ldloca, LocalOf(b));
        EmitAccumulatorRef(b);
    }

    /// <summary>An assignment to an existing binding: TDZ and const checks first.</summary>
    void AssignBinding(Binding b, Kind kind)
    {
        if (b.IsConst || b.Kind == BindingKind.SelfName)
        {
            il.Emit(OpCodes.Pop);
            if (b.NeedsTdz || b.Captured)
            {
                LoadBinding(b);
                il.Emit(OpCodes.Pop);
            }
            if (b.Kind == BindingKind.SelfName && !strict)
                return;
            il.Emit(OpCodes.Ldstr, b.Name);
            Call(nameof(Op.ThrowConstAssign));
            return;
        }
        if (b.IsLexical && (b.NeedsTdz || b.Captured && b.NeedsTdz))
        {
            LoadBinding(b);
            il.Emit(OpCodes.Pop);
        }
        StoreBinding(b, kind);
    }

    // ---- control flow

    sealed class JumpTarget
    {
        public Label Label;
        public int TryDepth;
        public int ContextDepth;
    }

    /// <summary>A region a jump out of must pass through: a lowered <c>finally</c>, or a <c>for-of</c> whose iterator closes.</summary>
    abstract class Region
    {
        public int TryDepth;
    }

    sealed class FinallyRegion : Region
    {
        public Label Finally;
        public LocalBuilder Exit;
        public readonly List<JumpTarget> Exits = [];
    }

    sealed class IteratorRegion : Region
    {
        public LocalBuilder Iterator;
    }

    /// <summary>A <c>for await</c> loop's body: leaving it awaits the iterator's <c>return()</c>.</summary>
    sealed class AsyncIteratorRegion : Region
    {
        public LocalBuilder Iterator;
    }

    sealed class LabelSet
    {
        public readonly List<string> Names = [];
        public JumpTarget Break;
        public JumpTarget Continue;
    }

    readonly List<LabelSet> labelSets = [];
    readonly List<Region> regions = [];
    int tryDepth;
    List<string> pendingLabels;

    JumpTarget Target() => new() { Label = il.DefineLabel(), TryDepth = tryDepth, ContextDepth = regions.Count };

    JumpTarget ReturnTarget => returnTarget ??= new JumpTarget { Label = returnLabel, TryDepth = 0, ContextDepth = 0 };
    JumpTarget returnTarget;

    void Jump(JumpTarget target)
    {
        for (int i = regions.Count - 1; i >= target.ContextDepth; i--)
        {
            switch (regions[i])
            {
                case IteratorRegion it:
                    il.Emit(OpCodes.Ldloc, it.Iterator);
                    Call(nameof(Op.ForOfClose));
                    break;
                case AsyncIteratorRegion ait:
                    EmitAsyncIteratorClose(ait.Iterator);
                    break;
                case FinallyRegion fin:
                    int k = fin.Exits.IndexOf(target);
                    if (k < 0)
                    {
                        fin.Exits.Add(target);
                        k = fin.Exits.Count - 1;
                    }
                    il.Emit(OpCodes.Ldc_I4, k + 1);
                    il.Emit(OpCodes.Stloc, fin.Exit);
                    il.Emit(OpCodes.Leave, fin.Finally);
                    return;
            }
        }
        il.Emit(tryDepth > target.TryDepth ? OpCodes.Leave : OpCodes.Br, target.Label);
    }

    /// <summary>A loop's or labelled statement's label set: the labels written before it, and its own break target.</summary>
    LabelSet PushLabels(bool loop)
    {
        var set = new LabelSet { Break = Target() };
        if (pendingLabels is not null)
        {
            set.Names.AddRange(pendingLabels);
            pendingLabels = null;
        }
        if (loop)
            set.Continue = Target();
        labelSets.Add(set);
        return set;
    }

    void PopLabels(LabelSet set)
    {
        labelSets.Remove(set);
        il.MarkLabel(set.Break.Label);
    }

    void EmitBreak(Identifier label)
    {
        for (int i = labelSets.Count - 1; i >= 0; i--)
        {
            var set = labelSets[i];
            if (label is null ? set.Continue is not null || set.Names.Contains("<switch>") : set.Names.Contains(label.Name))
            {
                Jump(set.Break);
                return;
            }
        }
        throw new InvalidOperationException("break target not found");
    }

    void EmitContinue(Identifier label)
    {
        for (int i = labelSets.Count - 1; i >= 0; i--)
        {
            var set = labelSets[i];
            if (set.Continue is not null && (label is null || set.Names.Contains(label.Name)))
            {
                Jump(set.Continue);
                return;
            }
        }
        throw new InvalidOperationException("continue target not found");
    }

    /// <summary>A loop's head, reached at its start and at each back edge.</summary>
    void InterruptCheck(Statement loop)
    {
        if (unit.Options.InterruptChecks)
            il.Emit(OpCodes.Call, R.Interrupted);
        EmitRealmInterruptCheck();
        LoopHead(loop);
    }

    /// <summary>A tier-0 method's heat count (a call or a loop back edge): the function is compiled optimised once hot.</summary>
    void EmitHeat(string op)
    {
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, R.CodeOfFunction);
        Call(op);
    }

    /// <summary>The interrupt check (<see cref="Realm.RequestInterrupt"/>): one volatile read of
    /// <see cref="Op.InterruptsPending"/>, the call only when a realm has a request.</summary>
    void EmitRealmInterruptCheck()
    {
        var clear = il.DefineLabel();
        il.Emit(OpCodes.Volatile);
        il.Emit(OpCodes.Ldsfld, R.InterruptsPending);
        il.Emit(OpCodes.Brfalse, clear);
        LoadRealm();
        Call(nameof(Op.Interrupted));
        il.MarkLabel(clear);
    }

    // ---- statements

    void EmitScriptBody(Script script)
    {
        var g = unit.ScriptGlobals;
        LoadRealm();
        EmitStringArray(g.Vars);
        EmitStringArray(g.Functions);
        if (unit.Options.IsEval && info.Scope.Kind == ScopeKind.Script)
            Call(nameof(Op.EvalDeclareGlobals));
        else
        {
            EmitStringArray(g.Lets);
            EmitStringArray(g.Consts);
            Call(nameof(Op.DeclareGlobals));
        }
        HoistFunctions(info.Scope);
        EmitStatementsOrChunks(script.Body);
    }

    /// <summary>A script's (and eval code's) statements keep its completion value in <c>returnLocal</c>: an expression
    /// statement sets it, and a statement that UpdateEmpty gives undefined resets it first (ECMA-262 §14).</summary>
    bool TracksCompletion => info.Kind == FunctionKind.Script || info.IsEval || info.ChunkRoot.Kind == FunctionKind.Script;

    void ResetCompletion()
    {
        if (!TracksCompletion)
            return;
        Undefined();
        il.Emit(OpCodes.Stloc, returnLocal);
    }

    void EmitStringArray(List<string> items)
    {
        il.Emit(OpCodes.Ldc_I4, items.Count);
        il.Emit(OpCodes.Newarr, typeof(string));
        for (int i = 0; i < items.Count; i++)
        {
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldc_I4, i);
            il.Emit(OpCodes.Ldstr, items[i]);
            il.Emit(OpCodes.Stelem_Ref);
        }
    }

    /// <summary>The top level's statements, or the calls of its chunks when the analysis split it.</summary>
    void EmitStatementsOrChunks(in NodeList<Statement> statements)
    {
        if (info.Scope.Chunks is { } chunks)
            EmitChunkCalls(chunks);
        else
            EmitStatements(statements);
    }

    /// <summary>A split body (YT2): each chunk made and called in order. A chunk that ran to its end gives
    /// <see cref="JsValue.Hole"/>; any other value is what a <c>return</c> in it gave, and ends the function, or for a
    /// script's chunk the completion value its statements left.</summary>
    void EmitChunkCalls(List<FunctionInfo> chunks)
    {
        var result = Temp(typeof(JsValue));
        var hole = typeof(Tag).GetField(nameof(Tag.Hole));
        foreach (var chunk in chunks)
        {
            EmitClosure(chunk, JsValue.EmptyString);
            Undefined();
            // The chunk's start, as its node may be dropped once it is emitted for good.
            if (inlined is null)
                MarkCallAt(chunk.Code.SourceStart);
            Call(nameof(Op.Call0));
            il.Emit(OpCodes.Stloc, result);
            var next = il.DefineLabel();
            il.Emit(OpCodes.Ldloca, result);
            il.Emit(OpCodes.Ldfld, R.O);
            il.Emit(OpCodes.Ldsfld, hole);
            il.Emit(OpCodes.Beq, next);
            il.Emit(OpCodes.Ldloc, result);
            il.Emit(OpCodes.Stloc, returnLocal);
            if (!TracksCompletion)
                Jump(ReturnTarget);
            il.MarkLabel(next);
        }
        Free(result);
    }

    void EmitStatements(in NodeList<Statement> statements)
    {
        foreach (var s in statements)
            EmitStatement(s);
    }

    void EmitStatement(Statement s)
    {
        switch (s)
        {
            case FunctionDeclaration fd:
                EmitFunctionDeclarationStatement(fd);
                return;
            case EmptyStatement or DebuggerStatement:
                return;
            case ExpressionStatement es when TracksCompletion:
                EmitValue(es.Expression);
                il.Emit(OpCodes.Stloc, returnLocal);
                return;
            case Directive:
                return;
            case ExpressionStatement es:
                EmitDiscard(es.Expression);
                return;
            case IfStatement or WhileStatement or DoWhileStatement or ForStatement or ForInStatement or ForOfStatement or SwitchStatement or TryStatement or WithStatement when TracksCompletion && completionReset != s:
                ResetCompletion();
                completionReset = s;
                EmitStatement(s);
                return;
            case VariableDeclaration vd:
                EmitVariableDeclaration(vd);
                return;
            case ReturnStatement rs:
                if (rs.Argument is not null)
                {
                    EmitValue(rs.Argument);
                    if (info.IsAsync && info.IsGenerator)
                        EmitAwait();
                    il.Emit(OpCodes.Stloc, returnLocal);
                }
                else
                {
                    Undefined();
                    il.Emit(OpCodes.Stloc, returnLocal);
                }
                Jump(ReturnTarget);
                return;
            case IfStatement ifs:
            {
                var otherwise = il.DefineLabel();
                var end = il.DefineLabel();
                EmitBranch(ifs.Test, otherwise, false);
                EmitStatement(ifs.Consequent);
                if (ifs.Alternate is not null)
                {
                    il.Emit(OpCodes.Br, end);
                    il.MarkLabel(otherwise);
                    EmitStatement(ifs.Alternate);
                }
                else
                    il.MarkLabel(otherwise);
                il.MarkLabel(end);
                return;
            }
            case BlockStatement block:
            {
                var bs = block.UserData as Scope;
                LabelSet set = pendingLabels is not null ? PushLabels(false) : null;
                EnterScope(bs);
                if (bs?.Chunks is { } chunks)
                    EmitChunkCalls(chunks);
                else
                    EmitStatements(block.Body);
                ExitScope(bs);
                if (set is not null)
                    PopLabels(set);
                return;
            }
            case ThrowStatement ts:
                thrownNew = ts.Argument as NewExpression;
                EmitValue(ts.Argument);
                thrownNew = null;
                il.Emit(OpCodes.Ldc_I4, Pos(ts.Argument is NewExpression ? ts.Argument : ts));
                Call(nameof(Op.Throw));
                il.Emit(OpCodes.Throw);
                return;
            case WhileStatement ws:
            {
                var set = PushLabels(true);
                il.MarkLabel(set.Continue.Label);
                InterruptCheck(ws);
                EmitBranch(ws.Test, set.Break.Label, false);
                EmitStatement(ws.Body);
                il.Emit(OpCodes.Br, set.Continue.Label);
                PopLabels(set);
                return;
            }
            case DoWhileStatement dw:
            {
                var set = PushLabels(true);
                var top = il.DefineLabel();
                il.MarkLabel(top);
                InterruptCheck(dw);
                EmitStatement(dw.Body);
                il.MarkLabel(set.Continue.Label);
                EmitBranch(dw.Test, top, true);
                PopLabels(set);
                return;
            }
            case ForStatement fs:
                EmitFor(fs);
                return;
            case ForInStatement fi:
                osrBlocked++;
                EmitForIn(fi);
                osrBlocked--;
                return;
            case ForOfStatement fo:
                osrBlocked++;
                EmitForOf(fo);
                osrBlocked--;
                return;
            case BreakStatement bs2:
                EmitBreak(bs2.Label);
                return;
            case ContinueStatement cs:
                EmitContinue(cs.Label);
                return;
            case LabeledStatement ls:
            {
                (pendingLabels ??= []).Add(ls.Label.Name);
                if (IsLoop(ls.Body) || ls.Body is LabeledStatement)
                    EmitStatement(ls.Body);
                else
                {
                    var set = PushLabels(false);
                    EmitStatement(ls.Body);
                    PopLabels(set);
                }
                return;
            }
            case TryStatement ts2:
                osrBlocked++;
                EmitTry(ts2);
                osrBlocked--;
                return;
            case SwitchStatement sw:
                EmitSwitch(sw);
                return;
            case ImportDeclaration or ExportAllDeclaration or ExportNamedDeclaration { Declaration: null }:
                return;
            case ExportNamedDeclaration { Declaration: Statement exported }:
                EmitStatement(exported);
                return;
            case ExportDefaultDeclaration ed:
                EmitExportDefault(ed);
                return;
            case ClassDeclaration cd:
                EmitClass(cd);
                if (cd.Id.UserData is Binding b)
                    StoreBinding(b, Kind.Value);
                else
                {
                    il.Emit(OpCodes.Stloc, storeTemp);
                    LoadRealm();
                    il.Emit(OpCodes.Ldstr, cd.Id.Name);
                    il.Emit(OpCodes.Ldloc, storeTemp);
                    Call(nameof(Op.InitGlobalLexical));
                }
                return;
            case WithStatement ws:
                osrBlocked++;
                EmitWith(ws);
                osrBlocked--;
                return;
        }
        throw new NotSupportedException("statement " + s.Type);
    }

    /// <summary><c>export default</c>: a function is hoisted with the module; a class or a value goes in its binding.</summary>
    void EmitExportDefault(ExportDefaultDeclaration ed)
    {
        switch (ed.Declaration)
        {
            case FunctionDeclaration:
                return;
            case ClassDeclaration { Id: not null } named:
                EmitStatement(named);
                return;
            case ClassDeclaration anonymous:
                EmitClass(anonymous, "default");
                break;
            default:
                EmitNamed((Expression)ed.Declaration, "default");
                break;
        }
        StoreBinding(info.ChunkRoot.Module.Default, Kind.Value);
    }

    /// <summary>A function declaration where it stands: hoisted already, but in sloppy code a block's function also sets
    /// its Annex B var (B.3.2), and an <c>if</c> clause's makes its own block (B.3.3).</summary>
    void EmitFunctionDeclarationStatement(FunctionDeclaration fd)
    {
        Scope clause = null;
        if (info.ClauseFunctionScopes?.TryGetValue(fd, out clause) == true)
            EnterScope(clause);
        if (info.AnnexBFunctions?.TryGetValue(fd, out var var) == true)
        {
            Convert(LoadBinding((Binding)fd.Id.UserData), Kind.Value);
            if (var is not null)
                StoreBinding(var, Kind.Value);
            else
            {
                il.Emit(OpCodes.Stloc, storeTemp);
                EmitConstant(new GlobalSite(fd.Id.Name, strict));
                LoadRealm();
                il.Emit(OpCodes.Ldloc, storeTemp);
                Call(nameof(Op.SetGlobal));
            }
        }
        if (info.AnnexBEvalTargets?.TryGetValue(fd, out var target) == true)
        {
            Convert(LoadBinding((Binding)fd.Id.UserData), Kind.Value);
            if (target.Binding is { } caller)
                StoreBinding(caller, Kind.Value);
            else
            {
                var value = Temp(typeof(JsValue));
                il.Emit(OpCodes.Stloc, value);
                if (target.Vars is { } vars)
                {
                    LoadBinding(vars, checkTdz: false);
                    il.Emit(OpCodes.Ldstr, fd.Id.Name);
                    il.Emit(OpCodes.Ldloc, value);
                    il.Emit(OpCodes.Ldc_I4_0);
                    Call(nameof(Op.DynamicSet));
                }
                else
                {
                    EmitConstant(new GlobalSite(fd.Id.Name, strict));
                    LoadRealm();
                    il.Emit(OpCodes.Ldloc, value);
                    Call(nameof(Op.SetGlobal));
                }
                Free(value);
            }
        }
        if (clause is not null)
            ExitScope(clause);
    }

    static bool IsLoop(Statement s) => s is WhileStatement or DoWhileStatement or ForStatement or ForInStatement or ForOfStatement;

    void EmitVariableDeclaration(VariableDeclaration vd)
    {
        foreach (var d in vd.Declarations)
        {
            if (d.Id is not Identifier id)
            {
                var value = Temp(typeof(JsValue));
                EmitValue(d.Init);
                il.Emit(OpCodes.Stloc, value);
                EmitPattern(d.Id, value, vd.Kind == VariableDeclarationKind.Var ? PatternMode.Var : PatternMode.Lexical);
                Free(value);
                continue;
            }
            var b = id.UserData as Binding;
            if (d.Init is null)
            {
                if (vd.Kind == VariableDeclarationKind.Var)
                    continue;
                // `let x;` initializes x to undefined.
                if (b is null)
                {
                    LoadRealm();
                    il.Emit(OpCodes.Ldstr, id.Name);
                    Undefined();
                    Call(nameof(Op.InitGlobalLexical));
                }
                else
                {
                    Undefined();
                    StoreBinding(b, Kind.Value);
                }
                continue;
            }
            if (vd.Kind == VariableDeclarationKind.Var && DynamicChain(b) is not null)
            {
                // A var's initializer stores through any with object or eval vars that have the name.
                var init = d.Init;
                EmitAssignTo(id, () => { EmitNamed(init, id.Name); return Kind.Value; }, false);
                continue;
            }
            if (b is null)
            {
                if (vd.Kind == VariableDeclarationKind.Var)
                {
                    var site = new GlobalSite(id.Name, strict);
                    EmitNamed(d.Init, id.Name);
                    il.Emit(OpCodes.Stloc, storeTemp);
                    EmitConstant(site);
                    LoadRealm();
                    il.Emit(OpCodes.Ldloc, storeTemp);
                    Call(nameof(Op.SetGlobal));
                }
                else
                {
                    EmitNamed(d.Init, id.Name);
                    il.Emit(OpCodes.Stloc, storeTemp);
                    LoadRealm();
                    il.Emit(OpCodes.Ldstr, id.Name);
                    il.Emit(OpCodes.Ldloc, storeTemp);
                    Call(nameof(Op.InitGlobalLexical));
                }
                continue;
            }
            if (b.IsNumber)
            {
                EmitNumber(d.Init);
                StoreBinding(b, Kind.Number);
            }
            else
            {
                EmitNamed(d.Init, id.Name);
                StoreBinding(b, Kind.Value);
            }
        }
    }

    void EmitFor(ForStatement fs)
    {
        var loopScope = fs.UserData as Scope;
        var set = PushLabels(true);
        EnterScope(loopScope);
        if (fs.Init is VariableDeclaration vd)
            EmitVariableDeclaration(vd);
        else if (fs.Init is Expression init)
            EmitDiscard(init);
        if (loopScope is { PerIteration: true })
            CopyEnvironment(loopScope);
        var top = il.DefineLabel();
        il.MarkLabel(top);
        InterruptCheck(fs);
        if (fs.Test is not null)
            EmitBranch(fs.Test, set.Break.Label, false);
        EmitStatement(fs.Body);
        il.MarkLabel(set.Continue.Label);
        if (loopScope is { PerIteration: true })
            CopyEnvironment(loopScope);
        if (fs.Update is not null)
            EmitDiscard(fs.Update);
        il.Emit(OpCodes.Br, top);
        ExitScope(loopScope);
        PopLabels(set);
    }

    /// <summary>CreatePerIterationEnvironment: closures made in one iteration keep that iteration's bindings.</summary>
    void CopyEnvironment(Scope s)
    {
        il.Emit(OpCodes.Ldloc, s.EnvironmentLocal);
        il.Emit(OpCodes.Callvirt, typeof(Array).GetMethod(nameof(Array.Clone)));
        il.Emit(OpCodes.Castclass, typeof(JsValue[]));
        il.Emit(OpCodes.Stloc, s.EnvironmentLocal);
    }

    void EmitForIn(ForInStatement fi)
    {
        var loopScope = fi.UserData as Scope;
        var set = PushLabels(true);
        var iterator = Temp(typeof(Op.ForInIterator));
        if (fi.Left is VariableDeclaration { Kind: VariableDeclarationKind.Var, Declarations: [{ Init: not null }] } initialized)
            EmitVariableDeclaration(initialized);
        EnterScope(loopScope);
        EmitValue(fi.Right);
        Call(nameof(Op.ForInStart));
        il.Emit(OpCodes.Stloc, iterator);
        ExitScope(loopScope);
        var key = Temp(typeof(JsValue));
        il.MarkLabel(set.Continue.Label);
        InterruptCheck(fi);
        il.Emit(OpCodes.Ldloc, iterator);
        il.Emit(OpCodes.Ldloca, key);
        il.Emit(OpCodes.Callvirt, typeof(Op.ForInIterator).GetMethod(nameof(Op.ForInIterator.Next)));
        il.Emit(OpCodes.Brfalse, set.Break.Label);
        EnterScope(loopScope);
        EmitLoopTarget(fi.Left, key);
        EmitStatement(fi.Body);
        ExitScope(loopScope);
        il.Emit(OpCodes.Br, set.Continue.Label);
        PopLabels(set);
        Free(key);
        Free(iterator);
    }

    /// <summary>Assigns a <c>for-in</c>/<c>for-of</c> value to the loop's declaration or target.</summary>
    void EmitLoopTarget(Node left, LocalBuilder value)
    {
        switch (left)
        {
            case VariableDeclaration { Declarations: [{ Id: not Identifier } pd] } pvd:
                EmitPattern(pd.Id, value, pvd.Kind == VariableDeclarationKind.Var ? PatternMode.Var : PatternMode.Lexical);
                break;
            case ObjectPattern or ArrayPattern:
                EmitPattern(left, value, PatternMode.Assign);
                break;
            case VariableDeclaration vd:
            {
                var id = (Identifier)vd.Declarations[0].Id;
                if (vd.Kind == VariableDeclarationKind.Var && DynamicChain(id.UserData as Binding) is not null)
                    EmitAssignTo(id, () => { il.Emit(OpCodes.Ldloc, value); return Kind.Value; }, false);
                else if (id.UserData is Binding b)
                {
                    il.Emit(OpCodes.Ldloc, value);
                    StoreBinding(b, Kind.Value);
                }
                else if (vd.Kind == VariableDeclarationKind.Var)
                {
                    EmitConstant(new GlobalSite(id.Name, strict));
                    LoadRealm();
                    il.Emit(OpCodes.Ldloc, value);
                    Call(nameof(Op.SetGlobal));
                }
                else
                {
                    LoadRealm();
                    il.Emit(OpCodes.Ldstr, id.Name);
                    il.Emit(OpCodes.Ldloc, value);
                    Call(nameof(Op.InitGlobalLexical));
                }
                break;
            }
            default:
                EmitAssignTo((Expression)left, () => { il.Emit(OpCodes.Ldloc, value); return Kind.Value; }, false);
                break;
        }
    }

    void EmitForOf(ForOfStatement fo)
    {
        if (fo.Await)
        {
            EmitForAwait(fo);
            return;
        }
        var loopScope = fo.UserData as Scope;
        var set = PushLabels(true);
        var iterator = DeclareLocal(typeof(Op.ForOfIterator));
        EnterScope(loopScope);
        EmitValue(fo.Right);
        LoadRealm();
        Call(nameof(Op.ForOfStart));
        il.Emit(OpCodes.Stloc, iterator);
        ExitScope(loopScope);
        var value = DeclareLocal(typeof(JsValue));
        // The continue target sits inside the iterator's region (no close) but outside the body's try.
        il.MarkLabel(set.Continue.Label);
        InterruptCheck(fo);
        il.Emit(OpCodes.Ldloc, iterator);
        il.Emit(OpCodes.Ldloca, value);
        Call(nameof(Op.ForOfNext));
        il.Emit(OpCodes.Brfalse, set.Break.Label);
        var region = new IteratorRegion { Iterator = iterator, TryDepth = tryDepth };
        regions.Add(region);
        set.Continue.ContextDepth = regions.Count;
        var protectedBody = BeginTry();
        EnterScope(loopScope);
        EmitLoopTarget(fo.Left, value);
        EmitStatement(fo.Body);
        ExitScope(loopScope);
        il.Emit(OpCodes.Leave, set.Continue.Label);
        EndTryBody(protectedBody);
        regions.Remove(region);
        il.BeginCatchBlock(typeof(Exception));
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldloc, iterator);
        Call(nameof(Op.ForOfCloseAfterThrow));
        il.Emit(OpCodes.Rethrow);
        il.EndExceptionBlock();
        PopLabels(set);
    }

    /// <summary><c>for await (… of …)</c> (ECMA-262 §14.7.5.7): each step awaits <c>next()</c>'s result; leaving early
    /// awaits <c>return()</c>'s, and a throw from the body awaits it too but keeps the error.</summary>
    void EmitForAwait(ForOfStatement fo)
    {
        var loopScope = fo.UserData as Scope;
        var set = PushLabels(true);
        var iterator = DeclareLocal(typeof(IteratorBuiltins.Record));
        EnterScope(loopScope);
        EmitValue(fo.Right);
        LoadRealm();
        Call(nameof(Op.GetAsyncIterator));
        il.Emit(OpCodes.Stloc, iterator);
        ExitScope(loopScope);
        var value = DeclareLocal(typeof(JsValue));
        var error = DeclareLocal(typeof(Exception));
        var thrown = il.DefineLabel();
        il.MarkLabel(set.Continue.Label);
        InterruptCheck(fo);
        il.Emit(OpCodes.Ldloc, iterator);
        Call(nameof(Op.AsyncIteratorNext));
        EmitAwait();
        il.Emit(OpCodes.Stloc, value);
        il.Emit(OpCodes.Ldloc, iterator);
        il.Emit(OpCodes.Ldloc, value);
        Call(nameof(Op.AsyncIteratorDone));
        il.Emit(OpCodes.Brtrue, set.Break.Label);
        il.Emit(OpCodes.Ldloc, value);
        Call(nameof(Op.IteratorResultValue));
        il.Emit(OpCodes.Stloc, value);
        var region = new AsyncIteratorRegion { Iterator = iterator, TryDepth = tryDepth };
        regions.Add(region);
        set.Continue.ContextDepth = regions.Count;
        var protectedBody = BeginTry();
        EnterScope(loopScope);
        EmitLoopTarget(fo.Left, value);
        EmitStatement(fo.Body);
        ExitScope(loopScope);
        il.Emit(OpCodes.Leave, set.Continue.Label);
        EndTryBody(protectedBody);
        regions.Remove(region);
        il.BeginCatchBlock(typeof(Exception));
        il.Emit(OpCodes.Stloc, error);
        il.Emit(OpCodes.Leave, thrown);
        il.EndExceptionBlock();
        il.MarkLabel(thrown);
        // AsyncIteratorClose with a throw completion: return()'s own failures, sync or awaited, give way to the error.
        var rethrow = il.DefineLabel();
        il.Emit(OpCodes.Ldloc, error);
        LoadRealm();
        Call(nameof(Op.CatchValue));
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldloc, iterator);
        Call(nameof(Op.AsyncIteratorReturnAfterThrow));
        il.Emit(OpCodes.Stloc, value);
        il.Emit(OpCodes.Ldloc, value);
        il.Emit(OpCodes.Ldfld, R.O);
        il.Emit(OpCodes.Ldsfld, typeof(Tag).GetField(nameof(Tag.Hole)));
        il.Emit(OpCodes.Beq, rethrow);
        var swallow = BeginTry();
        il.Emit(OpCodes.Ldloc, value);
        EmitAwait();
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Leave, rethrow);
        EndTryBody(swallow);
        il.BeginCatchBlock(typeof(Exception));
        LoadRealm();
        Call(nameof(Op.CatchValue));
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Leave, rethrow);
        il.EndExceptionBlock();
        il.MarkLabel(rethrow);
        il.Emit(OpCodes.Ldloc, error);
        Call(nameof(Op.Rethrow));
        PopLabels(set);
    }

    /// <summary>Closes a <c>for await</c> iterator left by <c>break</c>, <c>continue</c> or <c>return</c>: awaits
    /// <c>return()</c>'s result, which must be an object.</summary>
    void EmitAsyncIteratorClose(LocalBuilder iterator)
    {
        var none = il.DefineLabel();
        var done = il.DefineLabel();
        il.Emit(OpCodes.Ldloc, iterator);
        Call(nameof(Op.AsyncIteratorReturn));
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldfld, R.O);
        il.Emit(OpCodes.Ldsfld, typeof(Tag).GetField(nameof(Tag.Hole)));
        il.Emit(OpCodes.Beq, none);
        EmitAwait();
        Call(nameof(Op.AsyncIteratorReturnResult));
        il.Emit(OpCodes.Br, done);
        il.MarkLabel(none);
        il.Emit(OpCodes.Pop);
        il.MarkLabel(done);
    }

    void EmitTry(TryStatement ts)
    {
        LabelSet set = pendingLabels is not null ? PushLabels(false) : null;
        if (ts.Finalizer is null)
            EmitTryCatch(ts);
        else
        {
            // finally lowered by hand: the protected part's exits go through the finally code, then on to where they
            // were going (a return, break or continue in the finally code overrides them, as in JavaScript).
            var region = new FinallyRegion { Finally = il.DefineLabel(), Exit = DeclareLocal(typeof(int)), TryDepth = tryDepth };
            var exception = DeclareLocal(typeof(Exception));
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Stloc, region.Exit);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Stloc, exception);
            regions.Add(region);
            var protectedPart = BeginTry();
            if (ts.Handler is not null)
                EmitTryCatch(ts);
            else
                EmitStatement(ts.Block);
            il.Emit(OpCodes.Leave, region.Finally);
            EndTryBody(protectedPart);
            regions.Remove(region);
            il.BeginCatchBlock(typeof(Exception));
            il.Emit(OpCodes.Ldloc, codeLocal);
            Call(nameof(Op.EnterFinally));
            il.Emit(OpCodes.Stloc, exception);
            il.Emit(OpCodes.Leave, region.Finally);
            il.EndExceptionBlock();
            il.MarkLabel(region.Finally);
            // A finally block's normal completion does not replace the try's (ECMA-262 §14.15.3).
            LocalBuilder completion = null;
            if (TracksCompletion)
            {
                completion = Temp(typeof(JsValue));
                il.Emit(OpCodes.Ldloc, returnLocal);
                il.Emit(OpCodes.Stloc, completion);
            }
            EmitStatement(ts.Finalizer);
            if (completion is not null)
            {
                il.Emit(OpCodes.Ldloc, completion);
                il.Emit(OpCodes.Stloc, returnLocal);
                Free(completion);
            }
            var noThrow = il.DefineLabel();
            il.Emit(OpCodes.Ldloc, exception);
            il.Emit(OpCodes.Brfalse, noThrow);
            il.Emit(OpCodes.Ldloc, exception);
            Call(nameof(Op.Rethrow));
            il.MarkLabel(noThrow);
            for (int k = 0; k < region.Exits.Count; k++)
            {
                var next = il.DefineLabel();
                il.Emit(OpCodes.Ldloc, region.Exit);
                il.Emit(OpCodes.Ldc_I4, k + 1);
                il.Emit(OpCodes.Bne_Un, next);
                Jump(region.Exits[k]);
                il.MarkLabel(next);
            }
        }
        if (set is not null)
            PopLabels(set);
    }

    void EmitTryCatch(TryStatement ts)
    {
        var end = il.DefineLabel();
        var block = BeginTry();
        EmitStatement(ts.Block);
        il.Emit(OpCodes.Leave, end);
        EndTryBody(block);
        il.BeginCatchBlock(typeof(Exception));
        LoadRealm();
        il.Emit(OpCodes.Ldloc, codeLocal);
        Call(nameof(Op.Catch));
        var cc = ts.Handler;
        if (bodyMode)
        {
            // A handler cannot be resumed into: the catch block runs after it, as code a suspension may sit in.
            var caught = DeclareLocal(typeof(JsValue));
            var handler = il.DefineLabel();
            il.Emit(OpCodes.Stloc, caught);
            il.Emit(OpCodes.Leave, handler);
            il.EndExceptionBlock();
            il.MarkLabel(handler);
            il.Emit(OpCodes.Ldloc, caught);
            EmitCatchBody(cc);
            il.MarkLabel(end);
            return;
        }
        tryDepth++;
        EmitCatchBody(cc);
        il.Emit(OpCodes.Leave, end);
        tryDepth--;
        il.EndExceptionBlock();
        il.MarkLabel(end);
    }

    /// <summary>The catch clause with the thrown value on the stack: its parameter bound, then its block.</summary>
    void EmitCatchBody(CatchClause cc)
    {
        var cs = cc.UserData as Scope;
        EnterScope(cs);
        if (cc.Param is Identifier pid)
            StoreBinding((Binding)pid.UserData, Kind.Value);
        else if (cc.Param is not null)
        {
            var thrown = Temp(typeof(JsValue));
            il.Emit(OpCodes.Stloc, thrown);
            EmitPattern(cc.Param, thrown, PatternMode.Binding);
            Free(thrown);
        }
        else
            il.Emit(OpCodes.Pop);
        EmitStatement(cc.Body);
        ExitScope(cs);
    }

    void EmitSwitch(SwitchStatement sw)
    {
        var set = PushLabels(false);
        set.Names.Add("<switch>");
        // switch (typeof x) with string cases: the typeof as a number, each case a number compared (JS6).
        bool byTypeTag = TypeOfArgument(sw.Discriminant) is not null && sw.Cases.All(c => c.Test is null || TypeTagOf(c.Test) is not null);
        var discriminant = DeclareLocal(byTypeTag ? typeof(int) : typeof(JsValue));
        if (byTypeTag)
        {
            EmitTypeOfOperand(TypeOfArgument(sw.Discriminant));
            Call(nameof(Op.TypeTag));
        }
        else
            EmitValue(sw.Discriminant);
        il.Emit(OpCodes.Stloc, discriminant);
        var switchScope = sw.UserData as Scope;
        EnterScope(switchScope);
        var bodies = new Label[sw.Cases.Count];
        int defaultIndex = -1;
        for (int i = 0; i < sw.Cases.Count; i++)
        {
            bodies[i] = il.DefineLabel();
            var c = sw.Cases[i];
            if (c.Test is null)
            {
                defaultIndex = i;
                continue;
            }
            if (byTypeTag)
            {
                il.Emit(OpCodes.Ldloc, discriminant);
                il.Emit(OpCodes.Ldc_I4, TypeTagOf(c.Test).Value);
                il.Emit(OpCodes.Beq, bodies[i]);
                continue;
            }
            if (NeedsSpill(c.Test))
            {
                var test = Temp(typeof(JsValue));
                EmitValue(c.Test);
                il.Emit(OpCodes.Stloc, test);
                il.Emit(OpCodes.Ldloc, discriminant);
                il.Emit(OpCodes.Ldloc, test);
                Free(test);
            }
            else
            {
                il.Emit(OpCodes.Ldloc, discriminant);
                EmitValue(c.Test);
            }
            Call(nameof(Op.StrictEquals));
            il.Emit(OpCodes.Brtrue, bodies[i]);
        }
        il.Emit(OpCodes.Br, defaultIndex >= 0 ? bodies[defaultIndex] : set.Break.Label);
        for (int i = 0; i < sw.Cases.Count; i++)
        {
            il.MarkLabel(bodies[i]);
            EmitStatements(sw.Cases[i].Consequent);
        }
        ExitScope(switchScope);
        PopLabels(set);
    }
}
