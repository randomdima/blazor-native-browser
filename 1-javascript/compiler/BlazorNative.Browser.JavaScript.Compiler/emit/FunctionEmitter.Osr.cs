using System.Reflection.Emit;
using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// On-stack replacement (Tech-Debt J23): a tier-0 method whose loop keeps running leaves it for an entry method, an
/// optimised method of the same function whose IL starts at that loop's head. At the head of each loop it can leave, the
/// tier-0 method asks <see cref="Op.Tier0LoopEdge"/> for the loop's entry; once there is one it hands over the loop's
/// storage (the environments and the bindings' locals and arguments of the scopes around it), calls the entry with its
/// own arguments, and returns what it returns. The entry restores that storage and branches to the loop's head; the code
/// before the loop is never run there.
/// </summary>
/// <remarks>Both methods list the storage from the same scopes in the same order (<see cref="OsrStorage"/>), each with its
/// own locals, and hand a binding over as a <see cref="JsValue"/>, so a local that one emission types as a number and the
/// other not still meets. A loop has no entry where IL state that is not a binding is live at its head, or where a branch
/// into it would enter a protected region (<see cref="OsrBlocked"/>).</remarks>
sealed partial class FunctionEmitter
{
    /// <summary>For an entry method: the loop it starts at; null otherwise.</summary>
    readonly Node osrLoop;
    Label osrEntry, osrRestore;
    /// <summary>For an entry method: its storage at <see cref="osrLoop"/>'s head, once emitted there.</summary>
    List<OsrItem> osrItems;
    /// <summary>How many statements around the code being emitted keep state outside bindings across their body (a
    /// <c>for-in</c>'s enumerator, a <c>try</c>'s regions and a <c>finally</c>'s exit, a <c>for-of</c>'s iterator, a
    /// <c>with</c>'s object).</summary>
    int osrBlocked;

    /// <summary>One piece of a loop's storage: a scope's environment array, or a binding's local or argument.</summary>
    readonly record struct OsrItem(Scope Environment, Binding Binding, LocalBuilder Local, int Argument);

    /// <summary>Whether this function's loops may have entries: a function called more than once whose names are all
    /// resolved at compile time.</summary>
    bool OsrFunction => !info.IsSuspending && !info.HasDynamicScope && !unit.HasDynamicScopes && !info.IsEval && !unit.Options.IsEval
        && info.Kind is not (FunctionKind.Script or FunctionKind.Module);

    bool OsrBlocked => bodyMode || inlined is not null || osrBlocked > 0 || tryDepth > 0 || regions.Count > 0;

    /// <summary>The storage live at a loop's head: each enclosing scope of this function, innermost first, its
    /// environment and then its bindings that are not captured; null when an environment is not made yet.</summary>
    List<OsrItem> OsrStorage()
    {
        var items = new List<OsrItem>();
        for (var s = scope; s is not null && s.Function == info; s = s.Parent)
        {
            if (s.HasEnvironment)
            {
                if (s.EnvironmentLocal is null)
                    return null;
                items.Add(new OsrItem(s, null, s.EnvironmentLocal, -1));
            }
            foreach (var b in s.Bindings)
            {
                if (b.Captured || b.Kind is BindingKind.Import or BindingKind.SelfName || b.Name == Analyzer.EvalVarsBinding)
                    continue;
                items.Add(b.Argument >= 0 ? new OsrItem(null, b, null, b.Argument) : new OsrItem(null, b, LocalOf(b), -1));
                if (b.Accumulates)
                    items.Add(new OsrItem(null, null, AccumulatorLocalOf(b), -1));
            }
        }
        return items;
    }

    /// <summary>A loop's back edge in a tier-0 method: its heat, and its leaving for the loop's entry once there is one.
    /// In an entry method, <see cref="osrLoop"/>'s head is where the entry starts.</summary>
    void LoopHead(Statement loop)
    {
        if (osrLoop is not null && loop == osrLoop && osrItems is null)
        {
            osrEntry = il.DefineLabel();
            il.MarkLabel(osrEntry);
            osrItems = OsrStorage();
        }
        if (!info.Tier0)
            return;
        if (info.OsrLoops is null || loop is not (ForStatement or WhileStatement or DoWhileStatement) || OsrBlocked || OsrStorage() is not { } items)
        {
            EmitHeat(nameof(Op.Tier0BackEdge));
            return;
        }
        int index = info.OsrLoops.Count;
        info.OsrLoops.Add(loop);
        var entry = Temp(typeof(Delegate));
        var stay = il.DefineLabel();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, R.CodeOfFunction);
        il.Emit(OpCodes.Ldc_I4, index);
        Call(nameof(Op.Tier0LoopEdge));
        il.Emit(OpCodes.Stloc, entry);
        il.Emit(OpCodes.Ldloc, entry);
        il.Emit(OpCodes.Brfalse, stay);
        il.Emit(OpCodes.Ldloc, codeLocal);
        il.Emit(OpCodes.Ldc_I4, items.Count);
        il.Emit(OpCodes.Newarr, typeof(object));
        for (int i = 0; i < items.Count; i++)
        {
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldc_I4, i);
            var item = items[i];
            if (item.Environment is not null)
                il.Emit(OpCodes.Ldloc, item.Local);
            else
            {
                if (item.Argument >= 0)
                    il.Emit(OpCodes.Ldarg, item.Argument);
                else
                {
                    il.Emit(OpCodes.Ldloc, item.Local);
                    if (item.Local.LocalType == typeof(double))
                        il.Emit(OpCodes.Newobj, R.NumberValue);
                }
                il.Emit(OpCodes.Box, R.V);
            }
            il.Emit(OpCodes.Stelem_Ref);
        }
        il.Emit(OpCodes.Stfld, R.CodeOsrState);
        il.Emit(OpCodes.Ldloc, entry);
        var type = R.DelegateType(info.Code.Signature);
        il.Emit(OpCodes.Call, R.UnsafeAs(type));
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        if (info.Code.Signature == FunctionCode.ArraySignature)
            il.Emit(OpCodes.Ldarg_3);
        else
            for (int i = 0; i < info.Code.Signature; i++)
                il.Emit(OpCodes.Ldarg, 3 + i);
        il.Emit(OpCodes.Callvirt, type.GetMethod("Invoke"));
        il.Emit(OpCodes.Ret);
        il.MarkLabel(stay);
        Free(entry);
    }

    /// <summary>An entry method's start, after the locals every method sets: on to the restoring code at its end.</summary>
    void BeginOsrEntry()
    {
        osrRestore = il.DefineLabel();
        il.Emit(OpCodes.Br, osrRestore);
    }

    /// <summary>An entry method's end: the storage handed over put in its own locals, then the loop's head.</summary>
    void EndOsrEntry()
    {
        if (osrItems is null)
            throw new InvalidOperationException("the entry's loop was not emitted");
        il.MarkLabel(osrRestore);
        var state = DeclareLocal(typeof(object[]));
        il.Emit(OpCodes.Ldloc, codeLocal);
        Call(nameof(Op.TakeOsrState));
        il.Emit(OpCodes.Stloc, state);
        for (int i = 0; i < osrItems.Count; i++)
        {
            var item = osrItems[i];
            il.Emit(OpCodes.Ldloc, state);
            il.Emit(OpCodes.Ldc_I4, i);
            il.Emit(OpCodes.Ldelem_Ref);
            if (item.Environment is not null)
            {
                il.Emit(OpCodes.Castclass, typeof(JsValue[]));
                il.Emit(OpCodes.Stloc, item.Local);
                continue;
            }
            il.Emit(OpCodes.Unbox_Any, R.V);
            if (item.Argument >= 0)
                il.Emit(OpCodes.Starg, item.Argument);
            else
            {
                if (item.Local.LocalType == typeof(double))
                    Call(nameof(Op.ToNumber));
                il.Emit(OpCodes.Stloc, item.Local);
            }
        }
        if (thisObject is not null)
        {
            LoadBinding(info.This, checkTdz: false);
            Call(nameof(Op.ObjectOf));
            il.Emit(OpCodes.Stloc, thisObject);
        }
        il.Emit(OpCodes.Br, osrEntry);
    }
}
