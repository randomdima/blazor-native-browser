using System.Reflection.Emit;
using Acornima;
using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>Assignments, compound assignments and updates, to bindings, globals, members, private and super members.</summary>
sealed partial class FunctionEmitter
{
    /// <summary>A reference evaluated once: its base and key in temporaries, then read and written.</summary>
    sealed class Reference
    {
        public Binding Binding;
        public GlobalSite Global;
        public PropertySite Site;
        public LocalBuilder Base;
        /// <summary>A <c>super</c> reference's key, converted.</summary>
        public LocalBuilder Key;
        /// <summary>A computed member's key: a number, a string or a symbol.</summary>
        public LocalBuilder ElementKey;
        public bool Private, Super;
        public Node PrivateName;
        public Binding This;
        /// <summary>For a name resolved at run time: the holder that has it (a hole for none) and the name.</summary>
        public LocalBuilder Holder;
        public string Name;
        /// <summary>A call as an assignment target (sloppy code, Annex B §B.3.6.1): evaluated, then a ReferenceError.</summary>
        public bool Invalid;
    }

    Reference EvaluateReference(Expression target)
    {
        switch (target)
        {
            case Identifier id when DynamicChain(id.UserData as Binding) is { } chain:
            {
                var r = id.UserData is Binding sb ? new Reference { Binding = sb } : new Reference { Global = new GlobalSite(id.Name, strict) };
                r.Name = id.Name;
                r.Holder = EmitResolveHolder(chain, id.Name);
                return r;
            }
            case Identifier { UserData: Binding b }:
                return new Reference { Binding = b };
            case Identifier id:
                return new Reference { Global = new GlobalSite(id.Name, strict, Pos(id)) };
            case MemberExpression { Object: Super sup } sm:
            {
                var r = new Reference { Super = true, This = (Binding)sup.UserData, Key = Temp(typeof(object)) };
                EmitKey(sm.Property, sm.Computed);
                il.Emit(OpCodes.Stloc, r.Key);
                return r;
            }
            case MemberExpression me:
            {
                var r = new Reference { Base = Temp(typeof(JsValue)) };
                EmitValue(me.Object);
                il.Emit(OpCodes.Stloc, r.Base);
                if (me.Property is PrivateIdentifier pid)
                {
                    r.Private = true;
                    r.PrivateName = pid;
                }
                else if (StaticKey(me.Property, me.Computed) is { } name && !Conversions.TryGetArrayIndex(name, out _))
                    r.Site = NewSite(name, Pos(me.Property));
                else
                {
                    r.ElementKey = Temp(typeof(JsValue));
                    EmitValue(me.Property);
                    ConvertKey(r);
                }
                return r;
            }
        }
        if (target is CallExpression call && !strict)
        {
            EmitValue(call);
            il.Emit(OpCodes.Pop);
            return new Reference { Invalid = true };
        }
        throw new NotSupportedException("assignment target " + target.Type);
    }

    void ThrowInvalidReference()
    {
        il.Emit(OpCodes.Ldstr, "Invalid left-hand side in assignment");
        Call(nameof(Op.ThrowSuperDelete));
    }

    /// <summary>The computed key on the stack, converted once (after the base is checked) into the reference's key: a
    /// number stays one, so the read and the write take the element paths.</summary>
    void ConvertKey(Reference r)
    {
        var raw = Temp(typeof(JsValue));
        il.Emit(OpCodes.Stloc, raw);
        il.Emit(OpCodes.Ldloc, r.Base);
        il.Emit(OpCodes.Ldloc, raw);
        Call(nameof(Op.ElementKey));
        il.Emit(OpCodes.Stloc, r.ElementKey);
        Free(raw);
    }

    void FreeReference(Reference r)
    {
        if (r.Holder is not null)
            Free(r.Holder);
        if (r.Base is not null)
            Free(r.Base);
        if (r.Key is not null)
            Free(r.Key);
        if (r.ElementKey is not null)
            Free(r.ElementKey);
    }

    /// <summary>GetValue of an evaluated reference.</summary>
    Kind ReadReference(Reference r)
    {
        if (r.Invalid)
        {
            ThrowInvalidReference();
            Undefined();
            return Kind.Value;
        }
        if (r.Holder is { } holder)
        {
            var isStatic = il.DefineLabel();
            var end = il.DefineLabel();
            EmitBranchIfStatic(holder, isStatic);
            il.Emit(OpCodes.Ldloc, holder);
            il.Emit(OpCodes.Ldstr, r.Name);
            il.Emit(strict ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            Call(nameof(Op.DynamicGet));
            il.Emit(OpCodes.Br, end);
            il.MarkLabel(isStatic);
            Convert(ReadStatic(r), Kind.Value);
            il.MarkLabel(end);
            return Kind.Value;
        }
        return ReadStatic(r);
    }

    Kind ReadStatic(Reference r)
    {
        if (r.Binding is { } b)
            return LoadBinding(b);
        if (r.Global is { } g)
        {
            EmitConstant(g);
            LoadRealm();
            Call(nameof(Op.GetGlobal));
            return Kind.Value;
        }
        if (r.Super)
        {
            EmitHome();
            EmitThis(r.This);
            il.Emit(OpCodes.Ldloc, r.Key);
            Call(nameof(Op.SuperGet));
            return Kind.Value;
        }
        il.Emit(OpCodes.Ldloc, r.Base);
        if (r.Private)
        {
            EmitPrivateName(r.PrivateName);
            Call(nameof(Op.GetPrivate));
        }
        else if (r.Site is { } site)
        {
            EmitConstant(site);
            Call(nameof(Op.GetNamed));
        }
        else
        {
            il.Emit(OpCodes.Ldloc, r.ElementKey);
            Call(nameof(Op.GetElement));
        }
        return Kind.Value;
    }

    /// <summary>PutValue of the value on the stack (of <paramref name="kind"/>) into an evaluated reference.</summary>
    void WriteReference(Reference r, Kind kind)
    {
        if (r.Invalid)
        {
            il.Emit(OpCodes.Pop);
            ThrowInvalidReference();
            return;
        }
        if (r.Holder is { } holder)
        {
            Convert(kind, Kind.Value);
            var value = Temp(typeof(JsValue));
            il.Emit(OpCodes.Stloc, value);
            var isStatic = il.DefineLabel();
            var end = il.DefineLabel();
            EmitBranchIfStatic(holder, isStatic);
            il.Emit(OpCodes.Ldloc, holder);
            il.Emit(OpCodes.Ldstr, r.Name);
            il.Emit(OpCodes.Ldloc, value);
            il.Emit(strict ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            Call(nameof(Op.DynamicSet));
            il.Emit(OpCodes.Br, end);
            il.MarkLabel(isStatic);
            il.Emit(OpCodes.Ldloc, value);
            WriteStatic(r, Kind.Value);
            il.MarkLabel(end);
            Free(value);
            return;
        }
        WriteStatic(r, kind);
    }

    void WriteStatic(Reference r, Kind kind)
    {
        if (r.Binding is { } b)
        {
            AssignBinding(b, kind);
            return;
        }
        Convert(kind, Kind.Value);
        il.Emit(OpCodes.Stloc, storeTemp);
        if (r.Global is { } g)
        {
            EmitConstant(g);
            LoadRealm();
            il.Emit(OpCodes.Ldloc, storeTemp);
            Call(nameof(Op.SetGlobal));
            return;
        }
        if (r.Super)
        {
            EmitHome();
            EmitThis(r.This);
            il.Emit(OpCodes.Ldloc, r.Key);
            il.Emit(OpCodes.Ldloc, storeTemp);
            il.Emit(strict ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            Call(nameof(Op.SuperSet));
            return;
        }
        il.Emit(OpCodes.Ldloc, r.Base);
        if (r.Private)
        {
            EmitPrivateName(r.PrivateName);
            il.Emit(OpCodes.Ldloc, storeTemp);
            Call(nameof(Op.SetPrivate));
        }
        else if (r.Site is { } site)
        {
            il.Emit(OpCodes.Ldloc, storeTemp);
            EmitConstant(site);
            Call(nameof(Op.SetNamed));
        }
        else
        {
            il.Emit(OpCodes.Ldloc, r.ElementKey);
            il.Emit(OpCodes.Ldloc, storeTemp);
            il.Emit(strict ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            Call(nameof(Op.SetElement));
        }
    }

    /// <summary>A plain assignment of what <paramref name="value"/> pushes to <paramref name="target"/>; the value stays
    /// on the stack (as <see cref="Kind.Value"/>) if <paramref name="want"/>.</summary>
    void EmitAssignTo(Expression target, Func<Kind> value, bool want)
    {
        // Members: base, key, then the value, then the store with the inline cache.
        if (target is MemberExpression { Object: not Super, Property: not PrivateIdentifier } me)
        {
            string name = StaticKey(me.Property, me.Computed);
            if (thisIsObject && ThisMember(me) is { } thisName)
            {
                // this.name = value through the object checked at entry.
                il.Emit(OpCodes.Ldloc, thisObject);
                Convert(value(), Kind.Value);
                if (want)
                {
                    il.Emit(OpCodes.Dup);
                    il.Emit(OpCodes.Stloc, storeTemp);
                }
                EmitConstant(NewSite(thisName));
                Call(nameof(Op.SetNamedObject));
                if (want)
                    il.Emit(OpCodes.Ldloc, storeTemp);
                return;
            }
            EmitValue(me.Object);
            if (name is not null && !Conversions.TryGetArrayIndex(name, out _))
            {
                Convert(value(), Kind.Value);
                if (want)
                {
                    il.Emit(OpCodes.Dup);
                    il.Emit(OpCodes.Stloc, storeTemp);
                }
                EmitConstant(NewSite(name));
                Call(nameof(Op.SetNamed));
            }
            else
            {
                EmitValue(me.Property);
                Convert(value(), Kind.Value);
                if (want)
                {
                    il.Emit(OpCodes.Dup);
                    il.Emit(OpCodes.Stloc, storeTemp);
                }
                il.Emit(strict ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                Call(nameof(Op.SetElement));
            }
            if (want)
                il.Emit(OpCodes.Ldloc, storeTemp);
            return;
        }
        var r = EvaluateReference(target);
        var k = value();
        if (want)
        {
            Convert(k, Kind.Value);
            k = Kind.Value;
            il.Emit(OpCodes.Dup);
            var keep = Temp(typeof(JsValue));
            il.Emit(OpCodes.Stloc, keep);
            WriteReference(r, k);
            il.Emit(OpCodes.Ldloc, keep);
            Free(keep);
        }
        else
            WriteReference(r, k);
        FreeReference(r);
    }

    /// <summary>
    /// <c>s += x</c>, <c>s = s + x</c> or <c>s = s + "…" + …</c> as a statement, <c>s</c> an accumulating binding (Tech-Debt
    /// W46): the left side marked, the right evaluated (the operands after the literal as one concatenation), then appended
    /// to <c>s</c>'s accumulator, its string made only when read.
    /// </summary>
    bool TryEmitAppend(AssignmentExpression ae)
    {
        if (ae.Left is not Identifier { UserData: Binding { Accumulates: true, NeedsTdz: false } b } || DynamicChain(b) is not null)
            return false;
        Expression x = null;
        List<Expression> parts = null;
        if (ae.Operator == Operator.AdditionAssignment)
            x = ae.Right;
        else if (ae.Operator == Operator.Assignment && ae.Right is BinaryExpression { Operator: Operator.Addition } add
                 && AdditionOperands(add) is [Identifier { UserData: Binding lb }, var first, ..] operands && lb == b)
        {
            if (operands.Count == 2)
                x = first;
            else if (first is StringLiteral or TemplateLiteral)
                parts = operands.GetRange(1, operands.Count - 1);
        }
        // A suspension in the right side would leave the mark on the IL stack.
        if (x is null && parts is null || NeedsSpill(ae.Right))
            return false;
        EmitAccumulatorRefs(b);
        if (parts is null)
        {
            Call(nameof(Op.MarkAccumulated));
            EmitValue(x);
        }
        else
        {
            // `s + "…"` is a string whatever s holds, so s is converted first and every later operand as a string's.
            Call(nameof(Op.MarkAccumulatedAsString));
            EmitConcat(parts.ConvertAll(p => (Action)(() => EmitConcatPart(p))));
            il.Emit(OpCodes.Newobj, R.ObjectValue);
        }
        EmitAccumulatorRefs(b);
        Call(nameof(Op.AppendAccumulated));
        return true;
    }

    Kind EmitAssignment(AssignmentExpression ae, bool want)
    {
        if (ae.Left is ObjectPattern or ArrayPattern)
            return EmitPatternAssignment(ae, want);
        if (!want && TryEmitAppend(ae))
            return Kind.Value;
        var target = (Expression)ae.Left;
        if (ae.Operator == Operator.Assignment)
        {
            if (target is Identifier { UserData: Binding b } id && DynamicChain(b) is null)
            {
                Kind k;
                if (b.IsNumber)
                {
                    EmitNumber(ae.Right);
                    k = Kind.Number;
                }
                else
                {
                    EmitNamed(ae.Right, id.Name);
                    k = Kind.Value;
                }
                if (want)
                    il.Emit(OpCodes.Dup);
                AssignBinding(b, k);
                return want ? k : Kind.Value;
            }
            string name = target is Identifier gid ? gid.Name : null;
            EmitAssignTo(target, () =>
            {
                if (name is not null)
                    EmitNamed(ae.Right, name);
                else
                    EmitValue(ae.Right);
                return Kind.Value;
            }, want);
            return Kind.Value;
        }
        if (ae.Operator is Operator.LogicalAndAssignment or Operator.LogicalOrAssignment or Operator.NullishCoalescingAssignment)
            return EmitLogicalAssignment(ae, want);

        // Compound: read, operate, write; the reference evaluated once.
        var r = EvaluateReference(target);
        // A right side that suspends needs the stack empty: the current value is read into a local first.
        LocalBuilder current = null, right = null;
        if (NeedsSpill(ae.Right))
        {
            current = Temp(typeof(JsValue));
            right = Temp(typeof(JsValue));
            Convert(ReadReference(r), Kind.Value);
            il.Emit(OpCodes.Stloc, current);
            EmitValue(ae.Right);
            il.Emit(OpCodes.Stloc, right);
            (spilled ??= [])[ae.Right] = right;
        }
        Kind Read()
        {
            if (current is null)
                return ReadReference(r);
            il.Emit(OpCodes.Ldloc, current);
            return Kind.Value;
        }
        Kind result;
        if (current is null && (r.Binding is { IsNumber: true } && ae.Operator != Operator.AdditionAssignment || r.Binding is { IsNumber: true } && IsNumeric(ae.Right)))
        {
            ReadReference(r);
            result = CompoundNumeric(ae.Operator, Kind.Number, ae.Right);
        }
        else if (ae.Operator == Operator.AdditionAssignment)
        {
            Convert(Read(), Kind.Value);
            EmitValue(ae.Right);
            Call(nameof(Op.Add));
            result = Kind.Value;
        }
        else
            result = CompoundNumeric(ae.Operator, Read(), ae.Right);
        if (current is not null)
        {
            spilled.Remove(ae.Right);
            Free(current);
            Free(right);
        }
        if (want)
        {
            il.Emit(OpCodes.Dup);
            var keep = Temp(result == Kind.Number ? typeof(double) : typeof(JsValue));
            il.Emit(OpCodes.Stloc, keep);
            WriteReference(r, result);
            il.Emit(OpCodes.Ldloc, keep);
            Free(keep);
        }
        else
            WriteReference(r, result);
        FreeReference(r);
        return result;
    }

    /// <summary>The current value (of <paramref name="current"/> kind) on the stack, combined with the right side.</summary>
    Kind CompoundNumeric(Operator op, Kind current, Expression right)
    {
        if (current == Kind.Value && op != Operator.UnsignedRightShiftAssignment && !IsNumeric(right))
        {
            EmitValue(right);
            Call(GenericOperator(op));
            return Kind.Value;
        }
        if (current == Kind.Value)
        {
            var rk = Emit(right);
            if (rk == Kind.Value)
            {
                var t = Temp(typeof(JsValue));
                il.Emit(OpCodes.Stloc, t);
                Call(nameof(Op.ToNumber));
                il.Emit(OpCodes.Ldloc, t);
                Call(nameof(Op.ToNumber));
                Free(t);
            }
            else
            {
                Convert(rk, Kind.Number);
                var t = Temp(typeof(double));
                il.Emit(OpCodes.Stloc, t);
                Call(nameof(Op.ToNumber));
                il.Emit(OpCodes.Ldloc, t);
                Free(t);
            }
        }
        else
        {
            Convert(current, Kind.Number);
            EmitNumber(right);
        }
        switch (op)
        {
            case Operator.BitwiseAndAssignment or Operator.BitwiseOrAssignment or Operator.BitwiseXorAssignment
                or Operator.LeftShiftAssignment or Operator.RightShiftAssignment or Operator.UnsignedRightShiftAssignment:
                ToInt32Pair();
                return BitwiseOp(op);
            default:
                ArithmeticOp(op);
                return Kind.Number;
        }
    }

    Kind EmitLogicalAssignment(AssignmentExpression ae, bool want)
    {
        var target = (Expression)ae.Left;
        var r = EvaluateReference(target);
        var end = il.DefineLabel();
        Convert(ReadReference(r), Kind.Value);
        il.Emit(OpCodes.Dup);
        switch (ae.Operator)
        {
            case Operator.LogicalAndAssignment:
                Call(nameof(Op.ToBoolean));
                il.Emit(OpCodes.Brfalse, end);
                break;
            case Operator.LogicalOrAssignment:
                Call(nameof(Op.ToBoolean));
                il.Emit(OpCodes.Brtrue, end);
                break;
            default:
                Call(nameof(Op.IsNullish));
                il.Emit(OpCodes.Brfalse, end);
                break;
        }
        il.Emit(OpCodes.Pop);
        if (target is Identifier id)
            EmitNamed(ae.Right, id.Name);
        else
            EmitValue(ae.Right);
        il.Emit(OpCodes.Dup);
        var keep = Temp(typeof(JsValue));
        il.Emit(OpCodes.Stloc, keep);
        WriteReference(r, Kind.Value);
        il.Emit(OpCodes.Ldloc, keep);
        Free(keep);
        il.MarkLabel(end);
        FreeReference(r);
        if (!want)
            il.Emit(OpCodes.Pop);
        return Kind.Value;
    }

    Kind EmitUpdate(UpdateExpression ue, bool want)
    {
        if (!IsNumeric(ue.Argument))
            return EmitGenericUpdate(ue, want);
        var r = EvaluateReference(ue.Argument);
        Convert(ReadReference(r), Kind.Number);
        var old = Temp(typeof(double));
        if (want && !ue.Prefix)
        {
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Stloc, old);
        }
        il.Emit(OpCodes.Ldc_R8, 1.0);
        il.Emit(ue.Operator == Operator.Increment ? OpCodes.Add : OpCodes.Sub);
        if (want && ue.Prefix)
        {
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Stloc, old);
        }
        WriteReference(r, Kind.Number);
        FreeReference(r);
        if (want)
            il.Emit(OpCodes.Ldloc, old);
        Free(old);
        return Kind.Number;
    }

    /// <summary><c>++</c> or <c>--</c> of a value that may be a BigInt: a Number stepped inline, anything else through
    /// ToNumeric and the step in its own type.</summary>
    Kind EmitGenericUpdate(UpdateExpression ue, bool want)
    {
        var r = EvaluateReference(ue.Argument);
        Convert(ReadReference(r), Kind.Value);
        var value = Temp(typeof(JsValue));
        var old = Temp(typeof(JsValue));
        var slow = il.DefineLabel();
        var join = il.DefineLabel();
        bool keepOld = want && !ue.Prefix;
        il.Emit(OpCodes.Stloc, value);
        il.Emit(OpCodes.Ldloca, value);
        il.Emit(OpCodes.Ldfld, R.O);
        il.Emit(OpCodes.Brtrue, slow);
        if (keepOld)
        {
            il.Emit(OpCodes.Ldloc, value);
            il.Emit(OpCodes.Stloc, old);
        }
        il.Emit(OpCodes.Ldloca, value);
        il.Emit(OpCodes.Ldfld, R.D);
        il.Emit(OpCodes.Ldc_R8, 1.0);
        il.Emit(ue.Operator == Operator.Increment ? OpCodes.Add : OpCodes.Sub);
        il.Emit(OpCodes.Newobj, R.NumberValue);
        il.Emit(OpCodes.Br, join);
        il.MarkLabel(slow);
        il.Emit(OpCodes.Ldloc, value);
        Call(nameof(Op.ToNumericValue));
        if (keepOld)
        {
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Stloc, old);
        }
        il.Emit(ue.Operator == Operator.Increment ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_M1);
        Call(nameof(Op.Step));
        il.MarkLabel(join);
        if (want && ue.Prefix)
        {
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Stloc, old);
        }
        WriteReference(r, Kind.Value);
        FreeReference(r);
        if (want)
            il.Emit(OpCodes.Ldloc, old);
        Free(old);
        Free(value);
        return Kind.Value;
    }
}
