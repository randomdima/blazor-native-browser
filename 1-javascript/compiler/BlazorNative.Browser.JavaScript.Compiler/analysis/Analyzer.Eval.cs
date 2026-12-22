using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>Scopes reached by name at run time (ECMA-262 §9.1): direct <c>eval</c> code compiled against its caller's
/// scopes, and <c>with</c>.</summary>
sealed partial class Analyzer
{
    public const string WithBinding = "%with";
    /// <summary>The object holding the vars a sloppy direct eval declares in a function (EvalDeclarationInstantiation).</summary>
    public const string EvalVarsBinding = "%vars";

    void MarkDynamic()
    {
        unit.HasDynamicScopes = true;
        for (var f = function; f is not null; f = f.Parent)
            f.HasDynamicScope = true;
    }

    /// <summary>
    /// A direct eval here: every binding it could name is kept in an environment and taken as reassigned; the functions
    /// whose <c>this</c>, <c>new.target</c> and <c>arguments</c> it sees declare them; a sloppy caller's var scope gets
    /// the object eval's new vars go in.
    /// </summary>
    void DirectEvalSite()
    {
        MarkDynamic();
        var owner = function.ThisOwner;
        if (owner.Kind is not (FunctionKind.Script or FunctionKind.Module))
        {
            owner.NewTarget ??= owner.Scope.Declare("new.target", BindingKind.NewTarget, 0);
            if (owner.Kind is not (FunctionKind.Initializer) && !owner.IsArrow)
            {
                owner.UsesArguments = true;
                owner.Arguments ??= owner.Scope.Declare("arguments", BindingKind.Arguments, 0);
            }
        }
        if (!function.Strict)
            for (var s = scope; s is not null; s = s.Parent)
                if (s.Kind == ScopeKind.Function && s.Function.Kind is not (FunctionKind.Script or FunctionKind.Module))
                {
                    s.Declare(EvalVarsBinding, BindingKind.Var, 0);
                    break;
                }
        for (var s = scope; s is not null; s = s.Parent)
            foreach (var b in s.Bindings)
            {
                if (b.Kind == BindingKind.Import)
                    continue;
                b.Captured = true;
                b.Reassigned = true;
            }
    }

    /// <summary>
    /// Eval code against its caller's scopes: an arrow-like function at the call site. Strict eval code keeps its
    /// declarations; sloppy eval code's top-level vars and functions belong to the caller's var scope (a binding there,
    /// the caller's eval-vars object, or the global object), and clash with lexical declarations on the way.
    /// </summary>
    public FunctionInfo AnalyzeEval(Script script, EvalSite site, EvalDeclarations declarations)
    {
        var info = new FunctionInfo
        {
            Kind = FunctionKind.Arrow,
            IsEval = true,
            Name = "eval",
            Node = script,
            Parent = site.Function,
            DefinitionScope = site.Scope,
            Strict = site.Strict || script.Strict,
            CreationPosition = site.Position,
            Skeleton = skeleton,
            HasDynamicScope = true,
        };
        info.Code = unit.NewCode(info);
        info.EvalDeclarations = declarations;
        info.Scope = new Scope { Kind = ScopeKind.Function, Function = info, Node = script, Parent = site.Scope };
        info.AllScopes.Add(info.Scope);
        unit.HasDynamicScopes = true;
        function = info;
        scope = info.Scope;
        if (info.Strict)
        {
            foreach (var s in script.Body)
                HoistVarNames(s, info.Scope);
        }
        else
        {
            var names = new List<Identifier>();
            foreach (var s in script.Body)
                CollectVarNames(s, names);
            foreach (var s in script.Body)
                if (s is FunctionDeclaration fd)
                    names.Add(fd.Id);
            foreach (var id in names)
                RedirectEvalVar(id.Name, site, declarations);
        }
        foreach (var s in script.Body)
            DeclareLexical(s, info.Scope);
        if (!info.Strict)
            foreach (var fd in info.Scope.HoistedFunctions.ToList())
            {
                // A sloppy eval's top-level function is the caller's var, not a local of the eval code.
                info.Scope.Names.Remove(fd.Id.Name);
                info.Scope.Bindings.RemoveAll(b => b.Name == fd.Id.Name);
                info.Scope.HoistedFunctions.Remove(fd);
                declarations.Functions.Add(fd);
            }
        foreach (var s in script.Body)
            Visit(s);
        Finish(info);
        return info;
    }

    /// <summary>The var names a statement list declares (VarDeclaredNames), into <paramref name="names"/>.</summary>
    static void CollectVarNames(Node n, List<Identifier> names)
    {
        switch (n)
        {
            case VariableDeclaration { Kind: VariableDeclarationKind.Var } vd:
                foreach (var d in vd.Declarations)
                    names.AddRange(BoundNames(d.Id));
                return;
            case FunctionDeclaration or FunctionExpression or ArrowFunctionExpression or ClassDeclaration or ClassExpression:
                return;
            case ForStatement f:
                if (f.Init is not null)
                    CollectVarNames(f.Init, names);
                CollectVarNames(f.Body, names);
                return;
            case ForInStatement fi:
                CollectVarNames(fi.Left, names);
                CollectVarNames(fi.Body, names);
                return;
            case ForOfStatement fo:
                CollectVarNames(fo.Left, names);
                CollectVarNames(fo.Body, names);
                return;
            case Expression:
                return;
        }
        foreach (var c in n.ChildNodes)
            CollectVarNames(c, names);
    }

    /// <summary>Where a sloppy eval's var <paramref name="name"/> goes: a SyntaxError if a lexical declaration between
    /// the call and the caller's var scope has it; an existing var-scope binding as it is; otherwise the eval-vars
    /// object of the caller's function, or a global.</summary>
    void RedirectEvalVar(string name, EvalSite site, EvalDeclarations declarations)
    {
        // Eval in a parameter's default may not declare a parameter's name or `arguments` (they are bound there as if lexically).
        if (site.Function.Node is IFunction { Body: { } body } f && f.Params.Count > 0 && site.Position >= f.Params[0].Start && site.Position < body.Start
            && (name == "arguments" && !site.Function.IsArrow || site.Function.Scope.Find(name) is { Kind: BindingKind.Parameter }))
            throw JsException.SyntaxError($"Identifier '{name}' has already been declared");
        for (var s = site.Scope; s is not null; s = s.Parent)
        {
            var b = s.Find(name);
            bool varScope = s.Kind is ScopeKind.Function or ScopeKind.Script;
            // Any block-level binding clashes, but a simple catch parameter (B.3.4); in the var scope only a lexical one.
            bool clash = b is not null && (varScope
                ? b.IsLexical
                : !(b.Kind == BindingKind.CatchParameter && s.Node is CatchClause { Param: Identifier }));
            if (clash)
                throw JsException.SyntaxError($"Identifier '{name}' has already been declared");
            if (!varScope)
                continue;
            if (s.Kind == ScopeKind.Script)
            {
                if (unit.Realm.Lexicals.ContainsKey(name))
                    throw JsException.SyntaxError($"Identifier '{name}' has already been declared");
                if (!declarations.Globals.Contains(name))
                    declarations.Globals.Add(name);
                return;
            }
            if (b is null && s.Find(EvalVarsBinding) is { } vars && !declarations.Dynamic.Contains((vars, name)))
                declarations.Dynamic.Add((vars, name));
            return;
        }
    }
}

/// <summary>A direct eval's call site, as its caller's compilation saw it.</summary>
sealed class EvalSite
{
    /// <summary>The caller's unit, whose lock its eval code's analysis and emission hold.</summary>
    public CompilationUnit Unit;
    public Scope Scope;
    public FunctionInfo Function;
    public bool Strict;
    public int Position;
}

/// <summary>What a sloppy eval declares outside itself: globals, its caller's eval-vars names, its top-level functions.</summary>
sealed class EvalDeclarations
{
    public readonly List<string> Globals = [];
    public readonly List<(Binding Vars, string Name)> Dynamic = [];
    public readonly List<FunctionDeclaration> Functions = [];
}
