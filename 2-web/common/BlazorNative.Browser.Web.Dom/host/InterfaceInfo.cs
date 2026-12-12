using System.Runtime.CompilerServices;
using BlazorNative.Browser.JavaScript;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// One bound interface in one realm: its prototype and interface object, and its bound ancestors' ids by depth, which a
/// brand check reads (an object implements interface <c>id</c> at depth <c>d</c> when <c>Ancestors[d] == id</c>).
/// </summary>
public sealed class InterfaceInfo
{
    public InterfaceInfo(DomRealm dom, string name, int id, InterfaceInfo parent)
    {
        Dom = dom;
        Name = name;
        Id = id;
        Parent = parent;
        Ancestors = parent == null ? [id] : [.. parent.Ancestors, id];
    }

    public DomRealm Dom { get; }
    public string Name { get; }
    public int Id { get; }
    public InterfaceInfo Parent { get; }
    public int[] Ancestors { get; }
    public JsObject Prototype { get; internal set; }
    public NativeFunction InterfaceObject { get; internal set; }

    /// <summary>The [LegacyUnforgeable] members, copied onto each instance as it is made; null for none.</summary>
    public JsObject Unforgeable { get; internal set; }

    /// <summary>The shape new instances start with: the prototype and two inline slots for expandos.</summary>
    public Shape InstanceShape => _shape ??= Shape.Root(Prototype, 2);

    private Shape _shape;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Is(int id, int depth)
    {
        int[] ancestors = Ancestors;
        return (uint)depth < (uint)ancestors.Length && ancestors[depth] == id;
    }

    public bool Inherits(int id)
    {
        foreach (int a in Ancestors)
        {
            if (a == id)
                return true;
        }
        return false;
    }

    public override string ToString() => Name;
}
