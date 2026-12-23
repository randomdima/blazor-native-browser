using System.Reflection.Emit;
using Acornima;
using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>Expressions: each emitted in its natural kind (a number as a double, a comparison as a bool), converted
/// where the consumer needs another.</summary>
sealed partial class FunctionEmitter
{
    void EmitValue(Expression e) => Convert(Emit(e), Kind.Value);

    void EmitNumber(Expression e)
    {
        // An operator that may give a BigInt, used as a Number: the runtime's Number form throws for a BigInt result,
        // which only a TypeError could have met here.
        if (e is BinaryExpression { Operator: var op } be and not LogicalExpression && IsNumericOperator(op) && !IsNumeric(be.Left) && !IsNumeric(be.Right)
            && !(spilled is not null && spilled.ContainsKey(e)) && !NeedsSpill(e))
        {
            EmitValue(be.Left);
            EmitValue(be.Right);
            Call(GenericOperator(op) + "Number");
            return;
        }
        Convert(Emit(e), Kind.Number);
    }

    void EmitBool(Expression e) => Convert(Emit(e), Kind.Bool);

    void EmitDiscard(Expression e)
    {
        if (NeedsSpill(e))
        {
            Emit(e);
            il.Emit(OpCodes.Pop);
            return;
        }
        switch (e)
        {
            case AssignmentExpression ae:
                EmitAssignment(ae, want: false);
                return;
            case UpdateExpression ue:
                EmitUpdate(ue, want: false);
                return;
            case SequenceExpression se:
                foreach (var x in se.Expressions)
                    EmitDiscard(x);
                return;
        }
        Emit(e);
        il.Emit(OpCodes.Pop);
    }

    /// <summary>NamedEvaluation: an anonymous function or class gets <paramref name="name"/>.</summary>
    void EmitNamed(Expression e, string name)
    {
        switch (e)
        {
            case FunctionExpression { Id: null } fe:
                EmitClosure((FunctionInfo)fe.UserData, () => EmitString(name));
                return;
            case ArrowFunctionExpression af:
                EmitClosure((FunctionInfo)af.UserData, () => EmitString(name));
                return;
            case ClassExpression { Id: null } ce:
                EmitClass(ce, name);
                return;
        }
        EmitValue(e);
    }

    /// <remarks>In an emitted type's method (a tier-0 batch's) the string is one of the method's constants, not an
    /// <c>ldstr</c>: its token would be a new user string of the batch's module, which the runtime's module builder
    /// adds through its metadata emitter, a quarter of the emission of YouTube's app script's chunks ahead (Youtube-Plan
    /// YT18). A <see cref="DynamicMethod"/>'s strings cost nothing to add.</remarks>
    void EmitString(string s)
    {
        if (StringsAsConstants)
            EmitStringConstant(s);
        else
            il.Emit(OpCodes.Ldstr, s);
        il.Emit(OpCodes.Newobj, R.ObjectValue);
    }

    bool StringsAsConstants => osrLoop is null && (bodyMode ? info.BodyMethod : info.Method) is MethodBuilder;

    /// <summary>Each string once among the method's constants, however often the function names it.</summary>
    Dictionary<string, int> stringConstants;

    void EmitStringConstant(string s)
    {
        stringConstants ??= new(StringComparer.Ordinal);
        if (!stringConstants.TryGetValue(s, out int index))
        {
            stringConstants[s] = index = constants.Count;
            constants.Add(s);
        }
        il.Emit(OpCodes.Ldloc, constantsLocal);
        il.Emit(OpCodes.Ldc_I4, index);
        il.Emit(OpCodes.Ldelem_Ref);
    }

    Kind Emit(Expression e)
    {
        if (spilled is not null && spilled.TryGetValue(e, out var spilledValue))
        {
            il.Emit(OpCodes.Ldloc, spilledValue);
            return Kind.Value;
        }
        if (!spilling.Contains(e) && NeedsSpill(e) && TryEmitSpilled(e) is { } spilledKind)
            return spilledKind;
        switch (e)
        {
            case YieldExpression { Delegate: true } ys:
                EmitYieldStar(ys.Argument);
                return Kind.Value;
            case YieldExpression y:
                if (y.Argument is null)
                    Undefined();
                else
                    EmitValue(y.Argument);
                EmitYield();
                return Kind.Value;
            case AwaitExpression aw:
                EmitValue(aw.Argument);
                EmitAwait();
                return Kind.Value;
            case NumericLiteral n:
                il.Emit(OpCodes.Ldc_R8, n.Value);
                return Kind.Number;
            case StringLiteral s:
                EmitString(s.Value);
                return Kind.Value;
            case BooleanLiteral b:
                il.Emit(b.Value ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                return Kind.Bool;
            case NullLiteral:
                il.Emit(OpCodes.Ldsfld, R.Null);
                return Kind.Value;
            case RegExpLiteral re:
                EmitConstant(new RegExpSite(re.RegExp.Pattern, re.RegExp.Flags));
                LoadRealm();
                Call(nameof(Op.RegExpLiteral));
                return Kind.Value;
            case BigIntLiteral bi:
                EmitConstant(new JsBigInt(bi.Value));
                Call(nameof(Op.BigIntLiteral));
                return Kind.Value;
            case TemplateLiteral t:
                EmitTemplate(t);
                return Kind.Value;
            case TaggedTemplateExpression tt:
                EmitTaggedTemplate(tt);
                return Kind.Value;
            case Identifier id:
                return EmitIdentifier(id);
            case ThisExpression te:
                EmitThis((Binding)te.UserData);
                return Kind.Value;
            case MetaProperty { Meta.Name: "import" }:
                EmitConstant(unit.Referrer);
                Call(nameof(Op.ImportMeta));
                return Kind.Value;
            case MetaProperty mp:
                return LoadBinding((Binding)mp.UserData);
            case ImportExpression ie:
                EmitValue(ie.Source);
                if (ie.Options is null)
                    Undefined();
                else
                    EmitValue(ie.Options);
                EmitConstant(unit.Referrer);
                LoadRealm();
                Call(nameof(Op.DynamicImport));
                return Kind.Value;
            case ArrayExpression ae:
                EmitArray(ae);
                return Kind.Value;
            case ObjectExpression oe:
                EmitObject(oe);
                return Kind.Value;
            case FunctionExpression fe:
                EmitClosure((FunctionInfo)fe.UserData, () => EmitString(fe.Id?.Name ?? ""));
                return Kind.Value;
            case ArrowFunctionExpression af:
                EmitClosure((FunctionInfo)af.UserData, () => EmitString(""));
                return Kind.Value;
            case ClassExpression ce:
                EmitClass(ce, ce.Id?.Name ?? "");
                return Kind.Value;
            case MemberExpression me:
                EmitMemberGet(me);
                return Kind.Value;
            case CallExpression ce:
                EmitCall(ce);
                return Kind.Value;
            case NewExpression ne:
                EmitNew(ne);
                return Kind.Value;
            case UpdateExpression ue:
                return EmitUpdate(ue, want: true);
            case UnaryExpression ue:
                return EmitUnary(ue);
            case LogicalExpression le:
                return EmitLogical(le);
            case BinaryExpression be:
                return EmitBinary(be);
            case AssignmentExpression ae:
                return EmitAssignment(ae, want: true);
            case ConditionalExpression ce:
            {
                var otherwise = il.DefineLabel();
                var end = il.DefineLabel();
                bool numbers = IsNumeric(ce.Consequent) && IsNumeric(ce.Alternate);
                var kind = numbers ? Kind.Number : Kind.Value;
                EmitBranch(ce.Test, otherwise, false);
                Convert(Emit(ce.Consequent), kind);
                il.Emit(OpCodes.Br, end);
                il.MarkLabel(otherwise);
                Convert(Emit(ce.Alternate), kind);
                il.MarkLabel(end);
                return kind;
            }
            case SequenceExpression se:
            {
                for (int i = 0; i < se.Expressions.Count - 1; i++)
                    EmitDiscard(se.Expressions[i]);
                return Emit(se.Expressions[^1]);
            }
            case ChainExpression chain:
                return EmitChain(chain);
            case ParenthesizedExpression pe:
                return Emit(pe.Expression);
        }
        throw new NotSupportedException("expression " + e.Type);
    }

    /// <summary>Whether an expression's natural kind is a number, without emitting it.</summary>
    bool IsNumeric(Expression e) => e switch
    {
        NumericLiteral => true,
        Identifier { UserData: Binding ib } when inlined is not null && inlined.TryGetValue(ib, out var arg) => arg.Kind == Kind.Number,
        Identifier { UserData: Binding { IsNumber: true } } => true,
        UnaryExpression { Operator: Operator.UnaryPlus } and not UpdateExpression => true,
        UnaryExpression { Operator: Operator.UnaryNegation or Operator.BitwiseNot } u and not UpdateExpression => IsNumeric(u.Argument),
        UpdateExpression u => IsNumeric(u.Argument),
        BinaryExpression { Operator: Operator.UnsignedRightShift } => true,
        BinaryExpression b when IsNumericOperator(b.Operator) => IsNumeric(b.Left) || IsNumeric(b.Right),
        BinaryExpression { Operator: Operator.Addition } add and not LogicalExpression => IsNumeric(add.Left) && IsNumeric(add.Right),
        ConditionalExpression c => IsNumeric(c.Consequent) && IsNumeric(c.Alternate),
        _ => false,
    };

    /// <summary>
    /// An arithmetic or bitwise operator other than <c>&gt;&gt;&gt;</c>: its result is a Number when either operand is one (a
    /// BigInt beside it throws), else it may be a BigInt, so it is a value.
    /// </summary>
    internal static bool IsNumericOperator(Operator op) => op is Operator.Subtraction or Operator.Multiplication or Operator.Division
        or Operator.Remainder or Operator.Exponentiation or Operator.BitwiseAnd or Operator.BitwiseOr or Operator.BitwiseXor
        or Operator.LeftShift or Operator.RightShift;

    /// <summary>The runtime's generic operator (Number or BigInt) for an arithmetic or bitwise operator or its compound
    /// assignment.</summary>
    static string GenericOperator(Operator op) => op switch
    {
        Operator.Subtraction or Operator.SubtractionAssignment => nameof(Op.Sub),
        Operator.Multiplication or Operator.MultiplicationAssignment => nameof(Op.Mul),
        Operator.Division or Operator.DivisionAssignment => nameof(Op.Div),
        Operator.Remainder or Operator.RemainderAssignment => nameof(Op.Rem),
        Operator.Exponentiation or Operator.ExponentiationAssignment => nameof(Op.Exp),
        Operator.BitwiseAnd or Operator.BitwiseAndAssignment => nameof(Op.BitAnd),
        Operator.BitwiseOr or Operator.BitwiseOrAssignment => nameof(Op.BitOr),
        Operator.BitwiseXor or Operator.BitwiseXorAssignment => nameof(Op.BitXor),
        Operator.LeftShift or Operator.LeftShiftAssignment => nameof(Op.ShiftLeft),
        _ => nameof(Op.ShiftRight),
    };

    /// <summary>An expression with no side effects and no conversion of its own: its value can be computed later.</summary>
    static bool IsPure(Expression e) => e switch
    {
        Literal and not RegExpLiteral => true,
        Identifier { UserData: Binding { NeedsTdz: false } b } => !b.Captured || !b.IsLexical,
        ThisExpression => true,
        _ => false,
    };

    // ---- names

    Kind EmitIdentifier(Identifier id)
    {
        if (DynamicChain(id.UserData as Binding) is not null)
        {
            var r = EvaluateReference(id);
            var k = ReadReference(r);
            FreeReference(r);
            return k;
        }
        if (id.UserData is Binding b)
            return LoadBinding(b);
        switch (id.Name)
        {
            case "undefined":
                Undefined();
                return Kind.Value;
            case "NaN":
                il.Emit(OpCodes.Ldc_R8, double.NaN);
                return Kind.Number;
            case "Infinity":
                il.Emit(OpCodes.Ldc_R8, double.PositiveInfinity);
                return Kind.Number;
        }
        EmitConstant(new GlobalSite(id.Name, strict, Pos(id)));
        LoadRealm();
        Call(nameof(Op.GetGlobal));
        return Kind.Value;
    }

    void EmitThis(Binding b)
    {
        LoadBinding(b, checkTdz: false);
        if (b.Scope.Function.Kind == FunctionKind.DerivedConstructor)
            Call(nameof(Op.CheckThis));
    }

    // ---- literals

    void EmitTemplate(TemplateLiteral t)
    {
        EmitTemplateString(t);
        il.Emit(OpCodes.Newobj, R.ObjectValue);
    }

    /// <summary>A template literal's string, concatenated once from its quasis and substitutions.</summary>
    void EmitTemplateString(TemplateLiteral t)
    {
        var parts = new List<Action>();
        for (int i = 0; i < t.Quasis.Count; i++)
        {
            string quasi = t.Quasis[i].Value.Cooked;
            if (quasi.Length > 0 || t.Expressions.Count == 0)
                parts.Add(() => il.Emit(OpCodes.Ldstr, quasi));
            if (i < t.Expressions.Count)
            {
                var x = t.Expressions[i];
                parts.Add(() =>
                {
                    EmitValue(x);
                    Call(nameof(Op.TemplateString));
                });
            }
        }
        EmitConcat(parts);
    }

    /// <summary>One string from parts that each push a string, in order: <c>string.Concat</c> of two to four, else of
    /// an array, so no part but the last is copied twice.</summary>
    void EmitConcat(List<Action> parts)
    {
        if (parts.Count <= 4)
        {
            foreach (var part in parts)
                part();
            if (parts.Count > 1)
                Call(parts.Count switch { 2 => nameof(Op.Concat), 3 => nameof(Op.Concat3), _ => nameof(Op.Concat4) });
            return;
        }
        il.Emit(OpCodes.Ldc_I4, parts.Count);
        il.Emit(OpCodes.Newarr, typeof(string));
        for (int i = 0; i < parts.Count; i++)
        {
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldc_I4, i);
            parts[i]();
            il.Emit(OpCodes.Stelem_Ref);
        }
        Call(nameof(Op.ConcatParts));
    }

    /// <summary>
    /// A chain <c>a + b + c + …</c> that is a string concatenation from a string literal or template on: the operands
    /// before it added as values, then every operand from there converted as it is evaluated (ToPrimitive, then
    /// ToString, as each <c>+</c> would once its left side is a string) and concatenated once. Null when the chain has
    /// fewer than three string parts or suspends.
    /// </summary>
    Kind? TryEmitConcatChain(BinaryExpression be)
    {
        var adds = new List<BinaryExpression>();
        var operands = AdditionOperands(be, adds);
        int first = operands.FindIndex(x => x is StringLiteral or TemplateLiteral);
        if (first < 0 || operands.Count - first + (first > 0 ? 1 : 0) < 3 || NeedsSpill(be))
            return null;
        var parts = new List<Action>();
        if (first > 0)
        {
            // The operands before the first string, added as values: the chain's left part up to there.
            var prefix = first == 1 ? operands[0] : adds[first - 2];
            parts.Add(() => EmitConcatPart(prefix));
        }
        for (int i = first; i < operands.Count; i++)
        {
            var operand = operands[i];
            parts.Add(() => EmitConcatPart(operand));
        }
        EmitConcat(parts);
        il.Emit(OpCodes.Newobj, R.ObjectValue);
        return Kind.Value;
    }

    /// <summary>The operands of a left-nested chain <c>a + b + c + …</c> in order, and its additions, innermost first.</summary>
    static List<Expression> AdditionOperands(BinaryExpression be, List<BinaryExpression> adds = null)
    {
        var operands = new List<Expression>();
        Expression e = be;
        while (e is BinaryExpression { Operator: Operator.Addition } add)
        {
            operands.Add(add.Right);
            adds?.Add(add);
            e = add.Left;
        }
        operands.Add(e);
        operands.Reverse();
        adds?.Reverse();
        return operands;
    }

    /// <summary>An operand of a string concatenation as its string: ToString(ToPrimitive(v)).</summary>
    void EmitConcatPart(Expression e)
    {
        switch (e)
        {
            case StringLiteral s:
                il.Emit(OpCodes.Ldstr, s.Value);
                return;
            case TemplateLiteral t:
                EmitTemplateString(t);
                return;
        }
        var kind = Emit(e);
        if (kind == Kind.Number)
        {
            il.Emit(OpCodes.Call, R.NumberToString);
            return;
        }
        Convert(kind, Kind.Value);
        Call(nameof(Op.ConcatPart));
    }

    int templateSites;

    /// <summary>The site an earlier method of this function made for the tagged template being emitted, when this one
    /// starts from its constants (a promotion, a cached method's fallback): the template object is the site's, so a
    /// new site would give the same source location a second object (test262's
    /// <c>cache-different-functions-same-site.js</c> under early promotion). Sites are matched by their order of
    /// emission, which the same function's emissions share.</summary>
    TemplateSite InheritedTemplateSite()
    {
        int wanted = templateSites++;
        for (int i = 0; i < inherited; i++)
            if (constants[i] is TemplateSite t && wanted-- == 0)
                return t;
        return null;
    }

    void EmitTaggedTemplate(TaggedTemplateExpression tt)
    {
        var quasi = tt.Quasi;
        var site = InheritedTemplateSite() ?? new TemplateSite(quasi.Quasis.Select(q => q.Value.Cooked).ToArray(), quasi.Quasis.Select(q => q.Value.Raw).ToArray());
        EmitCallee(tt.Tag, out var thisValue);
        il.Emit(OpCodes.Ldloc, thisValue);
        Free(thisValue);
        il.Emit(OpCodes.Ldc_I4, quasi.Expressions.Count + 1);
        il.Emit(OpCodes.Newarr, R.V);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldc_I4_0);
        EmitConstant(site);
        LoadRealm();
        Call(nameof(Op.GetTemplateObject));
        il.Emit(OpCodes.Stelem, R.V);
        for (int i = 0; i < quasi.Expressions.Count; i++)
        {
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldc_I4, i + 1);
            EmitValue(quasi.Expressions[i]);
            il.Emit(OpCodes.Stelem, R.V);
        }
        MarkCall(CallAt(tt.Tag));
        Call(nameof(Op.CallN));
    }

    void EmitArray(ArrayExpression ae)
    {
        if (TryEmitTemplate(ae))
            return;
        if (ae.Elements.Any(el => el is SpreadElement))
        {
            var list = Temp(typeof(List<JsValue>));
            Call(nameof(Op.NewValueList));
            il.Emit(OpCodes.Stloc, list);
            foreach (var element in ae.Elements)
                EmitListElement(list, element, holes: true);
            il.Emit(OpCodes.Ldloc, list);
            LoadRealm();
            Call(nameof(Op.ArrayFromList));
            Free(list);
            return;
        }
        LoadRealm();
        il.Emit(OpCodes.Ldc_I4, ae.Elements.Count);
        il.Emit(OpCodes.Newarr, R.V);
        for (int i = 0; i < ae.Elements.Count; i++)
        {
            var element = ae.Elements[i];
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldc_I4, i);
            if (element is null)
                il.Emit(OpCodes.Ldsfld, R.Hole);
            else
                EmitValue((Expression)element);
            il.Emit(OpCodes.Stelem, R.V);
        }
        Call(nameof(Op.NewArray));
    }

    // ---- literals of constants (Tech-Debt J42)

    /// <summary>Constants a literal holds, nested ones included, from which it is copied from a template rather than
    /// emitted: below it, its own IL costs less than the call.</summary>
    const int MinTemplateConstants = 16;

    /// <summary>A literal made only of constants, at least <see cref="MinTemplateConstants"/> of them, as a copy of its
    /// <see cref="LiteralTemplate"/>.</summary>
    bool TryEmitTemplate(Expression literal)
    {
        int constants = 0;
        if (!CountConstants(literal, ref constants) || constants < MinTemplateConstants)
            return false;
        EmitConstant(Template(literal));
        LoadRealm();
        Call(nameof(Op.FromTemplate));
        return true;
    }

    /// <summary>Whether <paramref name="e"/> is a constant or a literal of constants, counting them.</summary>
    static bool CountConstants(Node e, ref int count)
    {
        switch (e)
        {
            case null:
                count++;
                return true;
            case ArrayExpression a:
                foreach (var element in a.Elements)
                    if (!CountConstants(element, ref count))
                        return false;
                return true;
            case ObjectExpression o:
                foreach (var node in o.Properties)
                    if (node is not Property { Kind: PropertyKind.Init, Method: false, Computed: false, Shorthand: false } p
                        || StaticKey(p.Key, false) is not { } key || key == "__proto__" || p.Key is BigIntLiteral || !CountConstants(p.Value, ref count))
                        return false;
                return true;
            default:
                if (e is not Expression constant || ConstantOf(constant) is null)
                    return false;
                count++;
                return true;
        }
    }

    /// <summary>A constant expression's value, or null: a literal, <c>-n</c>, <c>!n</c> (minifiers' booleans) and
    /// <c>void n</c>.</summary>
    static JsValue? ConstantOf(Expression e) => e switch
    {
        NumericLiteral n => (JsValue?)new JsValue(n.Value),
        StringLiteral s => new JsValue(s.Value),
        BooleanLiteral b => b.Value ? JsValue.True : JsValue.False,
        NullLiteral => JsValue.Null,
        UnaryExpression { Operator: Operator.UnaryNegation, Argument: NumericLiteral n } and not UpdateExpression => new JsValue(-n.Value),
        UnaryExpression { Operator: Operator.LogicalNot, Argument: NumericLiteral n } and not UpdateExpression => n.Value == 0 || double.IsNaN(n.Value) ? JsValue.True : JsValue.False,
        UnaryExpression { Operator: Operator.Void, Argument: NumericLiteral or StringLiteral } and not UpdateExpression => JsValue.Undefined,
        _ => null,
    };

    /// <summary>The template of a literal <see cref="CountConstants"/> accepted.</summary>
    LiteralTemplate Template(Node literal)
    {
        List<Node> items = [];
        string[] keys = null;
        if (literal is ArrayExpression a)
            foreach (var element in a.Elements)
                items.Add(element);
        else
        {
            var properties = ((ObjectExpression)literal).Properties;
            keys = new string[properties.Count];
            for (int i = 0; i < properties.Count; i++)
            {
                var p = (Property)properties[i];
                keys[i] = StaticKey(p.Key, false);
                items.Add(p.Value);
            }
        }
        var values = new JsValue[items.Count];
        LiteralTemplate[] nested = null;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is null)
                values[i] = JsValue.Hole;
            else if (items[i] is ArrayExpression or ObjectExpression)
                (nested ??= new LiteralTemplate[items.Count])[i] = Template(items[i]);
            else
                values[i] = ConstantOf((Expression)items[i]).Value;
        }
        return new LiteralTemplate(unit.Realm, keys, values, nested);
    }

    /// <summary>Adds an element, a hole or a spread's values to a list of values held in <paramref name="list"/>.</summary>
    void EmitListElement(LocalBuilder list, Node element, bool holes)
    {
        il.Emit(OpCodes.Ldloc, list);
        if (element is null)
        {
            Call(nameof(Op.AddHole));
            return;
        }
        if (element is SpreadElement spread)
        {
            EmitValue(spread.Argument);
            LoadRealm();
            Call(nameof(Op.AddSpread));
            return;
        }
        EmitValue((Expression)element);
        Call(nameof(Op.AddValue));
    }

    static bool HasSpread(in NodeList<Expression> args)
    {
        foreach (var a in args)
            if (a is SpreadElement)
                return true;
        return false;
    }

    /// <summary>An argument list with spreads, as a <see cref="JsValue"/> array.</summary>
    void EmitSpreadArguments(in NodeList<Expression> args)
    {
        var list = Temp(typeof(List<JsValue>));
        Call(nameof(Op.NewValueList));
        il.Emit(OpCodes.Stloc, list);
        foreach (var a in args)
            EmitListElement(list, a, holes: false);
        il.Emit(OpCodes.Ldloc, list);
        Call(nameof(Op.ValueArray));
        Free(list);
    }

    /// <summary>A property key known at compile time, or null when it is computed.</summary>
    static string StaticKey(Expression key, bool computed) => computed ? key switch
    {
        StringLiteral s => s.Value,
        NumericLiteral n => Conversions.NumberToString(n.Value),
        _ => null,
    } : key switch
    {
        Identifier id => id.Name,
        StringLiteral s => s.Value,
        NumericLiteral n => Conversions.NumberToString(n.Value),
        BigIntLiteral b => b.Value.ToString(),
        _ => null,
    };

    /// <summary>Pushes a property key as an object (string or symbol): a constant, or the computed key converted.</summary>
    void EmitKey(Expression key, bool computed)
    {
        if (StaticKey(key, computed) is { } name)
            il.Emit(OpCodes.Ldstr, name);
        else
        {
            EmitValue(key);
            Call(nameof(Op.ToPropertyKey));
        }
    }

    void EmitObject(ObjectExpression oe)
    {
        if (TryEmitTemplate(oe))
            return;
        var obj = Temp(typeof(JsObject));
        EmitConstant(new AllocationSite(unit.Realm, oe.Properties.Count));
        Call(nameof(Op.NewObject));
        il.Emit(OpCodes.Stloc, obj);
        foreach (var node in oe.Properties)
        {
            if (node is SpreadElement spread)
            {
                il.Emit(OpCodes.Ldloc, obj);
                EmitValue(spread.Argument);
                Call(nameof(Op.SpreadInto));
                continue;
            }
            var p = (Property)node;
            string name = StaticKey(p.Key, p.Computed);
            if (p.Kind == PropertyKind.Init && !p.Method)
            {
                var value = (Expression)p.Value;
                if (!p.Computed && !p.Shorthand && name == "__proto__")
                {
                    il.Emit(OpCodes.Ldloc, obj);
                    EmitValue(value);
                    Call(nameof(Op.SetLiteralPrototype));
                }
                else if (name is not null && !p.Computed)
                {
                    il.Emit(OpCodes.Ldloc, obj);
                    EmitNamed(value, name);
                    EmitConstant(NewSite(name));
                    Call(nameof(Op.InitProperty));
                }
                else
                {
                    var key = Temp(typeof(object));
                    EmitKey(p.Key, p.Computed);
                    il.Emit(OpCodes.Stloc, key);
                    il.Emit(OpCodes.Ldloc, obj);
                    il.Emit(OpCodes.Ldloc, key);
                    if (value is FunctionExpression { Id: null } or ArrowFunctionExpression or ClassExpression { Id: null })
                        EmitNamedDynamic(value, key);
                    else
                        EmitValue(value);
                    Call(nameof(Op.InitComputed));
                    Free(key);
                }
                continue;
            }
            // Methods and accessors.
            var keyLocal = Temp(typeof(object));
            EmitKey(p.Key, p.Computed);
            il.Emit(OpCodes.Stloc, keyLocal);
            var method = (FunctionInfo)((Node)p.Value).UserData;
            il.Emit(OpCodes.Ldloc, obj);
            il.Emit(OpCodes.Ldloc, keyLocal);
            EmitMethodClosure(method, obj, keyLocal);
            if (p.Kind is PropertyKind.Get or PropertyKind.Set)
            {
                il.Emit(p.Kind == PropertyKind.Get ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ldc_I4_1);
                Call(nameof(Op.DefineAccessor));
            }
            else
                Call(nameof(Op.InitComputed));
            Free(keyLocal);
        }
        il.Emit(OpCodes.Ldloc, obj);
        il.Emit(OpCodes.Newobj, R.ObjectValue);
        Free(obj);
    }

    /// <summary>An anonymous function or class named by a key computed at run time.</summary>
    void EmitNamedDynamic(Expression value, LocalBuilder key)
    {
        void Name()
        {
            il.Emit(OpCodes.Ldloc, key);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Call, typeof(JsFunction).GetMethod(nameof(JsFunction.NameFor)));
            il.Emit(OpCodes.Newobj, R.ObjectValue);
        }
        switch (value)
        {
            case ClassExpression ce:
                EmitClass(ce, null, Name);
                return;
            default:
                EmitClosure((FunctionInfo)value.UserData, Name);
                return;
        }
    }

    // ---- closures

    /// <summary>A closure of <paramref name="child"/> over the current environment; <paramref name="name"/> pushes its name.</summary>
    void EmitClosure(FunctionInfo child, Action name)
    {
        EmitConstant(child.Code);
        EmitParentEnvironment();
        if (child.IsArrow)
        {
            il.Emit(OpCodes.Ldarg_0);
            name();
            Call(nameof(Op.MakeArrow));
        }
        else
        {
            LoadRealm();
            name();
            Call(nameof(Op.MakeFunction));
        }
    }

    void EmitClosure(FunctionInfo child, JsValue name) => EmitClosure(child, () => EmitString(name.AsString));

    /// <summary>A method, getter or setter with <paramref name="home"/> (a JsObject local) and key (an object local).</summary>
    void EmitMethodClosure(FunctionInfo method, LocalBuilder home, LocalBuilder key)
    {
        EmitConstant(method.Code);
        EmitParentEnvironment();
        LoadRealm();
        il.Emit(OpCodes.Ldloc, home);
        il.Emit(OpCodes.Ldloc, key);
        Call(nameof(Op.MakeMethod));
    }

    // ---- optional chains

    /// <summary>Where an optional link whose base is nullish jumps, with that base on the stack.</summary>
    Label chainNull;

    Kind EmitChain(ChainExpression chain)
    {
        var savedNull = chainNull;
        chainNull = il.DefineLabel();
        var end = il.DefineLabel();
        EmitValue(chain.Expression);
        il.Emit(OpCodes.Br, end);
        il.MarkLabel(chainNull);
        il.Emit(OpCodes.Pop);
        Undefined();
        il.MarkLabel(end);
        chainNull = savedNull;
        return Kind.Value;
    }

    /// <summary>An optional link (<c>?.</c>): the chain is undefined if the value on the stack is null or undefined.</summary>
    void EmitChainCheck()
    {
        il.Emit(OpCodes.Dup);
        Call(nameof(Op.IsNullish));
        il.Emit(OpCodes.Brtrue, chainNull);
    }

    // ---- members

    /// <summary>The value of a private name binding as a <see cref="PrivateName"/>.</summary>
    void EmitPrivateName(Node privateIdentifier)
    {
        LoadBinding((Binding)privateIdentifier.UserData, checkTdz: false);
        il.Emit(OpCodes.Ldfld, R.O);
        il.Emit(OpCodes.Castclass, typeof(PrivateName));
    }

    void EmitHome()
    {
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, R.FunctionHome);
    }

    void EmitMemberGet(MemberExpression me)
    {
        if (me.Object is Super sup)
        {
            EmitHome();
            EmitThis((Binding)sup.UserData);
            EmitKey(me.Property, me.Computed);
            Call(nameof(Op.SuperGet));
            return;
        }
        if (ThisMember(me) is { } thisName)
        {
            EmitThisGet(me, thisName);
            return;
        }
        EmitValue(me.Object);
        if (me.Optional)
            EmitChainCheck();
        if (me.Computed && NeedsSpill(me.Property))
        {
            // a?.[await k]: the key is evaluated only past the check, with the stack empty.
            var target = Temp(typeof(JsValue));
            var key = Temp(typeof(JsValue));
            il.Emit(OpCodes.Stloc, target);
            EmitValue(me.Property);
            il.Emit(OpCodes.Stloc, key);
            il.Emit(OpCodes.Ldloc, target);
            il.Emit(OpCodes.Ldloc, key);
            Call(nameof(Op.GetElement));
            Free(target);
            Free(key);
            return;
        }
        EmitMemberGetOnStack(me);
    }

    /// <summary><c>this.name</c> through the object checked at entry; a strict function's <c>this</c> that is not an
    /// object takes the ordinary read.</summary>
    void EmitThisGet(MemberExpression me, string name)
    {
        var site = NewSite(name, Pos(me.Property));
        var end = il.DefineLabel();
        var generic = il.DefineLabel();
        if (!thisIsObject)
        {
            il.Emit(OpCodes.Ldloc, thisObject);
            il.Emit(OpCodes.Brfalse, generic);
        }
        il.Emit(OpCodes.Ldloc, thisObject);
        EmitConstant(site);
        Call(nameof(Op.GetNamedObject));
        if (thisIsObject)
            return;
        il.Emit(OpCodes.Br, end);
        il.MarkLabel(generic);
        EmitValue(me.Object);
        EmitConstant(site);
        Call(nameof(Op.GetNamed));
        il.MarkLabel(end);
    }

    /// <summary>The member read with its object already on the stack.</summary>
    void EmitMemberGetOnStack(MemberExpression me)
    {
        if (me.Property is PrivateIdentifier pid)
        {
            EmitPrivateName(pid);
            Call(nameof(Op.GetPrivate));
            return;
        }
        string name = StaticKey(me.Property, me.Computed);
        if (name is not null && !Conversions.TryGetArrayIndex(name, out _))
        {
            EmitConstant(NewSite(name, Pos(me.Property)));
            Call(name == "length" ? nameof(Op.GetLength) : nameof(Op.GetNamed));
            return;
        }
        EmitValue(me.Property);
        Call(nameof(Op.GetElement));
    }

    // ---- calls

    /// <summary>Pushes the function to call and leaves its <c>this</c> in a temporary (the caller frees it).</summary>
    void EmitCallee(Expression callee, out LocalBuilder thisValue)
    {
        thisValue = Temp(typeof(JsValue));
        if (callee is MemberExpression me)
        {
            if (me.Object is Super sup)
            {
                EmitThis((Binding)sup.UserData);
                il.Emit(OpCodes.Stloc, thisValue);
                EmitHome();
                il.Emit(OpCodes.Ldloc, thisValue);
                EmitKey(me.Property, me.Computed);
                Call(nameof(Op.SuperGet));
                return;
            }
            EmitValue(me.Object);
            if (me.Optional)
                EmitChainCheck();
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Stloc, thisValue);
            EmitMemberGetOnStack(me);
            return;
        }
        if (callee is ChainExpression { Expression: MemberExpression { Object: not Super } chained })
        {
            // (a?.b)(): the chain's member keeps its object as this.
            var savedNull = chainNull;
            chainNull = il.DefineLabel();
            var end = il.DefineLabel();
            Undefined();
            il.Emit(OpCodes.Stloc, thisValue);
            EmitValue(chained.Object);
            if (chained.Optional)
                EmitChainCheck();
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Stloc, thisValue);
            EmitMemberGetOnStack(chained);
            il.Emit(OpCodes.Br, end);
            il.MarkLabel(chainNull);
            il.Emit(OpCodes.Pop);
            Undefined();
            il.MarkLabel(end);
            chainNull = savedNull;
            return;
        }
        if (callee is Identifier dynamic && DynamicChain(dynamic.UserData as Binding) is not null)
        {
            // A name found on a with object is called with that object as this (WithBaseObject).
            var r = EvaluateReference(dynamic);
            Convert(ReadReference(r), Kind.Value);
            il.Emit(OpCodes.Ldloc, r.Holder);
            Call(nameof(Op.DynamicThis));
            il.Emit(OpCodes.Stloc, thisValue);
            FreeReference(r);
            return;
        }
        EmitValue(callee);
        Undefined();
        il.Emit(OpCodes.Stloc, thisValue);
    }

    void EmitArguments(in NodeList<Expression> args)
    {
        if (args.Count <= FunctionCode.MaxRegisterParameters && !HasSpread(args))
        {
            foreach (var a in args)
                EmitValue(a);
            return;
        }
        EmitArgumentArray(args);
    }

    void EmitArgumentArray(in NodeList<Expression> args)
    {
        if (HasSpread(args))
        {
            EmitSpreadArguments(args);
            return;
        }
        il.Emit(OpCodes.Ldc_I4, args.Count);
        il.Emit(OpCodes.Newarr, R.V);
        for (int i = 0; i < args.Count; i++)
        {
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldc_I4, i);
            EmitValue(args[i]);
            il.Emit(OpCodes.Stelem, R.V);
        }
    }

    static string CallOp(in NodeList<Expression> args) => HasSpread(args) ? nameof(Op.CallN) : CallOp(args.Count);

    static string CallOp(int count) => count switch
    {
        0 => nameof(Op.Call0), 1 => nameof(Op.Call1), 2 => nameof(Op.Call2), 3 => nameof(Op.Call3),
        4 => nameof(Op.Call4), 5 => nameof(Op.Call5), 6 => nameof(Op.Call6), _ => nameof(Op.CallN),
    };

    void EmitCall(CallExpression ce)
    {
        if (ce.Callee is Super)
        {
            EmitSuperCall(ce);
            return;
        }
        if (!ce.Optional && TryEmitDirectCall(ce))
            return;
        if (ce.Callee is Identifier { UserData: null, Name: "eval" } evalName && !ce.Optional)
        {
            EmitIdentifier(evalName);
            EmitArgumentArray(ce.Arguments);
            il.Emit(strict ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
            EmitConstant(new EvalSite { Unit = unit, Scope = info.EvalSites?.GetValueOrDefault(ce, scope) ?? scope, Function = info, Strict = strict, Position = ce.Start });
            EmitParentEnvironment();
            il.Emit(OpCodes.Ldarg_0);
            EmitConstant(unit.Referrer);
            LoadRealm();
            MarkCall(ce.Callee);
            Call(nameof(Op.CallEval));
            return;
        }
        var args = ce.Arguments;
        // o.m(pure args): the method read and the call in one runtime helper.
        if (!ce.Optional && ce.Callee is MemberExpression { Object: not Super, Computed: false, Property: Identifier pname, Optional: false } m && args.Count <= 3 && AllPure(args))
        {
            EmitValue(m.Object);
            EmitConstant(NewSite(pname.Name, Pos(pname)));
            EmitArguments(args);
            MarkCall(pname);
            Call(args.Count switch { 0 => nameof(Op.CallMethod0), 1 => nameof(Op.CallMethod1), 2 => nameof(Op.CallMethod2), _ => nameof(Op.CallMethod3) });
            return;
        }
        EmitCallee(ce.Callee, out var thisValue);
        if (ce.Optional)
            EmitChainCheck();
        il.Emit(OpCodes.Ldloc, thisValue);
        Free(thisValue);
        EmitArguments(args);
        MarkCall(CallAt(ce.Callee));
        Call(CallOp(args));
    }

    static bool AllPure(in NodeList<Expression> args)
    {
        foreach (var a in args)
            if (!IsPure(a))
                return false;
        return true;
    }

    /// <summary>Whether <paramref name="target"/> can be called directly from here: emitted (now, if the budget allows)
    /// and taking its arguments as IL arguments.</summary>
    bool PrepareDirectTarget(FunctionInfo target, CallExpression ce)
    {
        if (target.Kind != FunctionKind.Normal || target.IsSuspending || ce.Arguments.Any(a => a is SpreadElement))
            return false;
        // A cached method is called through its delegate, never emitted again, but its call is still emitted from the
        // callee's analysis: a function the fallback has not parsed yet has no parameters until it is (J27).
        if (unit.HasCachedMethod(target))
            return (target.Lazy is null || unit.TryPrepare(target)) && !target.UsesArgumentArray;
        // Only a tier-0 method already made: one still being emitted (a hot root's direct call back into the batch
        // that emits it) has no constants yet, and promoting it would reset the bindings its emission is using.
        if (target.Tier0 && target.RuntimeMethod is not null && unit.Promoting && unit.PromotionBudget > 0)
        {
            unit.PromotionBudget--;
            unit.Promote(target.Code);
        }
        if (target.Method is null)
        {
            if (unit.DirectCallBudget <= 0)
                return false;
            unit.DirectCallBudget--;
            if (target.Lazy is not null && !unit.TryPrepare(target))
                return false;
            if (target.UsesArgumentArray)
                return false;
            unit.Emit(target);
        }
        return !target.UsesArgumentArray;
    }

    /// <summary>A call to a function declaration never reassigned: an IL <c>call</c> of its method (Browser-Plan §4.1).
    /// A top-level declaration is a global property any script may change, so that call is guarded by the code of the
    /// closure the global holds, with the ordinary call as the fallback.</summary>
    bool TryEmitDirectCall(CallExpression ce)
    {
        // A runtime-async body is a MethodBuilder's: it cannot refer to a DynamicMethod.
        if (!unit.Options.DirectCalls || runtimeAsync)
            return false;
        if (ce.Callee is Identifier dynamicCallee && DynamicChain(dynamicCallee.UserData as Binding) is not null)
            return false;
        if (ce.Callee is Identifier { UserData: null } global && unit.TopLevelFunctions.TryGetValue(global.Name, out var top))
            return TryEmitGuardedDirectCall(ce, global.Name, top);
        if (ce.Callee is not Identifier { UserData: Binding { Kind: BindingKind.Function, Writes: null, Reassigned: false, Function: { } target } b })
            return false;
        if (!PrepareDirectTarget(target, ce))
            return false;
        if (InlineBody(target) is { } body)
        {
            var args = EvaluateArguments(ce, target);
            MarkCall(ce.Callee);
            Convert(EmitInlined(target, body, args), Kind.Value);
            FreeArguments(args);
            return true;
        }
        var cross = CrossKind(target);
        if (cross == Cross.None)
            return false;
        EmitDirectPrefix(target, cross);
        LoadBinding(b);
        il.Emit(OpCodes.Ldfld, R.O);
        il.Emit(OpCodes.Castclass, typeof(ScriptFunction));
        Undefined();
        il.Emit(OpCodes.Ldnull);
        int count = target.Parameters.Count;
        for (int i = 0; i < ce.Arguments.Count; i++)
        {
            EmitValue(ce.Arguments[i]);
            if (i >= count)
                il.Emit(OpCodes.Pop);
        }
        for (int i = ce.Arguments.Count; i < count; i++)
            Undefined();
        MarkCall(ce.Callee);
        EmitDirectInvoke(target, cross);
        return true;
    }

    enum Cross { Direct, Cell, None }

    /// <summary>How a direct call reaches <paramref name="target"/>: a plain <c>call</c> where the method can name its
    /// method (an optimised method an optimised one, a tier-0 method one of its own batch); otherwise through the
    /// function's current delegate, which follows a later promotion (J22).</summary>
    /// <remarks>A tier-0 method calls a function with loops through its delegate: a caller run a few times is never
    /// promoted, and would keep its callee's hot loops at tier 0 (J23: a benchmark's <c>runIteration</c>).</remarks>
    Cross CrossKind(FunctionInfo target) => info.Tier0
        ? unit.SameBatch(target) && !CompilationUnit.HasLoops(target) ? Cross.Direct : Cross.Cell
        : !target.Tier0 && target.Method is DynamicMethod ? Cross.Direct : Cross.Cell;

    /// <summary>Before the callee and arguments: a cell call's delegate.</summary>
    void EmitDirectPrefix(FunctionInfo target, Cross cross)
    {
        if (cross != Cross.Cell)
            return;
        EmitConstant(target.Code);
        il.Emit(OpCodes.Ldfld, R.CodeDelegate);
        il.Emit(OpCodes.Call, R.UnsafeAs(R.DelegateType(target.Code.Signature)));
    }

    void EmitDirectInvoke(FunctionInfo target, Cross cross)
    {
        if (cross == Cross.Cell)
            il.Emit(OpCodes.Callvirt, R.DelegateType(target.Code.Signature).GetMethod("Invoke"));
        else
            il.Emit(OpCodes.Call, target.Method);
    }

    // ---- inlining small known callees (Browser-Plan §4.1: the JIT never inlines one DynamicMethod into another)

    /// <summary>Arguments substituted for an inlined callee's parameters, each in a temporary of its natural kind.</summary>
    Dictionary<Binding, (LocalBuilder Local, Kind Kind)> inlined;

    /// <summary>
    /// The body of a callee small enough to inline: a function whose body is one <c>return</c> of an expression of at
    /// most 40 nodes, reading only its own parameters (never captured), globals and literals, with no <c>this</c>,
    /// <c>arguments</c>, nested functions, assignments or <c>delete</c>. Calls inside it stay calls. Null otherwise.
    /// </summary>
    Expression InlineBody(FunctionInfo target)
    {
        if (inlined is not null || target.Kind != FunctionKind.Normal || target.Node is not IFunction { Body: FunctionBody fb } || fb.Body.Count != 1 || fb.Body[0] is not ReturnStatement { Argument: { } e })
            return null;
        if (target.Children.Count > 0 || target.Arguments is not null || target.NewTarget is not null || target.This?.References is not null)
            return null;
        // The arguments stand for the parameters as given: a default, a pattern or a rest would be skipped.
        if (((IFunction)target.Node).Params.Any(p => p is not Identifier))
            return null;
        if (target.Parameters.Any(p => p.Captured) || target.Parameters.Distinct().Count() != target.Parameters.Count)
            return null;
        int nodes = 0;
        bool ok = true;
        void Check(Node n)
        {
            if (n is null || !ok)
                return;
            if (++nodes > 40)
                ok = false;
            switch (n)
            {
                case Identifier { UserData: Binding b } when b.Kind != BindingKind.Parameter || !target.Parameters.Contains(b):
                case AssignmentExpression or UpdateExpression or FunctionExpression or ArrowFunctionExpression or ClassExpression
                    or ThisExpression or Super or MetaProperty or TemplateLiteral or TaggedTemplateExpression or ObjectExpression
                    or ArrayExpression or RegExpLiteral or SequenceExpression or ChainExpression or SpreadElement or YieldExpression or AwaitExpression:
                case UnaryExpression { Operator: Operator.Delete }:
                    ok = false;
                    return;
            }
            foreach (var c in n.ChildNodes)
                Check(c);
        }
        Check(e);
        return ok ? e : null;
    }

    /// <summary>The call's arguments in temporaries, in order, as many as the callee's parameters (extra ones evaluated
    /// and dropped, missing ones undefined).</summary>
    LocalBuilder[] EvaluateArguments(CallExpression ce, FunctionInfo target)
    {
        int count = target.Parameters.Count;
        var temps = new LocalBuilder[count];
        for (int i = 0; i < ce.Arguments.Count; i++)
        {
            var k = Emit(ce.Arguments[i]);
            if (i >= count)
            {
                il.Emit(OpCodes.Pop);
                continue;
            }
            if (k == Kind.Bool)
            {
                Convert(k, Kind.Value);
                k = Kind.Value;
            }
            temps[i] = Temp(k == Kind.Number ? typeof(double) : typeof(JsValue));
            il.Emit(OpCodes.Stloc, temps[i]);
        }
        for (int i = ce.Arguments.Count; i < count; i++)
        {
            temps[i] = Temp(typeof(JsValue));
            Undefined();
            il.Emit(OpCodes.Stloc, temps[i]);
        }
        return temps;
    }

    void FreeArguments(LocalBuilder[] temps)
    {
        foreach (var t in temps)
            Free(t);
    }

    Kind EmitInlined(FunctionInfo target, Expression body, LocalBuilder[] args)
    {
        inlined = [];
        for (int i = 0; i < args.Length; i++)
            inlined[target.Parameters[i]] = (args[i], args[i].LocalType == typeof(double) ? Kind.Number : Kind.Value);
        var kind = Emit(body);
        inlined = null;
        return kind;
    }

    void LoadArgumentValue(LocalBuilder t)
    {
        il.Emit(OpCodes.Ldloc, t);
        if (t.LocalType == typeof(double))
            il.Emit(OpCodes.Newobj, R.NumberValue);
    }

    bool TryEmitGuardedDirectCall(CallExpression ce, string name, FunctionInfo target)
    {
        if (!PrepareDirectTarget(target, ce))
            return false;
        if (InlineBody(target) is { } body)
        {
            EmitGuardedInline(ce, name, target, body);
            return true;
        }
        var cross = CrossKind(target);
        if (cross == Cross.None)
            return false;
        var callee = Temp(typeof(JsValue));
        var function = Temp(typeof(ScriptFunction));
        EmitConstant(new GlobalSite(name, strict, Pos(ce.Callee)));
        LoadRealm();
        Call(nameof(Op.GetGlobal));
        il.Emit(OpCodes.Stloc, callee);
        var args = new LocalBuilder[ce.Arguments.Count];
        for (int i = 0; i < args.Length; i++)
        {
            args[i] = Temp(typeof(JsValue));
            EmitValue(ce.Arguments[i]);
            il.Emit(OpCodes.Stloc, args[i]);
        }
        MarkCall(ce.Callee);
        var slow = il.DefineLabel();
        var end = il.DefineLabel();
        il.Emit(OpCodes.Ldloc, callee);
        il.Emit(OpCodes.Ldfld, R.O);
        il.Emit(OpCodes.Isinst, typeof(ScriptFunction));
        il.Emit(OpCodes.Stloc, function);
        il.Emit(OpCodes.Ldloc, function);
        il.Emit(OpCodes.Brfalse, slow);
        il.Emit(OpCodes.Ldloc, function);
        il.Emit(OpCodes.Ldfld, R.CodeOfFunction);
        EmitConstant(target.Code);
        il.Emit(OpCodes.Bne_Un, slow);
        EmitDirectPrefix(target, cross);
        il.Emit(OpCodes.Ldloc, function);
        Undefined();
        il.Emit(OpCodes.Ldnull);
        int count = target.Parameters.Count;
        for (int i = 0; i < count; i++)
        {
            if (i < args.Length)
                il.Emit(OpCodes.Ldloc, args[i]);
            else
                Undefined();
        }
        EmitDirectInvoke(target, cross);
        il.Emit(OpCodes.Br, end);
        il.MarkLabel(slow);
        il.Emit(OpCodes.Ldloc, callee);
        Undefined();
        if (args.Length <= FunctionCode.MaxRegisterParameters)
        {
            foreach (var a in args)
                il.Emit(OpCodes.Ldloc, a);
        }
        else
        {
            il.Emit(OpCodes.Ldc_I4, args.Length);
            il.Emit(OpCodes.Newarr, R.V);
            for (int i = 0; i < args.Length; i++)
            {
                il.Emit(OpCodes.Dup);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldloc, args[i]);
                il.Emit(OpCodes.Stelem, R.V);
            }
        }
        Call(CallOp(args.Length));
        il.MarkLabel(end);
        foreach (var a in args)
            Free(a);
        Free(callee);
        Free(function);
        return true;
    }

    /// <summary>A guarded inline: the callee's body where the global still holds a closure of its code, the ordinary
    /// call otherwise.</summary>
    void EmitGuardedInline(CallExpression ce, string name, FunctionInfo target, Expression body)
    {
        var callee = Temp(typeof(JsValue));
        var function = Temp(typeof(ScriptFunction));
        EmitConstant(new GlobalSite(name, strict, Pos(ce.Callee)));
        LoadRealm();
        Call(nameof(Op.GetGlobal));
        il.Emit(OpCodes.Stloc, callee);
        var args = EvaluateArguments(ce, target);
        MarkCall(ce.Callee);
        var slow = il.DefineLabel();
        var end = il.DefineLabel();
        il.Emit(OpCodes.Ldloc, callee);
        il.Emit(OpCodes.Ldfld, R.O);
        il.Emit(OpCodes.Isinst, typeof(ScriptFunction));
        il.Emit(OpCodes.Stloc, function);
        il.Emit(OpCodes.Ldloc, function);
        il.Emit(OpCodes.Brfalse, slow);
        il.Emit(OpCodes.Ldloc, function);
        il.Emit(OpCodes.Ldfld, R.CodeOfFunction);
        EmitConstant(target.Code);
        il.Emit(OpCodes.Bne_Un, slow);
        Convert(EmitInlined(target, body, args), Kind.Value);
        il.Emit(OpCodes.Br, end);
        il.MarkLabel(slow);
        il.Emit(OpCodes.Ldloc, callee);
        Undefined();
        if (args.Length <= FunctionCode.MaxRegisterParameters)
        {
            foreach (var a in args)
                LoadArgumentValue(a);
        }
        else
        {
            il.Emit(OpCodes.Ldc_I4, args.Length);
            il.Emit(OpCodes.Newarr, R.V);
            for (int i = 0; i < args.Length; i++)
            {
                il.Emit(OpCodes.Dup);
                il.Emit(OpCodes.Ldc_I4, i);
                LoadArgumentValue(args[i]);
                il.Emit(OpCodes.Stelem, R.V);
            }
        }
        Call(CallOp(args.Length));
        il.MarkLabel(end);
        FreeArguments(args);
        Free(callee);
        Free(function);
    }

    /// <summary>The operand of the <c>throw</c> being emitted, when a <c>new</c>: an Error constructor it runs leaves the
    /// stack to the exception (Realm.NextErrorThrown), which the store after it withdraws if none did.</summary>
    NewExpression thrownNew;

    void EmitNew(NewExpression ne)
    {
        bool thrownNext = ne == thrownNew;
        if (thrownNext)
            thrownNew = null;
        EmitValue(ne.Callee);
        int n = ne.Arguments.Count;
        bool registers = n <= 3 && !HasSpread(ne.Arguments);
        if (registers)
            EmitArguments(ne.Arguments);
        else
            EmitArgumentArray(ne.Arguments);
        MarkCall(ne);
        if (thrownNext)
            SetNextErrorThrown(true);
        Call(registers ? n switch { 0 => nameof(Op.New0), 1 => nameof(Op.New1), 2 => nameof(Op.New2), _ => nameof(Op.New3) } : nameof(Op.New));
        if (thrownNext)
            SetNextErrorThrown(false);
    }

    void SetNextErrorThrown(bool value)
    {
        LoadRealm();
        il.Emit(value ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Stfld, R.NextErrorThrown);
    }

    void EmitSuperCall(CallExpression ce)
    {
        var thisBinding = (Binding)ce.Callee.UserData;
        var owner = thisBinding.Scope.Function;
        il.Emit(OpCodes.Ldarg_0);
        if (info.IsArrow)
            il.Emit(OpCodes.Ldfld, R.FunctionOuter);
        LoadBinding(owner.NewTarget);
        il.Emit(OpCodes.Ldfld, R.O);
        il.Emit(OpCodes.Castclass, typeof(JsObject));
        LoadBinding(thisBinding, checkTdz: false);
        EmitArgumentArray(ce.Arguments);
        MarkCall(ce.Callee);
        Call(nameof(Op.SuperCall));
        il.Emit(OpCodes.Dup);
        StoreBinding(thisBinding, Kind.Value);
    }

    // ---- operators

    Kind EmitUnary(UnaryExpression ue)
    {
        switch (ue.Operator)
        {
            case Operator.UnaryNegation when !IsNumeric(ue.Argument):
                EmitValue(ue.Argument);
                Call(nameof(Op.Negate));
                return Kind.Value;
            case Operator.UnaryNegation:
                EmitNumber(ue.Argument);
                il.Emit(OpCodes.Neg);
                return Kind.Number;
            case Operator.UnaryPlus:
                EmitNumber(ue.Argument);
                return Kind.Number;
            case Operator.LogicalNot:
                EmitBool(ue.Argument);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ceq);
                return Kind.Bool;
            case Operator.BitwiseNot when !IsNumeric(ue.Argument):
                EmitValue(ue.Argument);
                Call(nameof(Op.BitNot));
                return Kind.Value;
            case Operator.BitwiseNot:
                EmitInt32(ue.Argument);
                il.Emit(OpCodes.Not);
                il.Emit(OpCodes.Conv_R8);
                return Kind.Number;
            case Operator.Void:
                EmitDiscard(ue.Argument);
                Undefined();
                return Kind.Value;
            case Operator.TypeOf:
                EmitTypeOfOperand(ue.Argument);
                Call(nameof(Op.TypeOf));
                return Kind.Value;
            case Operator.Delete:
                return EmitDelete(ue.Argument);
        }
        throw new NotSupportedException("unary " + ue.Operator);
    }

    /// <summary>The value <c>typeof</c> classifies: an unresolvable name gives undefined rather than throwing.</summary>
    void EmitTypeOfOperand(Expression argument)
    {
        if (argument is Identifier tid && DynamicChain(tid.UserData as Binding) is { } typeofChain)
        {
            var holder = EmitResolveHolder(typeofChain, tid.Name);
            var isStatic = il.DefineLabel();
            var end = il.DefineLabel();
            EmitBranchIfStatic(holder, isStatic);
            il.Emit(OpCodes.Ldloc, holder);
            il.Emit(OpCodes.Ldstr, tid.Name);
            il.Emit(OpCodes.Ldc_I4_0);
            Call(nameof(Op.DynamicGet));
            il.Emit(OpCodes.Br, end);
            il.MarkLabel(isStatic);
            if (tid.UserData is Binding tb)
                Convert(LoadBinding(tb), Kind.Value);
            else
            {
                EmitConstant(new GlobalSite(tid.Name, strict));
                LoadRealm();
                Call(nameof(Op.GetGlobalForTypeof));
            }
            il.MarkLabel(end);
            Free(holder);
        }
        else if (argument is Identifier { UserData: null } gid && gid.Name is not ("undefined" or "NaN" or "Infinity"))
        {
            EmitConstant(new GlobalSite(gid.Name, strict));
            LoadRealm();
            Call(nameof(Op.GetGlobalForTypeof));
        }
        else
            EmitValue(argument);
    }

    /// <summary>The operand of <paramref name="e"/> if it is a <c>typeof</c>.</summary>
    static Expression TypeOfArgument(Expression e) => e is UnaryExpression { Operator: Operator.TypeOf } u ? u.Argument : null;

    /// <summary>The <see cref="Operators.TypeTag"/> a string literal names (-1: a string typeof never gives), or null
    /// for anything but a string literal.</summary>
    static int? TypeTagOf(Expression e) => e is StringLiteral { Value: var name } ? Array.IndexOf(Operators.TypeOfNames, name) : null;

    /// <summary><c>typeof a == typeof b</c> and <c>typeof a === "name"</c> (either way round, any of the four equality
    /// operators): the typeofs compared as numbers. hash-map's <c>equals</c> spent its time making and comparing them.</summary>
    bool TryEmitTypeOfComparison(BinaryExpression be)
    {
        var left = TypeOfArgument(be.Left);
        var right = TypeOfArgument(be.Right);
        if (left is not null && right is not null)
        {
            EmitTypeOfOperand(left);
            Call(nameof(Op.TypeTag));
            EmitTypeOfOperand(right);
            Call(nameof(Op.TypeTag));
            il.Emit(OpCodes.Ceq);
            return true;
        }
        var operand = left ?? right;
        if (operand is null || TypeTagOf(left is not null ? be.Right : be.Left) is not { } tag)
            return false;
        EmitTypeOfOperand(operand);
        Call(nameof(Op.TypeTag));
        il.Emit(OpCodes.Ldc_I4, tag);
        il.Emit(OpCodes.Ceq);
        return true;
    }

    Kind EmitDelete(Expression target)
    {
        switch (target)
        {
            case ChainExpression chain:
            {
                var savedNull = chainNull;
                chainNull = il.DefineLabel();
                var end = il.DefineLabel();
                var k = EmitDelete(chain.Expression);
                Convert(k, Kind.Bool);
                il.Emit(OpCodes.Br, end);
                il.MarkLabel(chainNull);
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Ldc_I4_1);
                il.MarkLabel(end);
                chainNull = savedNull;
                return Kind.Bool;
            }
            case MemberExpression { Optional: true } om:
            {
                EmitValue(om.Object);
                EmitChainCheck();
                if (StaticKey(om.Property, om.Computed) is { } oname)
                    il.Emit(OpCodes.Ldstr, oname);
                else
                {
                    EmitValue(om.Property);
                    Call(nameof(Op.ToPropertyKey));
                }
                il.Emit(strict ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                Call(nameof(Op.DeleteMember));
                return Kind.Bool;
            }
            case MemberExpression { Object: Super }:
                il.Emit(OpCodes.Ldstr, "Unsupported reference to 'super'");
                Call(nameof(Op.ThrowSuperDelete));
                il.Emit(OpCodes.Ldc_I4_0);
                return Kind.Bool;
            case MemberExpression me when StaticKey(me.Property, me.Computed) is { } name:
                EmitValue(me.Object);
                il.Emit(OpCodes.Ldstr, name);
                il.Emit(strict ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                Call(nameof(Op.DeleteMember));
                return Kind.Bool;
            case MemberExpression me:
                EmitValue(me.Object);
                EmitValue(me.Property);
                il.Emit(strict ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                Call(nameof(Op.DeleteElement));
                return Kind.Bool;
            case Identifier did when DynamicChain(did.UserData as Binding) is { } deleteChain:
            {
                var holder = EmitResolveHolder(deleteChain, did.Name);
                var isStatic = il.DefineLabel();
                var end = il.DefineLabel();
                EmitBranchIfStatic(holder, isStatic);
                il.Emit(OpCodes.Ldloc, holder);
                il.Emit(OpCodes.Ldstr, did.Name);
                Call(nameof(Op.DynamicDelete));
                il.Emit(OpCodes.Br, end);
                il.MarkLabel(isStatic);
                if (did.UserData is null)
                {
                    il.Emit(OpCodes.Ldstr, did.Name);
                    LoadRealm();
                    Call(nameof(Op.DeleteGlobal));
                }
                else
                    il.Emit(OpCodes.Ldc_I4_0);
                il.MarkLabel(end);
                Free(holder);
                return Kind.Bool;
            }
            case Identifier { UserData: null } id:
                il.Emit(OpCodes.Ldstr, id.Name);
                LoadRealm();
                Call(nameof(Op.DeleteGlobal));
                return Kind.Bool;
            case Identifier:
                il.Emit(OpCodes.Ldc_I4_0);
                return Kind.Bool;
            default:
                EmitDiscard(target);
                il.Emit(OpCodes.Ldc_I4_1);
                return Kind.Bool;
        }
    }

    void EmitInt32(Expression e)
    {
        var k = Emit(e);
        if (k == Kind.Value)
            Call(nameof(Op.ToInt32));
        else
        {
            Convert(k, Kind.Number);
            il.Emit(OpCodes.Call, R.DoubleToInt32);
        }
    }

    /// <summary>Both operands as doubles, converted in order after both are evaluated (ApplyStringOrNumericBinaryOperator).</summary>
    void EmitNumericOperands(Expression left, Expression right)
    {
        var lk = Emit(left);
        if (lk != Kind.Value)
        {
            Convert(lk, Kind.Number);
            EmitNumber(right);
            return;
        }
        var rk = Emit(right);
        if (rk != Kind.Value)
        {
            Convert(rk, Kind.Number);
            var t = Temp(typeof(double));
            il.Emit(OpCodes.Stloc, t);
            Call(nameof(Op.ToNumber));
            il.Emit(OpCodes.Ldloc, t);
            Free(t);
            return;
        }
        var tv = Temp(typeof(JsValue));
        il.Emit(OpCodes.Stloc, tv);
        Call(nameof(Op.ToNumber));
        il.Emit(OpCodes.Ldloc, tv);
        Call(nameof(Op.ToNumber));
        Free(tv);
    }

    /// <summary>The two doubles on the stack as int32s, left then right.</summary>
    void ToInt32Pair()
    {
        il.Emit(OpCodes.Call, R.DoubleToInt32);
        var t = Temp(typeof(int));
        il.Emit(OpCodes.Stloc, t);
        il.Emit(OpCodes.Call, R.DoubleToInt32);
        il.Emit(OpCodes.Ldloc, t);
        Free(t);
    }

    Kind EmitBinary(BinaryExpression be)
    {
        switch (be.Operator)
        {
            case Operator.Addition:
                if (IsNumeric(be.Left) && IsNumeric(be.Right))
                {
                    EmitNumber(be.Left);
                    EmitNumber(be.Right);
                    il.Emit(OpCodes.Add);
                    return Kind.Number;
                }
                if (TryEmitConcatChain(be) is { } chain)
                    return chain;
                EmitValue(be.Left);
                EmitValue(be.Right);
                Call(nameof(Op.Add));
                return Kind.Value;
            case var op when IsNumericOperator(op) && !IsNumeric(be.Left) && !IsNumeric(be.Right):
                EmitValue(be.Left);
                EmitValue(be.Right);
                Call(GenericOperator(op));
                return Kind.Value;
            case Operator.Subtraction:
            case Operator.Multiplication:
            case Operator.Division:
            case Operator.Remainder:
            case Operator.Exponentiation:
                EmitNumericOperands(be.Left, be.Right);
                ArithmeticOp(be.Operator);
                return Kind.Number;
            case Operator.BitwiseAnd:
            case Operator.BitwiseOr:
            case Operator.BitwiseXor:
            case Operator.LeftShift:
            case Operator.RightShift:
            case Operator.UnsignedRightShift:
                EmitNumericOperands(be.Left, be.Right);
                ToInt32Pair();
                return BitwiseOp(be.Operator);
            case Operator.LessThan:
            case Operator.LessThanOrEqual:
            case Operator.GreaterThan:
            case Operator.GreaterThanOrEqual:
                if (IsNumeric(be.Left) && IsNumeric(be.Right))
                {
                    EmitNumber(be.Left);
                    EmitNumber(be.Right);
                    switch (be.Operator)
                    {
                        case Operator.LessThan: il.Emit(OpCodes.Clt); break;
                        case Operator.GreaterThan: il.Emit(OpCodes.Cgt); break;
                        case Operator.LessThanOrEqual: il.Emit(OpCodes.Cgt_Un); il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Ceq); break;
                        default: il.Emit(OpCodes.Clt_Un); il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Ceq); break;
                    }
                    return Kind.Bool;
                }
                EmitValue(be.Left);
                EmitValue(be.Right);
                Call(be.Operator switch
                {
                    Operator.LessThan => nameof(Op.LessThan),
                    Operator.GreaterThan => nameof(Op.GreaterThan),
                    Operator.LessThanOrEqual => nameof(Op.LessThanOrEqual),
                    _ => nameof(Op.GreaterThanOrEqual),
                });
                return Kind.Bool;
            case Operator.StrictEquality:
            case Operator.StrictInequality:
            case Operator.Equality:
            case Operator.Inequality:
            {
                bool negate = be.Operator is Operator.StrictInequality or Operator.Inequality;
                bool loose = be.Operator is Operator.Equality or Operator.Inequality;
                if (NullishLiteral(be.Right) is { } literal || NullishLiteral(be.Left) is { } leftLiteral && (literal = leftLiteral) is not null)
                {
                    // x == null, x === undefined and the like: a test of the value's tag, no call.
                    EmitValue(literal == be.Right ? be.Left : be.Right);
                    if (loose)
                        Call(nameof(Op.LooselyNullish));
                    else
                    {
                        il.Emit(OpCodes.Ldfld, R.O);
                        il.Emit(OpCodes.Ldsfld, typeof(Tag).GetField(literal is NullLiteral ? nameof(Tag.Null) : nameof(Tag.Undefined)));
                        il.Emit(OpCodes.Ceq);
                    }
                }
                else if (IsNumeric(be.Left) && IsNumeric(be.Right))
                {
                    EmitNumber(be.Left);
                    EmitNumber(be.Right);
                    il.Emit(OpCodes.Ceq);
                }
                else if (TryEmitTypeOfComparison(be))
                {
                }
                else
                {
                    EmitValue(be.Left);
                    EmitValue(be.Right);
                    Call(be.Operator is Operator.StrictEquality or Operator.StrictInequality ? nameof(Op.StrictEquals) : nameof(Op.LooseEquals));
                }
                if (negate)
                {
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Ceq);
                }
                return Kind.Bool;
            }
            case Operator.InstanceOf:
                EmitValue(be.Left);
                EmitValue(be.Right);
                Call(nameof(Op.InstanceOf));
                return Kind.Bool;
            case Operator.In:
                if (be.Left is PrivateIdentifier pid)
                {
                    EmitPrivateName(pid);
                    EmitValue(be.Right);
                    Call(nameof(Op.HasPrivate));
                    return Kind.Bool;
                }
                EmitValue(be.Left);
                EmitValue(be.Right);
                Call(nameof(Op.In));
                return Kind.Bool;
        }
        throw new NotSupportedException("binary " + be.Operator);
    }

    /// <summary>A <c>null</c> literal or the global <c>undefined</c>, or null.</summary>
    static Expression NullishLiteral(Expression e) => e is NullLiteral or Identifier { Name: "undefined", UserData: null } ? e : null;

    void ArithmeticOp(Operator op)
    {
        switch (op)
        {
            case Operator.Addition or Operator.AdditionAssignment: il.Emit(OpCodes.Add); break;
            case Operator.Subtraction or Operator.SubtractionAssignment: il.Emit(OpCodes.Sub); break;
            case Operator.Multiplication or Operator.MultiplicationAssignment: il.Emit(OpCodes.Mul); break;
            case Operator.Division or Operator.DivisionAssignment: il.Emit(OpCodes.Div); break;
            case Operator.Remainder or Operator.RemainderAssignment: il.Emit(OpCodes.Rem); break;
            default: Call(nameof(Op.Pow)); break;
        }
    }

    /// <summary>A bitwise operator over two int32s on the stack; the result as a double.</summary>
    Kind BitwiseOp(Operator op)
    {
        switch (op)
        {
            case Operator.BitwiseAnd or Operator.BitwiseAndAssignment: il.Emit(OpCodes.And); break;
            case Operator.BitwiseOr or Operator.BitwiseOrAssignment: il.Emit(OpCodes.Or); break;
            case Operator.BitwiseXor or Operator.BitwiseXorAssignment: il.Emit(OpCodes.Xor); break;
            case Operator.LeftShift or Operator.LeftShiftAssignment:
                il.Emit(OpCodes.Ldc_I4, 31);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Shl);
                break;
            case Operator.RightShift or Operator.RightShiftAssignment:
                il.Emit(OpCodes.Ldc_I4, 31);
                il.Emit(OpCodes.And);
                il.Emit(OpCodes.Shr);
                break;
            default:
                Call(nameof(Op.UnsignedShiftRight));
                return Kind.Number;
        }
        il.Emit(OpCodes.Conv_R8);
        return Kind.Number;
    }

    Kind EmitLogical(LogicalExpression le)
    {
        var end = il.DefineLabel();
        EmitValue(le.Left);
        il.Emit(OpCodes.Dup);
        switch (le.Operator)
        {
            case Operator.LogicalAnd:
                Call(nameof(Op.ToBoolean));
                il.Emit(OpCodes.Brfalse, end);
                break;
            case Operator.LogicalOr:
                Call(nameof(Op.ToBoolean));
                il.Emit(OpCodes.Brtrue, end);
                break;
            default:
                Call(nameof(Op.IsNullish));
                il.Emit(OpCodes.Brfalse, end);
                break;
        }
        il.Emit(OpCodes.Pop);
        EmitValue(le.Right);
        il.MarkLabel(end);
        return Kind.Value;
    }

    /// <summary>Jumps to <paramref name="target"/> when the condition's truth is <paramref name="when"/>.</summary>
    void EmitBranch(Expression e, Label target, bool when)
    {
        switch (e)
        {
            case UnaryExpression { Operator: Operator.LogicalNot } not and not UpdateExpression:
                EmitBranch(not.Argument, target, !when);
                return;
            case LogicalExpression { Operator: Operator.LogicalAnd } and:
                if (when)
                {
                    var skip = il.DefineLabel();
                    EmitBranch(and.Left, skip, false);
                    EmitBranch(and.Right, target, true);
                    il.MarkLabel(skip);
                }
                else
                {
                    EmitBranch(and.Left, target, false);
                    EmitBranch(and.Right, target, false);
                }
                return;
            case LogicalExpression { Operator: Operator.LogicalOr } or:
                if (when)
                {
                    EmitBranch(or.Left, target, true);
                    EmitBranch(or.Right, target, true);
                }
                else
                {
                    var skip = il.DefineLabel();
                    EmitBranch(or.Left, skip, true);
                    EmitBranch(or.Right, target, false);
                    il.MarkLabel(skip);
                }
                return;
            case BinaryExpression { Operator: Operator.LessThan or Operator.LessThanOrEqual or Operator.GreaterThan or Operator.GreaterThanOrEqual } cmp
                when cmp is not LogicalExpression && IsNumeric(cmp.Left) && IsNumeric(cmp.Right):
                EmitNumber(cmp.Left);
                EmitNumber(cmp.Right);
                il.Emit((cmp.Operator, when) switch
                {
                    (Operator.LessThan, true) => OpCodes.Blt,
                    (Operator.LessThan, false) => OpCodes.Bge_Un,
                    (Operator.LessThanOrEqual, true) => OpCodes.Ble,
                    (Operator.LessThanOrEqual, false) => OpCodes.Bgt_Un,
                    (Operator.GreaterThan, true) => OpCodes.Bgt,
                    (Operator.GreaterThan, false) => OpCodes.Ble_Un,
                    (Operator.GreaterThanOrEqual, true) => OpCodes.Bge,
                    _ => OpCodes.Blt_Un,
                }, target);
                return;
        }
        EmitBool(e);
        il.Emit(when ? OpCodes.Brtrue : OpCodes.Brfalse, target);
    }
}
