using System.Reflection.Emit;
using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// Generators and async functions as state machines (Browser-Plan §4.1, step 4). A suspending function has two methods:
/// the one its calls reach binds the parameters (into environments) and starts the runtime's driver; the body method
/// runs the statements and returns at each <c>yield</c> or <c>await</c>, numbered from 1. Suspending saves every IL
/// local into the <see cref="GeneratorObject"/>; resuming restores them and branches back, entering each enclosing
/// <c>try</c> at its first instruction (IL allows no other entry), where a second dispatch continues inward.
/// A suspension needs an empty IL stack, so an expression holding one evaluates its earlier operands into locals first
/// (the same spill lets an array pattern's <c>try</c> sit inside an expression).
/// </summary>
sealed partial class FunctionEmitter
{
    /// <summary>This emitter writes a suspending function's body method: argument 3 is its <see cref="GeneratorObject"/>.</summary>
    readonly bool bodyMode;
    /// <summary>This body is a runtime-async method: an <c>await</c> is the runtime's suspension, nothing is saved here.</summary>
    readonly bool runtimeAsync;
    readonly List<LocalBuilder> allLocals = [];
    LocalBuilder suspendValue;
    Label saveLabel, resumeEntry;
    int suspendCount;
    readonly List<(int Point, Label Target)> rootPoints = [];
    readonly Stack<ResumableTry> resumableTrys = new();

    LocalBuilder DeclareLocal(Type t)
    {
        var local = il.DeclareLocal(t);
        allLocals.Add(local);
        return local;
    }

    // ---- try blocks a suspension point may sit in

    /// <summary>A <c>try</c> block of a body method: its first instruction, where a resume branches to and then to its
    /// own dispatch, and the points inside it.</summary>
    sealed class ResumableTry
    {
        public Label Entry, Dispatch;
        public readonly List<(int Point, Label Target)> Points = [];
    }

    /// <summary>Opens an IL try block; in a body method, a resume that targets a point inside goes on to its dispatch.</summary>
    ResumableTry BeginTry()
    {
        il.BeginExceptionBlock();
        tryDepth++;
        if (!bodyMode || runtimeAsync)
            return null;
        var t = new ResumableTry { Entry = il.DefineLabel(), Dispatch = il.DefineLabel() };
        il.MarkLabel(t.Entry);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldfld, R.GeneratorResuming);
        il.Emit(OpCodes.Brtrue, t.Dispatch);
        resumableTrys.Push(t);
        return t;
    }

    /// <summary>Ends the protected part of a try block (after its last <c>leave</c>): the block's resume dispatch.</summary>
    void EndTryBody(ResumableTry t)
    {
        tryDepth--;
        if (t is null)
            return;
        resumableTrys.Pop();
        il.MarkLabel(t.Dispatch);
        EmitDispatch(t.Points);
        var outer = resumableTrys.Count > 0 ? resumableTrys.Peek().Points : rootPoints;
        foreach (var (point, _) in t.Points)
            outer.Add((point, t.Entry));
    }

    /// <summary>Branches on the generator's state to the target of each point; any other state is a compiler bug.</summary>
    void EmitDispatch(List<(int Point, Label Target)> points)
    {
        if (points.Count > 0)
        {
            int min = points.Min(p => p.Point), max = points.Max(p => p.Point);
            var bad = il.DefineLabel();
            var table = new Label[max - min + 1];
            for (int i = 0; i < table.Length; i++)
                table[i] = bad;
            foreach (var (point, target) in points)
                table[point - min] = target;
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldfld, R.GeneratorState);
            il.Emit(OpCodes.Ldc_I4, min);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Switch, table);
            il.MarkLabel(bad);
        }
        il.Emit(OpCodes.Ldstr, "generator resumed at an unknown point");
        il.Emit(OpCodes.Newobj, typeof(InvalidOperationException).GetConstructor([typeof(string)]));
        il.Emit(OpCodes.Throw);
    }

    // ---- suspension points

    /// <summary>Suspends with the value on the stack (the stack otherwise empty); at the resume the stack is empty.</summary>
    void EmitSuspend(int kind)
    {
        if (!bodyMode)
            throw new InvalidOperationException("suspension outside a body method");
        int point = ++suspendCount;
        il.Emit(OpCodes.Stloc, suspendValue);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldc_I4, point);
        il.Emit(OpCodes.Stfld, R.GeneratorState);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldc_I4, kind);
        il.Emit(OpCodes.Stfld, R.GeneratorSuspendKind);
        il.Emit(tryDepth > 0 ? OpCodes.Leave : OpCodes.Br, saveLabel);
        var resume = il.DefineLabel();
        il.MarkLabel(resume);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stfld, R.GeneratorResuming);
        (resumableTrys.Count > 0 ? resumableTrys.Peek().Points : rootPoints).Add((point, resume));
    }

    /// <summary><c>await</c> of the value on the stack: the fulfilled value, or the rejection thrown here.</summary>
    void EmitAwait()
    {
        if (runtimeAsync)
        {
            // Await: the awaiter is never complete, so the body always suspends and resumes from a promise job.
            var awaiter = Temp(typeof(JsAwaiter));
            il.Emit(OpCodes.Ldarg_3);
            Call(nameof(Op.AwaitValue));
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Stloc, awaiter);
            il.Emit(OpCodes.Call, R.UnsafeAwaitAwaiter);
            il.Emit(OpCodes.Ldloc, awaiter);
            il.Emit(OpCodes.Callvirt, R.AwaiterResult);
            Free(awaiter);
            return;
        }
        EmitSuspend(GeneratorObject.SuspendAwait);
        il.Emit(OpCodes.Ldarg_3);
        Call(nameof(Op.ResumeValue));
    }

    /// <summary><c>yield</c> of the value on the stack: what <c>next</c> sends; <c>throw</c> throws here and
    /// <c>return</c> returns from here, through the <c>finally</c> blocks around (an async generator awaits it first).</summary>
    void EmitYield()
    {
        if (info.IsAsync)
            EmitAwait();
        EmitSuspend(GeneratorObject.SuspendYield);
        var normal = il.DefineLabel();
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldfld, R.GeneratorMode);
        il.Emit(OpCodes.Ldc_I4, GeneratorObject.ModeReturn);
        il.Emit(OpCodes.Bne_Un, normal);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldfld, R.GeneratorSent);
        if (info.IsAsync)
            EmitAwait();
        il.Emit(OpCodes.Stloc, returnLocal);
        Jump(ReturnTarget);
        il.MarkLabel(normal);
        il.Emit(OpCodes.Ldarg_3);
        Call(nameof(Op.ResumeValue));
    }

    /// <summary><c>yield* iterable</c> (ECMA-262 §15.5.5): the runtime's <see cref="Op.YieldStar"/> steps the inner
    /// iterator; each step yields, awaits, returns from the generator or ends with the expression's value.</summary>
    void EmitYieldStar(Expression argument)
    {
        var state = DeclareLocal(typeof(Op.YieldStar));
        EmitValue(argument);
        LoadRealm();
        il.Emit(info.IsAsync ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
        Call(nameof(Op.YieldStarStart));
        il.Emit(OpCodes.Stloc, state);
        var loop = il.DefineLabel();
        var end = il.DefineLabel();
        var yieldCase = il.DefineLabel();
        var doneCase = il.DefineLabel();
        var returnCase = il.DefineLabel();
        var awaitCase = il.DefineLabel();
        il.MarkLabel(loop);
        InterruptCheck(null);
        il.Emit(OpCodes.Ldloc, state);
        il.Emit(OpCodes.Ldarg_3);
        Call(nameof(Op.YieldStarStep));
        il.Emit(OpCodes.Switch, new[] { yieldCase, doneCase, returnCase, awaitCase });
        il.Emit(OpCodes.Br, doneCase);

        il.MarkLabel(yieldCase);
        il.Emit(OpCodes.Ldloc, state);
        il.Emit(OpCodes.Ldfld, R.YieldStarValue);
        EmitSuspend(info.IsAsync ? GeneratorObject.SuspendYield : GeneratorObject.SuspendYieldRaw);
        il.Emit(OpCodes.Ldloc, state);
        il.Emit(OpCodes.Ldarg_3);
        Call(nameof(Op.YieldStarReceive));
        il.Emit(OpCodes.Br, loop);

        il.MarkLabel(awaitCase);
        il.Emit(OpCodes.Ldloc, state);
        il.Emit(OpCodes.Ldfld, R.YieldStarValue);
        EmitSuspend(GeneratorObject.SuspendAwait);
        il.Emit(OpCodes.Ldloc, state);
        il.Emit(OpCodes.Ldarg_3);
        Call(nameof(Op.YieldStarAwaited));
        il.Emit(OpCodes.Br, loop);

        il.MarkLabel(returnCase);
        il.Emit(OpCodes.Ldloc, state);
        il.Emit(OpCodes.Ldfld, R.YieldStarValue);
        il.Emit(OpCodes.Stloc, returnLocal);
        Jump(ReturnTarget);

        il.MarkLabel(doneCase);
        il.Emit(OpCodes.Ldloc, state);
        il.Emit(OpCodes.Ldfld, R.YieldStarValue);
        il.MarkLabel(end);
    }

    // ---- the two methods

    /// <summary>The calling method's end: the parameters are bound, so the driver makes the generator (or the async
    /// function's promise, running the body to its first <c>await</c>) over the function scope's environment.</summary>
    void EmitStart()
    {
        il.Emit(OpCodes.Ldarg_0);
        if (info.Scope.HasEnvironment)
            il.Emit(OpCodes.Ldloc, info.Scope.EnvironmentLocal);
        else
            il.Emit(OpCodes.Ldnull);
        Call(info.IsGenerator ? info.IsAsync ? nameof(Op.StartAsyncGenerator) : nameof(Op.StartGenerator) : nameof(Op.StartAsync));
        il.Emit(OpCodes.Stloc, returnLocal);
    }

    /// <summary>The body method: a fresh start takes the function scope's environment from the generator; a resume
    /// restores the locals and dispatches. Returning marks the generator done.</summary>
    void EmitBody()
    {
        var fs = info.Scope;
        if (!runtimeAsync)
        {
            suspendValue = il.DeclareLocal(typeof(JsValue));
            saveLabel = il.DefineLabel();
            resumeEntry = il.DefineLabel();
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldfld, R.GeneratorState);
            il.Emit(OpCodes.Brtrue, resumeEntry);
        }
        if (fs.HasEnvironment)
        {
            fs.EnvironmentLocal = DeclareLocal(typeof(JsValue[]));
            il.Emit(OpCodes.Ldarg_3);
            if (runtimeAsync)
                Call(nameof(Op.AsyncEnvironment));
            else
                il.Emit(OpCodes.Ldfld, R.GeneratorEnv);
            il.Emit(OpCodes.Stloc, fs.EnvironmentLocal);
            if (fs.Parent is { } self && self.Function == info && self.HasEnvironment)
            {
                self.EnvironmentLocal = DeclareLocal(typeof(JsValue[]));
                il.Emit(OpCodes.Ldloc, fs.EnvironmentLocal);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ldelem, R.V);
                il.Emit(OpCodes.Ldfld, R.O);
                il.Emit(OpCodes.Castclass, typeof(JsValue[]));
                il.Emit(OpCodes.Stloc, self.EnvironmentLocal);
            }
        }
        scope = fs;
        if (info.Node is Module module)
            EmitStatements(module.Body);
        else if (((IFunction)info.Node).Body is FunctionBody body)
            EmitStatements(body.Body);
        else
        {
            EmitValue((Expression)((IFunction)info.Node).Body);
            il.Emit(OpCodes.Stloc, returnLocal);
        }
        il.MarkLabel(returnLabel);
        if (runtimeAsync)
        {
            il.Emit(OpCodes.Ldloc, returnLocal);
            il.Emit(OpCodes.Ret);
            return;
        }
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldc_I4_M1);
        il.Emit(OpCodes.Stfld, R.GeneratorState);
        il.Emit(OpCodes.Ldloc, returnLocal);
        il.Emit(OpCodes.Ret);
        EmitSaveAndRestore();
    }

    /// <summary>The save path every suspension leaves to, and the restore path a resume enters by.</summary>
    void EmitSaveAndRestore()
    {
        var saved = allLocals.Where(l => l != constantsLocal && l != realmLocal).ToList();
        var slots = new List<(LocalBuilder Local, int Array, int Index)>();
        int[] counts = new int[4];
        foreach (var local in saved)
        {
            int array = SpillArray(local.LocalType);
            slots.Add((local, array, counts[array]++));
        }
        il.MarkLabel(saveLabel);
        il.Emit(OpCodes.Ldarg_3);
        foreach (int c in counts)
            il.Emit(OpCodes.Ldc_I4, c);
        Call(nameof(Op.EnsureSpill));
        foreach (var (local, array, index) in slots)
        {
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldfld, R.SpillArrays[array]);
            il.Emit(OpCodes.Ldc_I4, index);
            il.Emit(OpCodes.Ldloc, local);
            switch (array)
            {
                case 0:
                    il.Emit(OpCodes.Stelem_Ref);
                    break;
                case 1:
                    il.Emit(OpCodes.Stelem, R.V);
                    break;
                case 2:
                    il.Emit(OpCodes.Stelem_R8);
                    break;
                default:
                    il.Emit(OpCodes.Conv_I8);
                    il.Emit(OpCodes.Stelem_I8);
                    break;
            }
        }
        il.Emit(OpCodes.Ldloc, suspendValue);
        il.Emit(OpCodes.Ret);

        il.MarkLabel(resumeEntry);
        foreach (var (local, array, index) in slots)
        {
            il.Emit(OpCodes.Ldarg_3);
            il.Emit(OpCodes.Ldfld, R.SpillArrays[array]);
            il.Emit(OpCodes.Ldc_I4, index);
            switch (array)
            {
                case 0:
                    il.Emit(OpCodes.Ldelem_Ref);
                    il.Emit(OpCodes.Call, R.UnsafeAs.MakeGenericMethod(local.LocalType));
                    break;
                case 1:
                    il.Emit(OpCodes.Ldelem, R.V);
                    break;
                case 2:
                    il.Emit(OpCodes.Ldelem_R8);
                    break;
                default:
                    il.Emit(OpCodes.Ldelem_I8);
                    il.Emit(OpCodes.Conv_I4);
                    break;
            }
            il.Emit(OpCodes.Stloc, local);
        }
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Stfld, R.GeneratorResuming);
        EmitDispatch(rootPoints);
    }

    /// <summary>Which spill array holds a local of <paramref name="t"/>: references, values, doubles, or 32-bit integers.</summary>
    static int SpillArray(Type t)
    {
        if (!t.IsValueType)
            return 0;
        if (t == typeof(JsValue))
            return 1;
        if (t == typeof(double))
            return 2;
        if (t == typeof(int) || t == typeof(bool) || t == typeof(uint))
            return 3;
        throw new NotSupportedException("a local of type " + t + " across a suspension");
    }

    // ---- operands spilled before a suspension point or a try block inside an expression

    /// <summary>Operands already evaluated into locals (an expression's earlier operands, before a later one suspends).</summary>
    Dictionary<Node, LocalBuilder> spilled;
    Dictionary<Node, bool> spillPoints;
    bool? functionHasSpillPoints;

    /// <summary>Whether evaluating <paramref name="n"/> (not counting nested functions) suspends or opens a try block.</summary>
    bool NeedsSpill(Node n)
    {
        functionHasSpillPoints ??= info.Node is not null && HasSpillPoint(info.Node, true);
        if (functionHasSpillPoints != true || n is null)
            return false;
        return ContainsSpillPoint(n, false);
    }

    bool ContainsSpillPoint(Node n, bool root)
    {
        spillPoints ??= [];
        if (spillPoints.TryGetValue(n, out bool known))
            return known;
        bool result = n switch
        {
            YieldExpression or AwaitExpression => true,
            ForOfStatement { Await: true } => true,
            AssignmentExpression { Left: ObjectPattern or ArrayPattern } ae when HasArrayPattern(ae.Left) => true,
            _ => false,
        };
        if (!result && (root || n is not (FunctionExpression or ArrowFunctionExpression or FunctionDeclaration)))
        {
            foreach (var c in n.ChildNodes)
            {
                if (c is FunctionExpression or ArrowFunctionExpression or FunctionDeclaration)
                    continue;
                if (ContainsSpillPoint(c, false))
                {
                    result = true;
                    break;
                }
            }
        }
        spillPoints[n] = result;
        return result;
    }

    /// <summary>The same test without the memo, for the one walk over a function most of which never needs it.</summary>
    static bool HasSpillPoint(Node n, bool root)
    {
        switch (n)
        {
            case YieldExpression or AwaitExpression or ForOfStatement { Await: true }:
                return true;
            case AssignmentExpression { Left: ObjectPattern or ArrayPattern } ae when HasArrayPattern(ae.Left):
                return true;
            case FunctionExpression or ArrowFunctionExpression or FunctionDeclaration when !root:
                return false;
        }
        foreach (var c in n.ChildNodes)
            if (HasSpillPoint(c, false))
                return true;
        return false;
    }

    static bool HasArrayPattern(Node n) => n switch
    {
        ArrayPattern => true,
        null => false,
        _ => n.ChildNodes.Any(HasArrayPattern),
    };

    /// <summary>The operands an expression evaluates in order and keeps on the IL stack while later ones run; empty for
    /// expressions that keep nothing there (short-circuits, conditionals, sequences) or that this does not cover.</summary>
    static IEnumerable<Node> StackOperands(Expression e)
    {
        switch (e)
        {
            case CallExpression { Callee: Super } sc:
                foreach (var a in sc.Arguments)
                    yield return a is SpreadElement s ? s.Argument : a;
                break;
            case CallExpression ce:
                if (ce.Callee is MemberExpression { Object: not Super } m)
                {
                    yield return m.Object;
                    if (m.Computed)
                        yield return m.Property;
                }
                else if (ce.Callee is not MemberExpression)
                    yield return ce.Callee;
                foreach (var a in ce.Arguments)
                    yield return a is SpreadElement s ? s.Argument : a;
                break;
            case NewExpression ne:
                yield return ne.Callee;
                foreach (var a in ne.Arguments)
                    yield return a is SpreadElement s ? s.Argument : a;
                break;
            case MemberExpression { Object: not Super, Optional: true }:
                break;
            case MemberExpression { Object: not Super } me:
                yield return me.Object;
                if (me.Computed)
                    yield return me.Property;
                break;
            case BinaryExpression be and not LogicalExpression:
                if (be.Left is not PrivateIdentifier)
                    yield return be.Left;
                yield return be.Right;
                break;
            case AssignmentExpression { Left: MemberExpression { Object: not Super } target } ae:
                yield return target.Object;
                if (target.Computed)
                    yield return target.Property;
                yield return ae.Right;
                break;
            case ArrayExpression ae:
                foreach (var el in ae.Elements)
                    if (el is not null)
                        yield return el is SpreadElement s ? s.Argument : el;
                break;
            case ObjectExpression oe:
                foreach (var p in oe.Properties)
                {
                    if (p is SpreadElement s)
                        yield return s.Argument;
                    else if (p is Property prop)
                    {
                        if (prop.Computed)
                            yield return prop.Key;
                        if (prop.Kind == PropertyKind.Init && !prop.Method)
                            yield return prop.Value;
                    }
                }
                break;
            case TemplateLiteral t:
                foreach (var x in t.Expressions)
                    yield return x;
                break;
            case TaggedTemplateExpression tt:
                if (tt.Tag is MemberExpression { Object: not Super } tm)
                {
                    yield return tm.Object;
                    if (tm.Computed)
                        yield return tm.Property;
                }
                else
                    yield return tt.Tag;
                foreach (var x in tt.Quasi.Expressions)
                    yield return x;
                break;
            case ImportExpression ie:
                yield return ie.Source;
                if (ie.Options is not null)
                    yield return ie.Options;
                break;
            case UnaryExpression { Operator: Acornima.Operator.Delete, Argument: MemberExpression { Object: not Super, Computed: true } dm }:
                yield return dm.Object;
                yield return dm.Property;
                break;
        }
    }

    /// <summary>Evaluates the operands of <paramref name="e"/> up to the last that suspends into locals, then emits it
    /// reading them from there; null when <paramref name="e"/> keeps nothing on the stack across one.</summary>
    Kind? TryEmitSpilled(Expression e)
    {
        var operands = StackOperands(e).ToList();
        int last = operands.FindLastIndex(NeedsSpill);
        // A literal, template or super call pushes its own state before its first operand; others only operands.
        bool carriesFromStart = e is ArrayExpression or ObjectExpression or TemplateLiteral or TaggedTemplateExpression or CallExpression { Callee: Super }
            or BinaryExpression { Left: PrivateIdentifier };
        if (last < (carriesFromStart ? 0 : 1))
            return null;
        spilled ??= [];
        var locals = new List<LocalBuilder>();
        for (int i = 0; i <= last; i++)
        {
            var t = Temp(typeof(JsValue));
            EmitValue((Expression)operands[i]);
            il.Emit(OpCodes.Stloc, t);
            spilled[operands[i]] = t;
            locals.Add(t);
        }
        spilling.Add(e);
        var kind = Emit(e);
        spilling.Remove(e);
        for (int i = 0; i <= last; i++)
        {
            spilled.Remove(operands[i]);
            Free(locals[i]);
        }
        return kind;
    }

    readonly HashSet<Node> spilling = [];
}
