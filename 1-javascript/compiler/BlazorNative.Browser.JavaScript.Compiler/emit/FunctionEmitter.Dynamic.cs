using System.Reflection.Emit;
using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>Names resolved at run time (Browser-Plan JS7): the objects of <c>with</c> statements and a sloppy direct
/// eval's vars are looked in, innermost first, before the binding the analysis found (or the global).</summary>
sealed partial class FunctionEmitter
{
    /// <summary>The holders an identifier bound to <paramref name="target"/> (null: a global) is looked up in first: the
    /// <c>with</c> objects and eval-vars objects between here and the binding's scope; null when there are none.</summary>
    List<Binding> DynamicChain(Binding target)
    {
        if (!unit.HasDynamicScopes || target is { Kind: BindingKind.This or BindingKind.NewTarget or BindingKind.PrivateName })
            return null;
        List<Binding> chain = null;
        for (var s = scope; s is not null && (target is null || s != target.Scope); s = s.Parent)
        {
            if (s.Kind == ScopeKind.With)
                (chain ??= []).Add(s.Find(Analyzer.WithBinding));
            else if (s.Kind == ScopeKind.Function && s.Find(Analyzer.EvalVarsBinding) is { } vars)
                (chain ??= []).Add(vars);
        }
        return chain;
    }

    /// <summary>Finds which holder of <paramref name="chain"/> has <paramref name="name"/>: the holder, or a hole for none.</summary>
    LocalBuilder EmitResolveHolder(List<Binding> chain, string name)
    {
        var holder = Temp(typeof(JsValue));
        var found = il.DefineLabel();
        il.Emit(OpCodes.Ldsfld, R.Hole);
        il.Emit(OpCodes.Stloc, holder);
        foreach (var h in chain)
        {
            var next = il.DefineLabel();
            LoadBinding(h, checkTdz: false);
            il.Emit(OpCodes.Ldstr, name);
            Call(nameof(Op.DynamicHas));
            il.Emit(OpCodes.Brfalse, next);
            LoadBinding(h, checkTdz: false);
            il.Emit(OpCodes.Stloc, holder);
            il.Emit(OpCodes.Br, found);
            il.MarkLabel(next);
        }
        il.MarkLabel(found);
        return holder;
    }

    /// <summary>Branches to <paramref name="isStatic"/> when <paramref name="holder"/> is the hole (no holder has the name).</summary>
    void EmitBranchIfStatic(LocalBuilder holder, Label isStatic)
    {
        il.Emit(OpCodes.Ldloc, holder);
        il.Emit(OpCodes.Ldfld, R.O);
        il.Emit(OpCodes.Ldsfld, typeof(Tag).GetField(nameof(Tag.Hole)));
        il.Emit(OpCodes.Beq, isStatic);
    }

    /// <summary><c>with (o) body</c>: the body's scope holds ToObject(o) in its hidden binding.</summary>
    void EmitWith(WithStatement ws)
    {
        var withScope = (Scope)ws.UserData;
        EmitValue(ws.Object);
        Call(nameof(Op.WithObject));
        var value = Temp(typeof(JsValue));
        il.Emit(OpCodes.Stloc, value);
        EnterScope(withScope);
        il.Emit(OpCodes.Ldloc, value);
        StoreBinding(withScope.Find(Analyzer.WithBinding), Kind.Value);
        Free(value);
        EmitStatement(ws.Body);
        ExitScope(withScope);
    }

    /// <summary>
    /// Direct eval code: a sloppy one first declares its vars and functions where they belong (deletable globals, its
    /// caller's eval-vars object, or the caller's existing bindings), then runs its statements keeping the completion value.
    /// </summary>
    void EmitEvalBody(Script script)
    {
        if (info.EvalDeclarations is { } declarations)
        {
            if (declarations.Globals.Count > 0)
            {
                var functions = declarations.Functions.Select(f => f.Id.Name).Where(declarations.Globals.Contains).ToList();
                LoadRealm();
                EmitStringArray(declarations.Globals.Where(n => !functions.Contains(n)).ToList());
                EmitStringArray(functions);
                Call(nameof(Op.EvalDeclareGlobals));
            }
            foreach (var (vars, name) in declarations.Dynamic)
            {
                LoadBinding(vars, checkTdz: false);
                LoadRealm();
                Call(nameof(Op.EnsureEvalVars));
                il.Emit(OpCodes.Dup);
                StoreBinding(vars, Kind.Value);
                il.Emit(OpCodes.Ldstr, name);
                Call(nameof(Op.EvalDeclareVar));
            }
            foreach (var fd in declarations.Functions)
            {
                var child = (FunctionInfo)fd.UserData;
                EmitClosure(child, new JsValue(fd.Id.Name));
                if (fd.Id.UserData is Binding b && DynamicChain(b) is null)
                    StoreBinding(b, Kind.Value);
                else
                {
                    var closure = Temp(typeof(JsValue));
                    il.Emit(OpCodes.Stloc, closure);
                    EmitAssignTo(fd.Id, () => { il.Emit(OpCodes.Ldloc, closure); return Kind.Value; }, false);
                    Free(closure);
                }
            }
        }
        EmitStatements(script.Body);
    }
}
