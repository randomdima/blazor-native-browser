using System.Reflection.Emit;
using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>Destructuring: binding patterns in declarations, parameters, <c>catch</c> and loop heads, and assignment
/// patterns (ECMA-262 §8.6.2 BindingInitialization, §13.15.5 DestructuringAssignmentEvaluation).</summary>
sealed partial class FunctionEmitter
{
    /// <summary>How a pattern's identifiers receive their values.</summary>
    enum PatternMode
    {
        /// <summary>An assignment pattern: targets are references, evaluated before their values are read.</summary>
        Assign,
        /// <summary>A <c>var</c> declaration: an existing binding, or a global object property.</summary>
        Var,
        /// <summary>A <c>let</c> or <c>const</c> declaration: the binding (or global lexical) initialized.</summary>
        Lexical,
        /// <summary>A parameter or <c>catch</c> parameter: always a binding of this function.</summary>
        Binding,
    }

    static bool IsPattern(Node n) => n is ObjectPattern or ArrayPattern;

    /// <summary>Gives <paramref name="target"/> (an identifier, member or pattern) the value in <paramref name="value"/>.</summary>
    void EmitPattern(Node target, LocalBuilder value, PatternMode mode)
    {
        switch (target)
        {
            case ObjectPattern op:
                EmitObjectPattern(op, value, mode);
                return;
            case ArrayPattern ap:
                EmitArrayPattern(ap, value, mode);
                return;
            case Identifier id:
                il.Emit(OpCodes.Ldloc, value);
                StoreIdentifier(id, mode);
                return;
            case AssignmentPattern def:
                EmitPatternElement(def, () => il.Emit(OpCodes.Ldloc, value), mode);
                return;
            default:
                EmitAssignTo((Expression)target, () => { il.Emit(OpCodes.Ldloc, value); return Kind.Value; }, false);
                return;
        }
    }

    /// <summary>Stores the value on the stack into an identifier target.</summary>
    void StoreIdentifier(Identifier id, PatternMode mode)
    {
        if (mode is PatternMode.Assign or PatternMode.Var && DynamicChain(id.UserData as Binding) is not null)
        {
            var value = Temp(typeof(JsValue));
            il.Emit(OpCodes.Stloc, value);
            var r = EvaluateReference(id);
            il.Emit(OpCodes.Ldloc, value);
            WriteReference(r, Kind.Value);
            FreeReference(r);
            Free(value);
            return;
        }
        if (id.UserData is Binding b)
        {
            if (mode == PatternMode.Assign)
                AssignBinding(b, Kind.Value);
            else
                StoreBinding(b, Kind.Value);
            return;
        }
        il.Emit(OpCodes.Stloc, storeTemp);
        if (mode == PatternMode.Lexical)
        {
            LoadRealm();
            il.Emit(OpCodes.Ldstr, id.Name);
            il.Emit(OpCodes.Ldloc, storeTemp);
            Call(nameof(Op.InitGlobalLexical));
            return;
        }
        EmitConstant(new GlobalSite(id.Name, strict));
        LoadRealm();
        il.Emit(OpCodes.Ldloc, storeTemp);
        Call(nameof(Op.SetGlobal));
    }

    /// <summary>One element of a pattern: an assignment target's reference first, then the value <paramref name="load"/>
    /// pushes, its default if undefined (named after an identifier target), then the store or the nested pattern.</summary>
    void EmitPatternElement(Node element, Action load, PatternMode mode)
    {
        Node target = element;
        Expression initializer = null;
        if (element is AssignmentPattern ap)
        {
            target = ap.Left;
            initializer = ap.Right;
        }
        Reference reference = null;
        if (mode == PatternMode.Assign && !IsPattern(target))
            reference = EvaluateReference((Expression)target);
        var v = Temp(typeof(JsValue));
        load();
        il.Emit(OpCodes.Stloc, v);
        if (initializer is not null)
        {
            var skip = il.DefineLabel();
            il.Emit(OpCodes.Ldloc, v);
            il.Emit(OpCodes.Ldfld, R.O);
            il.Emit(OpCodes.Ldsfld, typeof(Tag).GetField(nameof(Tag.Undefined)));
            il.Emit(OpCodes.Bne_Un, skip);
            if (target is Identifier named)
                EmitNamed(initializer, named.Name);
            else
                EmitValue(initializer);
            il.Emit(OpCodes.Stloc, v);
            il.MarkLabel(skip);
        }
        if (reference is not null)
        {
            il.Emit(OpCodes.Ldloc, v);
            WriteReference(reference, Kind.Value);
            FreeReference(reference);
        }
        else
            EmitPattern(target, v, mode);
        Free(v);
    }

    void EmitObjectPattern(ObjectPattern pattern, LocalBuilder value, PatternMode mode)
    {
        il.Emit(OpCodes.Ldloc, value);
        Call(nameof(Op.RequireDestructurable));
        il.Emit(OpCodes.Pop);
        LocalBuilder keys = null;
        if (pattern.Properties.Any(p => p is RestElement))
        {
            keys = Temp(typeof(List<object>));
            Call(nameof(Op.NewKeyList));
            il.Emit(OpCodes.Stloc, keys);
        }
        foreach (var node in pattern.Properties)
        {
            if (node is RestElement rest)
            {
                EmitPatternElement(rest.Argument, () =>
                {
                    il.Emit(OpCodes.Ldloc, value);
                    il.Emit(OpCodes.Ldloc, keys);
                    LoadRealm();
                    Call(nameof(Op.ObjectRest));
                }, mode);
                continue;
            }
            var p = (Property)node;
            string name = StaticKey(p.Key, p.Computed);
            if (name is not null && keys is null && !Conversions.TryGetArrayIndex(name, out _))
            {
                var site = new PropertySite(name, strict);
                EmitPatternElement(p.Value, () =>
                {
                    il.Emit(OpCodes.Ldloc, value);
                    EmitConstant(site);
                    Call(nameof(Op.GetNamed));
                }, mode);
                continue;
            }
            var key = Temp(typeof(object));
            EmitKey(p.Key, p.Computed);
            il.Emit(OpCodes.Stloc, key);
            if (keys is not null)
            {
                il.Emit(OpCodes.Ldloc, keys);
                il.Emit(OpCodes.Ldloc, key);
                Call(nameof(Op.AddKey));
            }
            EmitPatternElement(p.Value, () =>
            {
                il.Emit(OpCodes.Ldloc, value);
                il.Emit(OpCodes.Ldloc, key);
                Call(nameof(Op.PatternGet));
            }, mode);
            Free(key);
        }
        if (keys is not null)
            Free(keys);
    }

    /// <summary>An array pattern over the iterator protocol; the iterator is closed if the pattern ends before it does,
    /// or if evaluating an element throws (not if its own <c>next</c> threw).</summary>
    void EmitArrayPattern(ArrayPattern pattern, LocalBuilder value, PatternMode mode)
    {
        var iterator = DeclareLocal(typeof(Op.ForOfIterator));
        il.Emit(OpCodes.Ldloc, value);
        LoadRealm();
        Call(nameof(Op.ForOfStart));
        il.Emit(OpCodes.Stloc, iterator);
        var element = Temp(typeof(JsValue));
        var end = il.DefineLabel();
        var region = BeginTry();
        // A return or break out of an element (a generator's return() at a yield in a default) closes the iterator.
        var closing = new IteratorRegion { Iterator = iterator, TryDepth = tryDepth };
        regions.Add(closing);
        foreach (var node in pattern.Elements)
        {
            if (node is null)
            {
                il.Emit(OpCodes.Ldloc, iterator);
                il.Emit(OpCodes.Ldloca, element);
                Call(nameof(Op.DestructureNext));
                il.Emit(OpCodes.Pop);
                continue;
            }
            if (node is RestElement rest)
            {
                EmitPatternElement(rest.Argument, () =>
                {
                    il.Emit(OpCodes.Ldloc, iterator);
                    LoadRealm();
                    Call(nameof(Op.DestructureRest));
                }, mode);
                continue;
            }
            EmitPatternElement(node, () =>
            {
                il.Emit(OpCodes.Ldloc, iterator);
                il.Emit(OpCodes.Ldloca, element);
                Call(nameof(Op.DestructureNext));
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Ldloc, element);
            }, mode);
        }
        regions.Remove(closing);
        il.Emit(OpCodes.Leave, end);
        EndTryBody(region);
        il.BeginCatchBlock(typeof(Exception));
        il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldloc, iterator);
        Call(nameof(Op.ForOfCloseAfterThrow));
        il.Emit(OpCodes.Rethrow);
        il.EndExceptionBlock();
        il.MarkLabel(end);
        il.Emit(OpCodes.Ldloc, iterator);
        Call(nameof(Op.DestructureClose));
        Free(element);
    }

    /// <summary><c>pattern = value</c> as an expression: the right side's value is the result.</summary>
    Kind EmitPatternAssignment(AssignmentExpression ae, bool want)
    {
        var rhs = Temp(typeof(JsValue));
        EmitValue(ae.Right);
        il.Emit(OpCodes.Stloc, rhs);
        EmitPattern(ae.Left, rhs, PatternMode.Assign);
        if (want)
            il.Emit(OpCodes.Ldloc, rhs);
        Free(rhs);
        return Kind.Value;
    }

    // ---- parameters

    /// <summary>
    /// A parameter list with defaults, patterns or a rest element (IteratorBindingInitialization of the formals): each
    /// parameter in order takes its argument, its default when that is undefined, and binds its name or pattern; one
    /// read by an earlier default is in its temporal dead zone until then.
    /// </summary>
    void EmitComplexParameters(IFunction f)
    {
        foreach (var b in info.Scope.Bindings)
        {
            if (b.Kind == BindingKind.Parameter && b.NeedsTdz)
            {
                il.Emit(OpCodes.Ldsfld, R.Uninitialized);
                StoreBinding(b, Kind.Value);
            }
        }
        bool array = info.Code.Signature == FunctionCode.ArraySignature;
        for (int i = 0; i < f.Params.Count; i++)
        {
            var p = f.Params[i];
            int index = i;
            void LoadArgument()
            {
                if (p is RestElement)
                {
                    il.Emit(OpCodes.Ldarg_3);
                    il.Emit(OpCodes.Ldc_I4, index);
                    LoadRealm();
                    Call(nameof(Op.RestArguments));
                }
                else if (array)
                    EmitArrayArgument(index);
                else
                    il.Emit(OpCodes.Ldarg, 3 + index);
            }
            Node target = p is RestElement re ? re.Argument : p;
            if (target is Identifier pid && pid.UserData is Binding pb)
            {
                LoadArgument();
                StoreBinding(pb, Kind.Value);
                continue;
            }
            EmitPatternElement(target, LoadArgument, PatternMode.Binding);
        }
    }

    /// <summary>Argument <paramref name="i"/> of an argument array, undefined when missing.</summary>
    void EmitArrayArgument(int i)
    {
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
    }
}
