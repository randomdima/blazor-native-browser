using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// Static scope resolution (Browser-Plan §4.1, step 2): declares every binding, resolves each identifier to its binding
/// (or to a global, left null), marks bindings that nested functions capture, and decides which lexical bindings need
/// temporal-dead-zone checks. One analysis covers a function and the functions nested in it that were parsed with it;
/// a lazily parsed function is analysed at its first call, against its enclosing scopes as they were compiled.
/// </summary>
sealed class Analyzer
{
    readonly CompilationUnit unit;
    readonly Skeleton skeleton;
    FunctionInfo function;
    Scope scope;

    public Analyzer(CompilationUnit unit, Skeleton skeleton)
    {
        this.unit = unit;
        this.skeleton = skeleton;
    }

    // ---- entry points

    public FunctionInfo AnalyzeScript(Script script)
    {
        var info = new FunctionInfo { Kind = FunctionKind.Script, Name = "script", Node = script, Strict = script.Strict, Skeleton = skeleton };
        info.Scope = new Scope { Kind = unit.Options.StrictEval ? ScopeKind.Function : ScopeKind.Script, Function = info, Node = script };
        info.AllScopes.Add(info.Scope);
        info.This = info.Scope.Declare("this", BindingKind.This, 0);
        info.Code = unit.NewCode(info);
        function = info;
        scope = info.Scope;
        foreach (var s in script.Body)
            HoistVarNames(s, info.Scope);
        foreach (var s in script.Body)
            DeclareLexical(s, info.Scope);
        foreach (var s in script.Body)
            Visit(s);
        Finish(info);
        return info;
    }

    /// <summary>Analyses a function parsed at its first call: <paramref name="node"/> is the function, its
    /// <see cref="FunctionInfo"/> made by its parent's analysis.</summary>
    public void AnalyzeLazy(FunctionInfo info, IFunction node)
    {
        info.Node = (Node)node;
        info.Lazy = null;
        function = info.Parent;
        scope = info.DefinitionScope;
        AnalyzeFunctionBody(info, node);
    }

    // ---- declarations

    /// <summary>Hoists <c>var</c> names (and, at a function's top level, function declarations) into <paramref name="target"/>.</summary>
    void HoistVarNames(Node n, Scope target)
    {
        switch (n)
        {
            case VariableDeclaration { Kind: VariableDeclarationKind.Var } vd:
                foreach (var d in vd.Declarations)
                    DeclareVar(target, (Identifier)d.Id, d.End);
                break;
            case BlockStatement b:
                foreach (var s in b.Body)
                    HoistVarNames(s, target);
                break;
            case IfStatement i:
                HoistVarNames(i.Consequent, target);
                if (i.Alternate is not null)
                    HoistVarNames(i.Alternate, target);
                break;
            case ForStatement f:
                if (f.Init is VariableDeclaration fi)
                    HoistVarNames(fi, target);
                HoistVarNames(f.Body, target);
                break;
            case ForInStatement fi2:
                if (fi2.Left is VariableDeclaration l1)
                    HoistVarNames(l1, target);
                HoistVarNames(fi2.Body, target);
                break;
            case ForOfStatement fo:
                if (fo.Left is VariableDeclaration l2)
                    HoistVarNames(l2, target);
                HoistVarNames(fo.Body, target);
                break;
            case WhileStatement w:
                HoistVarNames(w.Body, target);
                break;
            case DoWhileStatement dw:
                HoistVarNames(dw.Body, target);
                break;
            case LabeledStatement ls:
                HoistVarNames(ls.Body, target);
                break;
            case TryStatement t:
                HoistVarNames(t.Block, target);
                if (t.Handler is not null)
                    HoistVarNames(t.Handler.Body, target);
                if (t.Finalizer is not null)
                    HoistVarNames(t.Finalizer, target);
                break;
            case SwitchStatement sw:
                foreach (var c in sw.Cases)
                    foreach (var s in c.Consequent)
                        HoistVarNames(s, target);
                break;
            case WithStatement ws:
                HoistVarNames(ws.Body, target);
                break;
        }
    }

    void DeclareVar(Scope target, Identifier id, int end)
    {
        if (target.Kind == ScopeKind.Script)
        {
            unit.Globals(function).Vars.Add(id.Name);
            return;
        }
        target.Declare(id.Name, BindingKind.Var, end);
    }

    /// <summary>Declares the lexical declarations and function declarations directly in a statement list.</summary>
    void DeclareLexical(Statement s, Scope target)
    {
        switch (s)
        {
            case VariableDeclaration { Kind: VariableDeclarationKind.Let or VariableDeclarationKind.Const } vd:
                foreach (var d in vd.Declarations)
                {
                    var id = (Identifier)d.Id;
                    if (target.Kind == ScopeKind.Script)
                    {
                        var g = unit.Globals(function);
                        (vd.Kind == VariableDeclarationKind.Const ? g.Consts : g.Lets).Add(id.Name);
                    }
                    else
                        target.Declare(id.Name, vd.Kind == VariableDeclarationKind.Const ? BindingKind.Const : BindingKind.Let, d.End);
                }
                break;
            case ClassDeclaration cd:
                if (target.Kind == ScopeKind.Script)
                    unit.Globals(function).Lets.Add(cd.Id.Name);
                else
                    target.Declare(cd.Id.Name, BindingKind.Class, cd.End);
                break;
            case FunctionDeclaration fd:
                target.HoistedFunctions.Add(fd);
                if (target.Kind == ScopeKind.Script)
                {
                    var g = unit.Globals(function);
                    g.Functions.Remove(fd.Id.Name);
                    g.Functions.Add(fd.Id.Name);
                }
                else
                {
                    var b = target.Find(fd.Id.Name);
                    if (b is null || b.Kind is BindingKind.Var or BindingKind.Parameter)
                    {
                        b ??= target.Declare(fd.Id.Name, BindingKind.Function, fd.Start);
                        if (b.Kind == BindingKind.Var)
                            b.Kind = BindingKind.Function;
                    }
                    if (b.Kind == BindingKind.Function)
                        b.DeclarationEnd = fd.Start;
                }
                break;
            case LabeledStatement { Body: FunctionDeclaration lfd }:
                DeclareLexical(lfd, target);
                break;
        }
    }

    // ---- resolution

    /// <summary>The binding <paramref name="name"/> refers to from the current scope, or null for a global.</summary>
    Binding Resolve(string name, int position)
    {
        for (var s = scope; s is not null; s = s.Parent)
        {
            if (s.Names.TryGetValue(name, out var b))
            {
                Use(b, position);
                return b;
            }
            if (name == "arguments" && s.Kind == ScopeKind.Function && !s.Function.IsArrow && s.Function.Kind != FunctionKind.Initializer)
            {
                var owner = s.Function;
                owner.UsesArguments = true;
                owner.Arguments ??= owner.Scope.Declare("arguments", BindingKind.Arguments, 0);
                Use(owner.Arguments, position);
                return owner.Arguments;
            }
        }
        return null;
    }

    /// <summary>A reference to <paramref name="b"/> from the current function: captured if the function differs; a
    /// lexical binding read before its declaration, or from a function made before it, needs TDZ checks.</summary>
    void Use(Binding b, int position)
    {
        (b.References ??= []).Add(position);
        if (b.Scope.Function != function)
        {
            b.Captured = true;
            if (b.IsLexical && !b.NeedsTdz)
            {
                var f = function;
                while (f.Parent is not null && f.Parent != b.Scope.Function)
                    f = f.Parent;
                if (f.CreationPosition < b.DeclarationEnd)
                    b.NeedsTdz = true;
            }
        }
        else if (b.IsLexical && (position < b.DeclarationEnd || b.Scope.Kind == ScopeKind.Switch))
            b.NeedsTdz = true;
    }

    /// <summary>A name in a skipped function's text: if it resolves to an enclosing binding, the function may use it,
    /// so it is captured (and checked for the TDZ if the function can be made before the binding is initialized).</summary>
    void CaptureFromLazy(string name, int creationPosition, bool assigned)
    {
        for (var s = scope; s is not null; s = s.Parent)
        {
            if (s.Names.TryGetValue(name, out var b))
            {
                b.Captured = true;
                if (assigned)
                    b.Reassigned = true;
                if (b.IsLexical && creationPosition < b.DeclarationEnd)
                    b.NeedsTdz = true;
                return;
            }
        }
    }

    /// <summary>The binding a declaration in the current scope chain names, without counting it as a reference.</summary>
    Binding FindDeclared(string name)
    {
        for (var s = scope; s is not null; s = s.Parent)
            if (s.Names.TryGetValue(name, out var b))
                return b;
        return null;
    }

    Binding ResolveThis(int position)
    {
        var owner = function.ThisOwner;
        var b = owner.This;
        Use(b, position);
        return b;
    }

    /// <summary>A write to <paramref name="id"/>; a declaration's own name is where the binding is initialized, not a
    /// read before it, so it marks no TDZ (the binding is in this function's scopes).</summary>
    void Write(Identifier id, Node writer, bool declaration = false)
    {
        var b = declaration ? FindDeclared(id.Name) : Resolve(id.Name, id.Start);
        if (declaration && b is not null && b.Scope.Function != function)
            b = Resolve(id.Name, id.Start);
        id.UserData = b;
        if (b is null)
            return;
        (b.Writes ??= []).Add(writer);
        if (writer is not VariableDeclarator)
            b.Reassigned = true;
    }

    Scope Push(ScopeKind kind, Node node)
    {
        var s = new Scope { Kind = kind, Parent = scope, Function = function, Node = node };
        node.UserData = s;
        function.AllScopes.Add(s);
        scope = s;
        return s;
    }

    // ---- walking

    void VisitAll<T>(in NodeList<T> nodes) where T : Node
    {
        foreach (var n in nodes)
            Visit(n);
    }

    void Visit(Node n)
    {
        if (n is null)
            return;
        switch (n)
        {
            case Identifier id:
                id.UserData = Resolve(id.Name, id.Start);
                return;
            case ThisExpression te:
                te.UserData = ResolveThis(te.Start);
                return;
            case MetaProperty mp:
            {
                var owner = function.ThisOwner;
                owner.NewTarget ??= owner.Scope.Declare("new.target", BindingKind.NewTarget, 0);
                Use(owner.NewTarget, mp.Start);
                mp.UserData = owner.NewTarget;
                return;
            }
            case Super sup:
                // super.x and super() read `this`; arrows reach it through their outer function.
                sup.UserData = ResolveThis(sup.Start);
                return;
            case PrivateIdentifier pid:
                pid.UserData = Resolve("#" + pid.Name, pid.Start) ?? throw new NotSupportedException("undeclared private name #" + pid.Name);
                return;
            case VariableDeclaration vd:
                foreach (var d in vd.Declarations)
                {
                    if (d.Id is not Identifier id)
                        throw new NotSupportedException("destructuring declarations (JS3)");
                    Visit(d.Init);
                    if (d.Init is not null || vd.Kind != VariableDeclarationKind.Var)
                        Write(id, d, declaration: true);
                    else
                        id.UserData = Resolve(id.Name, id.Start);
                }
                return;
            case FunctionDeclaration fd:
            {
                var b = Resolve(fd.Id.Name, fd.Start);
                fd.Id.UserData = b;
                var info = Function(fd, fd.Id.Name, FunctionKind.Normal);
                if (b is not null && b.Kind == BindingKind.Function)
                    b.Function = info;
                else if (b is null && scope.Kind == ScopeKind.Script)
                    unit.TopLevelFunctions[fd.Id.Name] = info;
                return;
            }
            case FunctionExpression fe:
                Function(fe, fe.Id?.Name ?? "", FunctionKind.Normal);
                return;
            case ArrowFunctionExpression af:
                Function(af, "", FunctionKind.Arrow);
                return;
            case ClassDeclaration cd:
            {
                var b = FindDeclared(cd.Id.Name);
                cd.Id.UserData = b;
                Class(cd, cd.Id.Name);
                return;
            }
            case ClassExpression ce:
                Class(ce, ce.Id?.Name ?? "");
                return;
            case AssignmentExpression ae:
                if (ae.Left is Identifier lid)
                    Write(lid, ae);
                else if (ae.Left is MemberExpression)
                    Visit(ae.Left);
                else
                    throw new NotSupportedException("destructuring assignment (JS3)");
                Visit(ae.Right);
                return;
            case UpdateExpression ue:
                if (ue.Argument is Identifier uid)
                    Write(uid, ue);
                else
                    Visit(ue.Argument);
                return;
            case MemberExpression me:
                Visit(me.Object);
                if (me.Computed || me.Property is PrivateIdentifier)
                    Visit(me.Property);
                return;
            case ObjectExpression oe:
                foreach (var p in oe.Properties)
                {
                    if (p is not Property prop)
                        throw new NotSupportedException("object spread (JS3)");
                    if (prop.Computed)
                        Visit(prop.Key);
                    if (prop.Value is FunctionExpression method && (prop.Method || prop.Kind is PropertyKind.Get or PropertyKind.Set))
                    {
                        var kind = prop.Kind switch { PropertyKind.Get => FunctionKind.Getter, PropertyKind.Set => FunctionKind.Setter, _ => FunctionKind.Method };
                        Function(method, KeyName(prop.Key, prop.Computed), kind);
                    }
                    else
                        Visit(prop.Value);
                }
                return;
            case BlockStatement bs when bs is not FunctionBody and not StaticBlock:
            {
                var saved = scope;
                var s = Push(ScopeKind.Block, bs);
                foreach (var st in bs.Body)
                    DeclareLexical(st, s);
                foreach (var st in bs.Body)
                    Visit(st);
                scope = saved;
                return;
            }
            case ForStatement fs:
            {
                var saved = scope;
                if (fs.Init is VariableDeclaration { Kind: not VariableDeclarationKind.Var } vd2)
                {
                    var s = Push(ScopeKind.Loop, fs);
                    DeclareLexical(vd2, s);
                }
                Visit(fs.Init);
                Visit(fs.Test);
                Visit(fs.Update);
                Visit(fs.Body);
                scope = saved;
                return;
            }
            case ForInStatement fi:
                ForInOf(fi, fi.Left, fi.Right, fi.Body);
                return;
            case ForOfStatement fo:
                if (fo.Await)
                    throw new NotSupportedException("for await (JS3)");
                ForInOf(fo, fo.Left, fo.Right, fo.Body);
                return;
            case SwitchStatement sw:
            {
                Visit(sw.Discriminant);
                var saved = scope;
                var s = Push(ScopeKind.Switch, sw);
                foreach (var c in sw.Cases)
                    foreach (var st in c.Consequent)
                        DeclareLexical(st, s);
                foreach (var c in sw.Cases)
                {
                    Visit(c.Test);
                    VisitAll(c.Consequent);
                }
                scope = saved;
                return;
            }
            case CatchClause cc:
            {
                var saved = scope;
                var s = Push(ScopeKind.Catch, cc);
                if (cc.Param is Identifier pid)
                {
                    var b = s.Declare(pid.Name, BindingKind.CatchParameter, cc.Start);
                    pid.UserData = b;
                    (b.Writes ??= []).Add(cc);
                }
                else if (cc.Param is not null)
                    throw new NotSupportedException("destructuring catch parameter (JS3)");
                Visit(cc.Body);
                scope = saved;
                return;
            }
            case LabeledStatement ls:
                Visit(ls.Body);
                return;
            case BreakStatement or ContinueStatement or EmptyStatement or DebuggerStatement:
                return;
            case Literal:
                return;
            case CallExpression { Callee: Super } superCall:
                superCall.Callee.UserData = ResolveThis(superCall.Start);
                var thisOwner = function.ThisOwner;
                thisOwner.NewTarget ??= thisOwner.Scope.Declare("new.target", BindingKind.NewTarget, 0);
                Use(thisOwner.NewTarget, superCall.Start);
                VisitAll(superCall.Arguments);
                return;
            case WithStatement:
                throw new NotSupportedException("with (JS7)");
            case YieldExpression or AwaitExpression:
                throw new NotSupportedException("generators and async functions (JS3)");
            case SpreadElement:
                throw new NotSupportedException("spread (JS3)");
            case ImportExpression:
                throw new NotSupportedException("import() (JS4)");
        }
        foreach (var c in n.ChildNodes)
            Visit(c);
    }

    void ForInOf(Statement loop, Node left, Expression right, Statement body)
    {
        var saved = scope;
        if (left is VariableDeclaration { Kind: not VariableDeclarationKind.Var } vd)
        {
            // The right side sees the loop's bindings uninitialized (a TDZ), then each iteration gets fresh ones.
            var s = Push(ScopeKind.Loop, loop);
            DeclareLexical(vd, s);
            foreach (var b in s.Bindings)
                b.DeclarationEnd = right.End;
        }
        Visit(right);
        if (left is VariableDeclaration decl)
        {
            var d = decl.Declarations[0];
            if (d.Id is not Identifier id)
                throw new NotSupportedException("destructuring in for-in/of (JS3)");
            if (d.Init is not null)
                throw new NotSupportedException("for-in initializer (Annex B, JS7)");
            Write(id, loop, declaration: true);
        }
        else if (left is Identifier lid)
            Write(lid, loop);
        else if (left is MemberExpression)
            Visit(left);
        else
            throw new NotSupportedException("destructuring in for-in/of (JS3)");
        Visit(body);
        scope = saved;
    }

    static string KeyName(Expression key, bool computed) => computed ? "" : key switch
    {
        Identifier id => id.Name,
        StringLiteral s => s.Value,
        NumericLiteral num => Conversions.NumberToString(num.Value),
        PrivateIdentifier p => "#" + p.Name,
        _ => "",
    };

    // ---- functions

    FunctionInfo NewFunction(Node node, string name, FunctionKind kind)
    {
        var info = new FunctionInfo
        {
            Kind = kind,
            Name = name,
            Parent = function,
            DefinitionScope = scope,
            Node = node,
            Strict = function.Strict || kind is FunctionKind.BaseConstructor or FunctionKind.DerivedConstructor or FunctionKind.Initializer,
            CreationPosition = node.Start,
            Skeleton = skeleton,
            IsDeclaration = node is FunctionDeclaration,
        };
        if (node is FunctionDeclaration)
            info.CreationPosition = HoistingScopeStart(scope);
        function.Children.Add(info);
        node.UserData = info;
        return info;
    }

    static int HoistingScopeStart(Scope s) => s.Node is Script ? 0 : s.Node.Start;

    /// <summary>A function node: analysed with this one, or (skipped by the pre-parse) only its names marked captured.</summary>
    FunctionInfo Function(Node node, string name, FunctionKind kind)
    {
        var f = (IFunction)node;
        if (f.Generator || f.Async)
            throw new NotSupportedException("generators and async functions (JS3)");
        var info = NewFunction(node, name, kind);
        if (f.Body is FunctionBody body && body.Strict)
            info.Strict = true;
        info.Lazy = skeleton?.LazyOf(f);
        info.Code = unit.NewCode(info);
        if (info.Lazy is not null)
        {
            foreach (string n in info.Lazy.Names)
                CaptureFromLazy(n, info.CreationPosition, info.Lazy.Assigned.Contains(n));
            return info;
        }
        var (savedF, savedS) = (function, scope);
        AnalyzeFunctionBody(info, f);
        (function, scope) = (savedF, savedS);
        return info;
    }

    void AnalyzeFunctionBody(FunctionInfo info, IFunction f)
    {
        function = info;
        scope = info.Scope = new Scope { Kind = ScopeKind.Function, Function = info, Node = (Node)f, Parent = info.DefinitionScope };
        info.AllScopes.Add(info.Scope);
        if (!info.IsArrow)
            info.This = info.Scope.Declare("this", BindingKind.This, 0);
        if (f is FunctionExpression { Id: not null } fe && info.Kind == FunctionKind.Normal && !info.IsDeclaration)
        {
            // The name binding lives in a scope of its own between the closure and its parameters.
            var self = new Scope { Kind = ScopeKind.Block, Function = info, Node = fe.Id, Parent = info.DefinitionScope };
            info.AllScopes.Add(self);
            var b = self.Declare(fe.Id.Name, BindingKind.SelfName, 0);
            fe.Id.UserData = b;
            info.Scope.Parent = self;
        }
        int length = 0;
        bool sawDefault = false;
        foreach (var p in f.Params)
        {
            Identifier pid;
            if (p is Identifier plain)
                pid = plain;
            else if (p is AssignmentPattern { Left: Identifier dl } ap)
            {
                pid = dl;
                sawDefault = true;
                Visit(ap.Right);
            }
            else
                throw new NotSupportedException("destructuring or rest parameters (JS3)");
            if (!sawDefault)
                length++;
            var b = info.Scope.Declare(pid.Name, BindingKind.Parameter, 0);
            pid.UserData = b;
            info.Parameters.Add(b);
        }
        info.Code.Length = length;
        if (f.Body is FunctionBody body)
        {
            foreach (var s in body.Body)
                HoistVarNames(s, info.Scope);
            foreach (var s in body.Body)
                DeclareLexical(s, info.Scope);
            foreach (var s in body.Body)
                Visit(s);
        }
        else
            Visit(f.Body);
        Finish(info);
    }

    /// <summary>Lays out the environments of a function's scopes once its analysis (with its nested functions) is done.</summary>
    void Finish(FunctionInfo info)
    {
        info.Analyzed = true;
        foreach (var child in info.Children)
            if (!child.Analyzed && child.Lazy is null)
                Finish(child);
    }

    /// <summary>Assigns environment slots in every scope of <paramref name="info"/>: called once the whole tree parsed
    /// with it is analysed, since a function analysed later may still mark bindings captured.</summary>
    public static void LayOut(FunctionInfo info)
    {
        foreach (var s in info.AllScopes)
        {
            foreach (var b in s.Bindings)
                if (b.Captured && b.Slot < 0)
                    b.Slot = s.EnvironmentSize++;
            if (s.Kind == ScopeKind.Loop && s.Node is ForStatement && s.HasEnvironment)
                s.PerIteration = true;
        }
    }

    // ---- classes

    void Class(IClass node, string name)
    {
        var classNode = (Node)node;
        var info = new ClassInfo { Node = node, Name = name, HasHeritage = node.SuperClass is not null };
        classNode.UserData = info;
        var saved = scope;
        // The heritage is evaluated in the class scope (it sees the class name, uninitialized).
        var cs = info.Scope = Push(ScopeKind.Class, classNode);
        classNode.UserData = info;
        if (node.Id is not null)
        {
            var inner = cs.Declare(node.Id.Name, BindingKind.ClassInner, classNode.End);
            inner.NeedsTdz = true;
        }
        foreach (var element in node.Body.Body)
        {
            if (element is ClassProperty { Key: PrivateIdentifier p })
                cs.Declare("#" + p.Name, BindingKind.PrivateName, 0);
        }
        Visit(node.SuperClass);

        MethodDefinition ctor = null;
        foreach (var element in node.Body.Body)
            if (element is MethodDefinition { Kind: PropertyKind.Constructor } md)
                ctor = md;
        var ctorKind = info.HasHeritage ? FunctionKind.DerivedConstructor : FunctionKind.BaseConstructor;
        if (ctor is not null)
        {
            info.Constructor = Function(ctor.Value, name, ctorKind);
            info.Constructor.Lazy = null;
        }
        else
        {
            var c = NewFunction(node.Body, name, ctorKind);
            c.IsDefaultConstructor = true;
            c.Code = unit.NewCode(c);
            var (sf, ss) = (function, scope);
            function = c;
            scope = c.Scope = new Scope { Kind = ScopeKind.Function, Function = c, Node = node.Body, Parent = cs };
            c.AllScopes.Add(c.Scope);
            c.This = c.Scope.Declare("this", BindingKind.This, 0);
            c.NewTarget = c.Scope.Declare("new.target", BindingKind.NewTarget, 0);
            c.Code.Length = 0;
            Finish(c);
            (function, scope) = (sf, ss);
            info.Constructor = c;
        }
        info.Constructor.Class = info;

        var instanceFields = new List<ClassElement>();
        int instanceKeys = 0;
        foreach (var element in node.Body.Body)
        {
            switch (element)
            {
                case MethodDefinition { Kind: PropertyKind.Constructor }:
                    break;
                case MethodDefinition md:
                {
                    if (md.Computed)
                        Visit(md.Key);
                    else if (md.Key is PrivateIdentifier pk)
                        md.Key.UserData = cs.Find("#" + pk.Name);
                    var kind = md.Kind switch { PropertyKind.Get => FunctionKind.Getter, PropertyKind.Set => FunctionKind.Setter, _ => FunctionKind.Method };
                    var m = Function(md.Value, KeyName(md.Key, md.Computed), kind);
                    m.Lazy = null;
                    break;
                }
                case PropertyDefinition pd:
                {
                    if (pd.Computed)
                        Visit(pd.Key);
                    var e = new ClassElement { Node = pd };
                    if (pd.Key is PrivateIdentifier pk)
                    {
                        e.PrivateName = cs.Find("#" + pk.Name);
                        pd.Key.UserData = e.PrivateName;
                    }
                    if (pd.Static)
                    {
                        e.KeyIndex = e.PrivateName is null ? 0 : -1;
                        info.StaticInitializers.Add(Initializer(node, [e], cs));
                    }
                    else
                    {
                        e.KeyIndex = e.PrivateName is null ? instanceKeys++ : -1;
                        instanceFields.Add(e);
                    }
                    break;
                }
                case StaticBlock sb:
                    info.StaticInitializers.Add(Initializer(node, [new ClassElement { Block = sb }], cs));
                    break;
                case AccessorProperty:
                    throw new NotSupportedException("auto-accessors (decorators proposal)");
            }
        }
        if (instanceFields.Count > 0)
            info.InstanceInitializer = Initializer(node, instanceFields, cs);
        scope = saved;
    }

    /// <summary>A function that runs class fields or a static block with <c>this</c> the instance or the class.</summary>
    FunctionInfo Initializer(IClass node, List<ClassElement> elements, Scope classScope)
    {
        Node anchor = (Node)elements[0].Node ?? elements[0].Block;
        var info = new FunctionInfo
        {
            Kind = FunctionKind.Initializer,
            Name = "<initializer>",
            Parent = function,
            DefinitionScope = classScope,
            Node = anchor,
            Strict = true,
            CreationPosition = ((Node)node).Start,
            Elements = elements,
            Skeleton = skeleton,
        };
        function.Children.Add(info);
        info.Code = unit.NewCode(info);
        var (sf, ss) = (function, scope);
        function = info;
        scope = info.Scope = new Scope { Kind = ScopeKind.Function, Function = info, Node = anchor, Parent = classScope };
        info.AllScopes.Add(info.Scope);
        info.This = info.Scope.Declare("this", BindingKind.This, 0);
        foreach (var e in elements)
        {
            if (e.Block is { } block)
            {
                foreach (var s in block.Body)
                    HoistVarNames(s, info.Scope);
                foreach (var s in block.Body)
                    DeclareLexical(s, info.Scope);
                foreach (var s in block.Body)
                    Visit(s);
            }
            else
            {
                if (e.PrivateName is { } pn)
                    Use(pn, e.Node.Start);
                Visit(e.Node.Value);
            }
        }
        Finish(info);
        (function, scope) = (sf, ss);
        return info;
    }
}
