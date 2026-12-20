using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>What a module's analysis found, in bindings; the compilation unit turns it into a <see cref="ModuleCode"/>
/// once the module scope's slots are laid out.</summary>
sealed class ModuleAnalysis
{
    public readonly List<ModuleRequest> Requests = [];
    public readonly List<(ModuleRequest Request, string ImportName, Binding Binding)> Imports = [];
    public readonly List<(ModuleRequest Request, Binding Binding)> NamespaceImports = [];
    public readonly List<(string ExportName, Binding Binding)> LocalExports = [];
    public readonly List<ExportEntry> IndirectExports = [];
    public readonly List<ExportEntry> StarExports = [];
    /// <summary>The binding of <c>export default</c>'s value when it has no name of its own (<c>*default*</c>).</summary>
    public Binding Default;
    public bool HasTopLevelAwait;
}

/// <summary>Modules (ECMA-262 §16.2): the module scope, imports, exports and top-level await.</summary>
sealed partial class Analyzer
{
    public const string DefaultBinding = "*default*";

    /// <summary>
    /// A module's top level: one function whose scope is the module environment (every binding captured, so other
    /// modules reach it by slot). Imports are bindings read through cells; <c>this</c> is undefined.
    /// </summary>
    public FunctionInfo AnalyzeModule(Module module, ModuleAnalysis analysis)
    {
        var info = new FunctionInfo { Kind = FunctionKind.Module, Name = "module", Node = module, Strict = true, Skeleton = skeleton };
        info.Scope = new Scope { Kind = ScopeKind.Function, Function = info, Node = module };
        info.AllScopes.Add(info.Scope);
        info.This = info.Scope.Declare("this", BindingKind.This, 0);
        info.Code = unit.NewCode(info);
        function = info;
        scope = info.Scope;
        foreach (var s in module.Body)
            HoistVarNames(Declaration(s) ?? s, info.Scope);
        foreach (var s in module.Body)
            DeclareModuleItem(s, info.Scope, analysis);
        analysis.HasTopLevelAwait = HasTopLevelAwait(module);
        info.IsAsync = analysis.HasTopLevelAwait;
        if (CanSplit(info, module.Body))
            VisitChunked(info.Scope, module.Body, s => VisitModuleItem(s, analysis), s => IsHoistedFunction(Declaration(s) ?? s));
        else
            foreach (var s in module.Body)
                VisitModuleItem(s, analysis);
        info.Code.IsAsync = info.IsAsync;
        Finish(info);
        return info;
    }

    /// <summary>The declaration an <c>export</c> wraps, or null.</summary>
    static Statement Declaration(Statement s) => s switch
    {
        ExportNamedDeclaration { Declaration: Statement d } => d,
        ExportDefaultDeclaration { Declaration: FunctionDeclaration or ClassDeclaration } ed => (Statement)ed.Declaration,
        _ => null,
    };

    static ModuleRequest Request(StringLiteral source, in NodeList<ImportAttribute> attributes)
    {
        // Attributes other than type are the host's to refuse; this host ignores them.
        var type = ModuleType.JavaScript;
        foreach (var a in attributes)
        {
            string key = a.Key switch { Identifier id => id.Name, StringLiteral sl => sl.Value, _ => "" };
            if (key == "type")
                type = ((StringLiteral)a.Value).Value == "json" ? ModuleType.Json : throw JsException.SyntaxError($"Unsupported module type '{((StringLiteral)a.Value).Value}'");
        }
        return new ModuleRequest(source.Value, type);
    }

    static void AddRequest(ModuleAnalysis analysis, ModuleRequest request)
    {
        if (!analysis.Requests.Contains(request))
            analysis.Requests.Add(request);
    }

    static string ExportName(Node n) => n switch
    {
        Identifier id => id.Name,
        StringLiteral s => s.Value,
        _ => throw new NotSupportedException("export name " + n.Type),
    };

    void DeclareModuleItem(Statement s, Scope target, ModuleAnalysis analysis)
    {
        switch (s)
        {
            case ImportDeclaration import:
            {
                var request = Request(import.Source, import.Attributes);
                AddRequest(analysis, request);
                foreach (var spec in import.Specifiers)
                {
                    var local = spec.Local;
                    switch (spec)
                    {
                        case ImportNamespaceSpecifier:
                        {
                            var b = target.Declare(local.Name, BindingKind.Const, 0);
                            local.UserData = b;
                            analysis.NamespaceImports.Add((request, b));
                            break;
                        }
                        default:
                        {
                            string name = spec is ImportSpecifier named ? ExportName(named.Imported) : "default";
                            var b = target.Declare(local.Name, BindingKind.Import, 0);
                            b.ImportCell = new ImportCell(local.Name);
                            local.UserData = b;
                            analysis.Imports.Add((request, name, b));
                            break;
                        }
                    }
                }
                return;
            }
            case ExportNamedDeclaration { Declaration: Statement d }:
                DeclareLexical(d, target);
                return;
            case ExportNamedDeclaration { Source: { } source } ex:
            {
                var request = Request(source, ex.Attributes);
                AddRequest(analysis, request);
                foreach (var spec in ex.Specifiers)
                    analysis.IndirectExports.Add(new ExportEntry(ExportName(spec.Exported), request, ExportName(spec.Local), -1));
                return;
            }
            case ExportAllDeclaration all:
            {
                var request = Request(all.Source, all.Attributes);
                AddRequest(analysis, request);
                if (all.Exported is null)
                    analysis.StarExports.Add(new ExportEntry(null, request, null, -1));
                else
                    analysis.IndirectExports.Add(new ExportEntry(ExportName(all.Exported), request, null, -1));
                return;
            }
            case ExportDefaultDeclaration { Declaration: FunctionDeclaration { Id: null } fd }:
            {
                target.HoistedFunctions.Add(fd);
                analysis.Default = target.Declare(DefaultBinding, BindingKind.Function, fd.Start);
                return;
            }
            case ExportDefaultDeclaration { Declaration: ClassDeclaration { Id: null } cd }:
                analysis.Default = target.Declare(DefaultBinding, BindingKind.Class, cd.End);
                return;
            case ExportDefaultDeclaration { Declaration: Statement named }:
                DeclareLexical(named, target);
                return;
            case ExportDefaultDeclaration ed:
                analysis.Default = target.Declare(DefaultBinding, BindingKind.Let, ed.End);
                return;
            default:
                DeclareLexical(s, target);
                return;
        }
    }

    void VisitModuleItem(Statement s, ModuleAnalysis analysis)
    {
        // The module's scope, also from a chunk of its top level.
        var top = function.ChunkRoot.Scope;
        switch (s)
        {
            case ImportDeclaration or ExportAllDeclaration:
                return;
            case ExportNamedDeclaration { Declaration: Statement d }:
                Visit(d);
                foreach (var id in DeclaredNames(d))
                    analysis.LocalExports.Add((id, top.Find(id)));
                return;
            case ExportNamedDeclaration { Source: null } ex:
                foreach (var spec in ex.Specifiers)
                {
                    var local = (Identifier)spec.Local;
                    var b = Resolve(local.Name, local.Start) ?? throw JsException.SyntaxError($"Export '{local.Name}' is not defined in module");
                    analysis.LocalExports.Add((ExportName(spec.Exported), b));
                }
                return;
            case ExportNamedDeclaration:
                return;
            case ExportDefaultDeclaration { Declaration: FunctionDeclaration { Id: null } fd }:
            {
                var info = Function(fd, "default", FunctionKind.Normal);
                analysis.Default.Function = info;
                fd.UserData = info;
                analysis.LocalExports.Add(("default", analysis.Default));
                return;
            }
            case ExportDefaultDeclaration { Declaration: ClassDeclaration { Id: null } cd }:
                Class(cd, "default");
                analysis.LocalExports.Add(("default", analysis.Default));
                return;
            case ExportDefaultDeclaration { Declaration: FunctionDeclaration { Id: { } fid } named }:
                Visit(named);
                analysis.LocalExports.Add(("default", top.Find(fid.Name)));
                return;
            case ExportDefaultDeclaration { Declaration: ClassDeclaration { Id: { } cid } namedClass }:
                Visit(namedClass);
                analysis.LocalExports.Add(("default", top.Find(cid.Name)));
                return;
            case ExportDefaultDeclaration ed:
                Visit(ed.Declaration);
                analysis.LocalExports.Add(("default", analysis.Default));
                return;
            default:
                Visit(s);
                return;
        }
    }

    static IEnumerable<string> DeclaredNames(Statement d) => d switch
    {
        VariableDeclaration vd => vd.Declarations.SelectMany(x => BoundNames(x.Id)).Select(id => id.Name),
        FunctionDeclaration fd => [fd.Id.Name],
        ClassDeclaration cd => [cd.Id.Name],
        _ => [],
    };

    /// <summary>Whether the module's own code (not its functions) awaits.</summary>
    static bool HasTopLevelAwait(Node n)
    {
        switch (n)
        {
            case AwaitExpression or ForOfStatement { Await: true }:
                return true;
            case FunctionDeclaration or FunctionExpression or ArrowFunctionExpression or MethodDefinition or PropertyDefinition or StaticBlock:
                return false;
        }
        foreach (var c in n.ChildNodes)
            if (HasTopLevelAwait(c))
                return true;
        return false;
    }
}
