using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>Binding and assignment patterns (destructuring), and formal parameters with defaults, patterns and rest.</summary>
sealed partial class Analyzer
{
    /// <summary>BoundNames of a binding target: the identifiers a pattern declares, in source order.</summary>
    public static IEnumerable<Identifier> BoundNames(Node target)
    {
        switch (target)
        {
            case Identifier id:
                yield return id;
                break;
            case AssignmentPattern ap:
                foreach (var id in BoundNames(ap.Left))
                    yield return id;
                break;
            case RestElement re:
                foreach (var id in BoundNames(re.Argument))
                    yield return id;
                break;
            case ArrayPattern arr:
                foreach (var element in arr.Elements)
                    if (element is not null)
                        foreach (var id in BoundNames(element))
                            yield return id;
                break;
            case ObjectPattern obj:
                foreach (var p in obj.Properties)
                {
                    var value = p is Property prop ? prop.Value : ((RestElement)p).Argument;
                    foreach (var id in BoundNames(value))
                        yield return id;
                }
                break;
        }
    }

    /// <summary>A pattern's identifiers written (declared when <paramref name="declaration"/>), and its defaults, computed
    /// keys and member targets visited.</summary>
    void VisitPattern(Node target, bool declaration)
    {
        switch (target)
        {
            case Identifier id:
                Write(id, id, declaration);
                return;
            case AssignmentPattern ap:
                VisitPattern(ap.Left, declaration);
                Visit(ap.Right);
                return;
            case RestElement re:
                VisitPattern(re.Argument, declaration);
                return;
            case ArrayPattern arr:
                foreach (var element in arr.Elements)
                    if (element is not null)
                        VisitPattern(element, declaration);
                return;
            case ObjectPattern obj:
                foreach (var p in obj.Properties)
                {
                    if (p is Property prop)
                    {
                        if (prop.Computed)
                            Visit(prop.Key);
                        VisitPattern(prop.Value, declaration);
                    }
                    else
                        VisitPattern(((RestElement)p).Argument, declaration);
                }
                return;
            default:
                Visit(target);
                return;
        }
    }

    /// <summary>Whether a parameter list has defaults, patterns or a rest element (not IsSimpleParameterList).</summary>
    public static bool HasParameterExpressions(IFunction f)
    {
        foreach (var p in f.Params)
            if (p is not Identifier)
                return true;
        return false;
    }

    /// <summary>
    /// Declares the formal parameters: <see cref="FunctionInfo.Parameters"/> holds one binding per parameter (a hidden
    /// one, <c>%i</c>, for a pattern), the names a pattern binds are parameter bindings too. With parameter expressions,
    /// a parameter read before its own position (by an earlier default) is in its temporal dead zone.
    /// </summary>
    /// <summary>ExpectedArgumentCount: the parameters before the first with a default or the rest element.</summary>
    static int FormalLength(IFunction f)
    {
        int length = 0;
        foreach (var p in f.Params)
        {
            if (p is AssignmentPattern or RestElement)
                break;
            length++;
        }
        return length;
    }

    void DeclareParameters(FunctionInfo info, IFunction f)
    {
        bool expressions = HasParameterExpressions(f);
        for (int i = 0; i < f.Params.Count; i++)
        {
            var p = f.Params[i];
            Node target = p;
            if (p is AssignmentPattern ap)
                target = ap.Left;
            else if (p is RestElement re)
            {
                target = re.Argument;
                info.HasRest = true;
            }
            int end = expressions ? p.End : 0;
            Binding b;
            if (target is Identifier pid)
            {
                b = info.Scope.Declare(pid.Name, BindingKind.Parameter, end);
                pid.UserData = b;
            }
            else
            {
                b = info.Scope.Declare("%" + i, BindingKind.Parameter, 0);
                foreach (var id in BoundNames(target))
                    id.UserData = info.Scope.Declare(id.Name, BindingKind.Parameter, end);
            }
            if (expressions && b.DeclarationEnd < end)
                b.DeclarationEnd = end;
            info.Parameters.Add(b);
        }
        info.Code.Length = FormalLength(f);
        info.HasParameterExpressions = expressions;
        parameterExpressions++;
        for (int i = 0; i < f.Params.Count; i++)
        {
            var p = f.Params[i];
            Node target = p switch { AssignmentPattern ap => ap.Left, RestElement re => re.Argument, _ => p };
            if (p is AssignmentPattern def)
                Visit(def.Right);
            if (target is not Identifier)
                VisitPattern(target, declaration: true);
        }
        parameterExpressions--;
    }

    /// <summary>Inside a parameter list's expressions (defaults, computed keys of patterns).</summary>
    int parameterExpressions;
}
