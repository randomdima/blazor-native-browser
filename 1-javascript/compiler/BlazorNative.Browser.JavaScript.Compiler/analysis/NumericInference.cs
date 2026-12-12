using Acornima;
using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// Locals that only ever hold numbers become <c>double</c> IL locals (Browser-Plan §4.1: typed IL where types are proven;
/// SP1 measured 24.6 → 6.6 ms on a numeric kernel). A binding qualifies when it is not captured, every write gives a
/// number, and it cannot be read before its first write: a <c>let</c> or <c>const</c> with no TDZ checks, or a
/// <c>var</c> whose references all follow its first initialized declaration inside the statement list (or <c>for</c>
/// head) holding it. Parameters stay values: their callers pass anything.
/// </summary>
static class NumericInference
{
    public static void Run(FunctionInfo info)
    {
        var candidates = new List<Binding>();
        var regions = new Dictionary<Binding, List<(int Start, int End, int Declaration, int DeclarationEnd)>>();
        if (info.Node is IFunction { Body: FunctionBody body })
            CollectRegions(body.Body, body.Start, body.End, regions);
        else if (info.Node is StaticBlock block)
            CollectRegions(block.Body, block.Start, block.End, regions);
        foreach (var s in info.AllScopes)
        {
            foreach (var b in s.Bindings)
            {
                if (b.Captured || b.Writes is null || b.Kind is not (BindingKind.Var or BindingKind.Let or BindingKind.Const))
                    continue;
                if (b.Kind != BindingKind.Var ? b.NeedsTdz : !VarIsSafe(b, regions))
                    continue;
                candidates.Add(b);
                b.IsNumber = true;
            }
        }
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var b in candidates)
            {
                if (b.IsNumber && !b.Writes.All(IsNumericWrite))
                {
                    b.IsNumber = false;
                    changed = true;
                }
            }
        }
    }

    static bool VarIsSafe(Binding b, Dictionary<Binding, List<(int Start, int End, int Declaration, int DeclarationEnd)>> regions)
    {
        // Each initialized declarator covers the rest of its statement list: every reference must fall after one, in
        // its list, outside its own initializer (`var` declared again in each branch of an `if` is common).
        if (!regions.TryGetValue(b, out var list) || list.Any(r => r.Start < 0))
            return false;
        foreach (int r in b.References ?? [])
            if (!list.Any(g => r >= g.Declaration && r < g.End && !(r > g.Declaration && r < g.DeclarationEnd)))
                return false;
        foreach (var w in b.Writes)
            if (!list.Any(g => w.Start >= g.Start && w.Start < g.End))
                return false;
        return true;
    }

    static bool IsNumericWrite(Node w) => w switch
    {
        VariableDeclarator d => d.Init is not null && IsNumeric(d.Init),
        UpdateExpression => true,
        AssignmentExpression a => a.Operator switch
        {
            Operator.Assignment or Operator.AdditionAssignment => IsNumeric(a.Right),
            Operator.LogicalAndAssignment or Operator.LogicalOrAssignment or Operator.NullishCoalescingAssignment => false,
            _ => true,
        },
        _ => false,
    };

    static bool IsNumeric(Expression e) => e switch
    {
        NumericLiteral => true,
        Identifier { UserData: Binding { IsNumber: true } } => true,
        UpdateExpression => true,
        UnaryExpression { Operator: Operator.UnaryNegation or Operator.UnaryPlus or Operator.BitwiseNot } => true,
        BinaryExpression { Operator: Operator.Subtraction or Operator.Multiplication or Operator.Division or Operator.Remainder or Operator.Exponentiation
            or Operator.BitwiseAnd or Operator.BitwiseOr or Operator.BitwiseXor or Operator.LeftShift or Operator.RightShift or Operator.UnsignedRightShift } => true,
        BinaryExpression { Operator: Operator.Addition } add and not LogicalExpression => IsNumeric(add.Left) && IsNumeric(add.Right),
        ConditionalExpression c => IsNumeric(c.Consequent) && IsNumeric(c.Alternate),
        _ => false,
    };

    /// <summary>For each <c>var</c> declared with an initializer in these statements: the statement list (or <c>for</c>
    /// statement) holding its first declarator, and where that declarator starts. A var declared in a <c>switch</c> case
    /// or without an initializer first gets an invalid region.</summary>
    static void CollectRegions(in NodeList<Statement> statements, int start, int end, Dictionary<Binding, List<(int, int, int, int)>> regions)
    {
        foreach (var s in statements)
            CollectRegions(s, start, end, regions);
    }

    static void CollectRegions(Statement s, int start, int end, Dictionary<Binding, List<(int, int, int, int)>> regions)
    {
        switch (s)
        {
            case VariableDeclaration { Kind: VariableDeclarationKind.Var } vd:
                foreach (var d in vd.Declarations)
                    if (d.Id is Identifier { UserData: Binding b })
                        (regions.TryGetValue(b, out var list) ? list : regions[b] = []).Add(d.Init is null ? (-1, -1, -1, -1) : (start, end, d.Start, d.End));
                break;
            case BlockStatement block:
                CollectRegions(block.Body, block.Start, block.End, regions);
                break;
            case IfStatement i:
                CollectRegions(i.Consequent, i.Consequent.Start, i.Consequent.End, regions);
                if (i.Alternate is not null)
                    CollectRegions(i.Alternate, i.Alternate.Start, i.Alternate.End, regions);
                break;
            case ForStatement f:
                if (f.Init is VariableDeclaration fi)
                    CollectRegions(fi, f.Start, f.End, regions);
                CollectRegions(f.Body, f.Body.Start, f.Body.End, regions);
                break;
            case ForInStatement fin:
                Invalidate(fin.Left, regions);
                CollectRegions(fin.Body, fin.Body.Start, fin.Body.End, regions);
                break;
            case ForOfStatement fo:
                Invalidate(fo.Left, regions);
                CollectRegions(fo.Body, fo.Body.Start, fo.Body.End, regions);
                break;
            case WhileStatement w:
                CollectRegions(w.Body, w.Body.Start, w.Body.End, regions);
                break;
            case DoWhileStatement dw:
                CollectRegions(dw.Body, dw.Body.Start, dw.Body.End, regions);
                break;
            case LabeledStatement l:
                CollectRegions(l.Body, start, end, regions);
                break;
            case TryStatement t:
                CollectRegions(t.Block, t.Block.Start, t.Block.End, regions);
                if (t.Handler is not null)
                    CollectRegions(t.Handler.Body, t.Handler.Body.Start, t.Handler.Body.End, regions);
                if (t.Finalizer is not null)
                    CollectRegions(t.Finalizer, t.Finalizer.Start, t.Finalizer.End, regions);
                break;
            case SwitchStatement sw:
                foreach (var c in sw.Cases)
                    foreach (var cs in c.Consequent)
                        CollectRegions(cs, -1, -1, regions);
                break;
        }
    }

    static void Invalidate(Node left, Dictionary<Binding, List<(int, int, int, int)>> regions)
    {
        if (left is VariableDeclaration vd && vd.Declarations[0].Id is Identifier { UserData: Binding b })
            (regions.TryGetValue(b, out var list) ? list : regions[b] = []).Add((-1, -1, -1, -1));
    }
}
