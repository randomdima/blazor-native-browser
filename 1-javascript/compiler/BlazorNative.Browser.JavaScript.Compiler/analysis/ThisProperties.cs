using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// How many distinct properties a constructor assigns on <c>this</c> (<c>this.x = …</c>, outside nested functions other
/// than arrows), plus a class's instance fields: the preset size its instances start with (Browser-Plan §3.5, "sized per
/// allocation site"), so the first instances share the shapes of the rest instead of growing into another layout.
/// </summary>
static class ThisProperties
{
    public static int Count(FunctionInfo info)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (info.Node is IFunction { Body: { } body })
            Walk(body, names);
        int fields = info.Class?.InstanceInitializer?.Elements.Count(e => e.PrivateName is null) ?? 0;
        return names.Count + fields;
    }

    static void Walk(Node n, HashSet<string> names)
    {
        switch (n)
        {
            case null:
                return;
            case FunctionExpression or FunctionDeclaration or ClassDeclaration or ClassExpression:
                return;
            case AssignmentExpression { Left: MemberExpression { Object: ThisExpression, Computed: false, Property: Identifier p } } a:
                names.Add(p.Name);
                Walk(a.Right, names);
                return;
        }
        foreach (var c in n.ChildNodes)
            Walk(c, names);
    }
}
