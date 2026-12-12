using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>Annex B's web-legacy semantics of sloppy code (ECMA-262 §B.3).</summary>
sealed partial class Analyzer
{
    /// <summary>
    /// B.3.2.1/B.3.2.2: a plain function declared in a block of sloppy code also gets a <c>var</c> binding of its name in
    /// the function (or the global object), set from the block's binding when the declaration is evaluated, unless that
    /// var would clash with a lexical declaration on the way or the name is a parameter's.
    /// </summary>
    void HoistAnnexBFunction(FunctionDeclaration fd, Scope block)
    {
        if (function.Strict || fd.Generator || fd.Async || function.Kind is FunctionKind.Module)
            return;
        string name = fd.Id.Name;
        Scope varScope = null;
        for (var s = block.Parent; s is not null && s.Function == function; s = s.Parent)
        {
            var b = s.Find(name);
            if (s.Kind is ScopeKind.Function or ScopeKind.Script)
            {
                if (b is { } existing && (existing.IsLexical || existing.Kind == BindingKind.Parameter))
                    return;
                varScope = s;
                break;
            }
            // A catch clause's simple parameter may be redeclared by a var (B.3.4), so it does not block the hoist.
            if (b is not null && !(s.Kind == ScopeKind.Catch && b.Kind == BindingKind.CatchParameter && s.Node is CatchClause { Param: Identifier }))
                return;
        }
        if (varScope is null)
            return;
        if (function.IsEval && varScope == function.Scope)
        {
            HoistAnnexBEvalFunction(fd);
            return;
        }
        if (varScope.Kind == ScopeKind.Script)
        {
            var g = unit.Globals(function);
            if (g.Lets.Contains(name) || g.Consts.Contains(name))
                return;
            if (!g.Vars.Contains(name) && !g.Functions.Contains(name))
                g.Vars.Add(name);
            (function.AnnexBFunctions ??= [])[fd] = null;
            return;
        }
        if (name == "arguments" && !function.IsArrow)
            return;
        var var = varScope.Find(name) ?? varScope.Declare(name, BindingKind.Var, 0);
        if (var.IsLexical)
            return;
        (var.Writes ??= []).Add(fd);
        var.Reassigned = true;
        (function.AnnexBFunctions ??= [])[fd] = var;
    }

    /// <summary>B.3.2.3: in sloppy direct eval code the var goes to the caller's var scope (its binding, its eval-vars
    /// object, or a global), unless a binding of the name lies on the way, or a global lexical one has it.</summary>
    void HoistAnnexBEvalFunction(FunctionDeclaration fd)
    {
        string name = fd.Id.Name;
        var declarations = function.EvalDeclarations ??= new EvalDeclarations();
        for (var s = function.Scope.Parent; s is not null; s = s.Parent)
        {
            if (s.Kind is ScopeKind.Function or ScopeKind.Script)
            {
                if (s.Kind == ScopeKind.Script)
                {
                    if (unit.Realm.Lexicals.ContainsKey(name))
                        return;
                    if (!declarations.Globals.Contains(name))
                        declarations.Globals.Add(name);
                    (function.AnnexBEvalTargets ??= [])[fd] = (null, null);
                    return;
                }
                var existing = s.Find(name);
                if (existing is not null && existing.Kind != BindingKind.Import)
                {
                    (function.AnnexBEvalTargets ??= [])[fd] = (existing, null);
                    return;
                }
                var vars = s.Find(EvalVarsBinding);
                if (vars is null)
                    return;
                if (!declarations.Dynamic.Contains((vars, name)))
                    declarations.Dynamic.Add((vars, name));
                (function.AnnexBEvalTargets ??= [])[fd] = (null, vars);
                return;
            }
            if (s.Kind != ScopeKind.With && s.Find(name) is not null)
                return;
        }
    }

    /// <summary>
    /// The var bindings B.3.2 gives block functions exist from the function's start (read before the block runs they
    /// are undefined), so they are declared before the body is visited; whether each block function sets its var is
    /// decided when its block is (<see cref="HoistAnnexBFunction"/>).
    /// </summary>
    void PreDeclareAnnexB(in NodeList<Statement> statements, Scope varScope)
    {
        if (function.Strict || function.Kind is FunctionKind.Module || function.IsEval)
            return;
        bool any = false;
        foreach (var s in statements)
            any |= HasBlockFunction(s, topLevel: true);
        if (!any)
            return;
        var names = new List<string>();
        var lexical = new List<HashSet<string>>();
        foreach (var s in statements)
            CollectBlockFunctions(s, names, lexical, topLevel: true);
        foreach (var name in names)
        {
            if (varScope.Kind == ScopeKind.Script)
            {
                var g = unit.Globals(function);
                if (!g.Lets.Contains(name) && !g.Consts.Contains(name) && !g.Vars.Contains(name) && !g.Functions.Contains(name))
                    g.Vars.Add(name);
            }
            else if (varScope.Find(name) is null && !(name == "arguments" && !function.IsArrow))
                varScope.Declare(name, BindingKind.Var, 0);
            else if (varScope.Find(name) is { } b && (b.IsLexical || b.Kind == BindingKind.Parameter))
                continue;
        }
    }

    /// <summary>Whether any plain function is declared in a block of these statements (most bodies have none).</summary>
    static bool HasBlockFunction(Node n, bool topLevel)
    {
        switch (n)
        {
            case FunctionDeclaration fd:
                return !topLevel && !fd.Generator && !fd.Async;
            case FunctionExpression or ArrowFunctionExpression or ClassDeclaration or ClassExpression or Expression or VariableDeclaration:
                return false;
            case LabeledStatement ls:
                return HasBlockFunction(ls.Body, topLevel);
        }
        foreach (var c in n.ChildNodes)
            if (HasBlockFunction(c, false))
                return true;
        return false;
    }

    /// <summary>The block functions whose var B.3.2 creates: none whose name a lexical declaration of an enclosing block
    /// (a loop head's, a destructured catch parameter's) has.</summary>
    static void CollectBlockFunctions(Node n, List<string> names, List<HashSet<string>> lexical, bool topLevel)
    {
        switch (n)
        {
            case FunctionDeclaration fd:
                if (!topLevel && !fd.Generator && !fd.Async && !lexical.Take(lexical.Count - 1).Any(set => set.Contains(fd.Id.Name)))
                    names.Add(fd.Id.Name);
                return;
            case FunctionExpression or ArrowFunctionExpression or ClassDeclaration or ClassExpression or Expression:
                return;
            case LabeledStatement ls:
                CollectBlockFunctions(ls.Body, names, lexical, topLevel);
                return;
            case BlockStatement block:
                Nested(block.Body, LexicalNames(block.Body), names, lexical);
                return;
            case SwitchStatement sw:
            {
                var body = sw.Cases.SelectMany(c => c.Consequent).ToList();
                Nested(body, LexicalNames(body), names, lexical);
                return;
            }
            case IfStatement ifs:
                foreach (var clause in (Statement[])[ifs.Consequent, ifs.Alternate])
                    if (clause is FunctionDeclaration cf)
                        Nested([cf], [cf.Id.Name], names, lexical);
                    else if (clause is not null)
                        CollectBlockFunctions(clause, names, lexical, false);
                return;
            case ForStatement { Init: VariableDeclaration { Kind: not VariableDeclarationKind.Var } loopDecl } fs:
                lexical.Add(loopDecl.Declarations.SelectMany(d => BoundNames(d.Id)).Select(id => id.Name).ToHashSet());
                lexical.Add([]);
                CollectBlockFunctions(fs.Body, names, lexical, false);
                lexical.RemoveRange(lexical.Count - 2, 2);
                return;
            case ForInStatement { Left: VariableDeclaration { Kind: not VariableDeclarationKind.Var } inDecl } fi:
                lexical.Add(inDecl.Declarations.SelectMany(d => BoundNames(d.Id)).Select(id => id.Name).ToHashSet());
                lexical.Add([]);
                CollectBlockFunctions(fi.Body, names, lexical, false);
                lexical.RemoveRange(lexical.Count - 2, 2);
                return;
            case ForOfStatement { Left: VariableDeclaration { Kind: not VariableDeclarationKind.Var } ofDecl } fo:
                lexical.Add(ofDecl.Declarations.SelectMany(d => BoundNames(d.Id)).Select(id => id.Name).ToHashSet());
                lexical.Add([]);
                CollectBlockFunctions(fo.Body, names, lexical, false);
                lexical.RemoveRange(lexical.Count - 2, 2);
                return;
            case CatchClause { Param: not null and not Identifier } cc:
                lexical.Add(BoundNames(cc.Param).Select(id => id.Name).ToHashSet());
                lexical.Add([]);
                CollectBlockFunctions(cc.Body, names, lexical, false);
                lexical.RemoveRange(lexical.Count - 2, 2);
                return;
        }
        foreach (var c in n.ChildNodes)
            CollectBlockFunctions(c, names, lexical, false);
    }

    static void Nested(IEnumerable<Statement> body, HashSet<string> declared, List<string> names, List<HashSet<string>> lexical)
    {
        lexical.Add(declared);
        foreach (var s in body)
            CollectBlockFunctions(s, names, lexical, false);
        lexical.RemoveAt(lexical.Count - 1);
    }

    /// <summary>A block's LexicallyDeclaredNames: its let, const, class and function declarations.</summary>
    static HashSet<string> LexicalNames(IEnumerable<Statement> body)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in body)
        {
            var d = s is LabeledStatement { Body: FunctionDeclaration lf } ? lf : s;
            switch (d)
            {
                case VariableDeclaration { Kind: not VariableDeclarationKind.Var } vd:
                    foreach (var x in vd.Declarations)
                        foreach (var id in BoundNames(x.Id))
                            set.Add(id.Name);
                    break;
                case ClassDeclaration cd:
                    set.Add(cd.Id.Name);
                    break;
                case FunctionDeclaration fd:
                    set.Add(fd.Id.Name);
                    break;
            }
        }
        return set;
    }
}
