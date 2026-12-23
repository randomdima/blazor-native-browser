using System.Runtime.CompilerServices;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Css;
using BlazorNative.Dom;
using BlazorNative.Html;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// Shadow trees in the bindings (DOM §4.8; Browser-Plan WP6) over Blazor Native's shadow roots (its WE7): roots,
/// retargeting, what closed roots hide, and the sheets of a shadow tree (its <c>style</c> elements and adopted sheets).
/// </summary>
public static class Shadows
{
    private static readonly ConditionalWeakTable<ShadowRoot, ShadowRootState> States = new ConditionalWeakTable<ShadowRoot, ShadowRootState>();

    internal static void Forget(ShadowRoot root) => States.Remove(root);

    /// <summary>What a shadow root keeps beside the engine's: its <c>attachShadow</c> options and adopted sheets.</summary>
    internal sealed class ShadowRootState
    {
        public bool DelegatesFocus, Clonable, Serializable;
        public CssStyleSheetNative[] Adopted = [];
    }

    internal static ShadowRootState StateOf(ShadowRoot root) => States.GetValue(root, static _ => new ShadowRootState());

    /// <summary>The root of <paramref name="node"/>'s tree: its document, a shadow root, or a detached subtree's top.</summary>
    public static Node RootOf(Node node) => FlatTree.RootOf(node);

    /// <summary>Whether <paramref name="ancestor"/> is <paramref name="node"/> or a shadow-including ancestor of it (DOM §4.8).</summary>
    public static bool IsShadowIncludingInclusiveAncestor(Node ancestor, Node node)
    {
        for (Node n = node; n != null; n = n.Parent ?? (n as ShadowRoot)?.Host)
        {
            if (n == ancestor)
                return true;
        }
        return false;
    }

    /// <summary>"Retarget" <paramref name="a"/> against <paramref name="b"/> (DOM §4.8): its host, and that host's, until a tree <paramref name="b"/> is in.</summary>
    public static Node Retarget(Node a, Node b)
    {
        while (RootOf(a) is ShadowRoot root && (b == null || !IsShadowIncludingInclusiveAncestor(root, b)))
            a = root.Host;
        return a;
    }

    /// <summary>"Closed-shadow-hidden" (DOM §4.8): <paramref name="node"/> is in a closed shadow tree that <paramref name="from"/> is not in.</summary>
    public static bool ClosedHidden(Node node, Node from)
    {
        for (Node root = RootOf(node); root is ShadowRoot shadow; root = RootOf(shadow.Host))
        {
            if (shadow.Mode == ShadowRootMode.Closed && (from == null || !IsShadowIncludingInclusiveAncestor(shadow, from)))
                return true;
        }
        return false;
    }

    /// <summary>The elements that may have a shadow root (DOM §4.9 attachShadow step 3): valid custom element names and these.</summary>
    private static readonly HashSet<string> Attachable = new HashSet<string>(StringComparer.Ordinal)
    {
        "article", "aside", "blockquote", "body", "div", "footer", "h1", "h2", "h3", "h4", "h5", "h6", "header", "main", "nav", "p", "section", "span",
    };

    internal static ShadowRoot Attach(DomRealm dom, Element host, Dict_ShadowRootInit init)
    {
        if (host.Namespace != ElementNamespace.Html)
            throw DomError.NotSupported(dom, "Failed to execute 'attachShadow' on 'Element': This element does not support attachShadow");
        string name = host.Document.Atoms.Name(host.Tag);
        if (!Attachable.Contains(name) && !CustomElements.IsValidName(name))
            throw DomError.NotSupported(dom, $"Failed to execute 'attachShadow' on 'Element': '{name}' does not support attachShadow");
        if (CustomElements.DefinitionOf(host) is { DisableShadow: true })
            throw DomError.NotSupported(dom, "Failed to execute 'attachShadow' on 'Element': its custom element definition disables shadow");
        if (host.ShadowRoot != null)
            throw DomError.NotSupported(dom, "Failed to execute 'attachShadow' on 'Element': Shadow root cannot be created on a host which already hosts a shadow tree.");
        ShadowRoot root = host.AttachShadow(init.Mode == "closed" ? ShadowRootMode.Closed : ShadowRootMode.Open);
        ShadowRootState state = StateOf(root);
        (state.DelegatesFocus, state.Clonable, state.Serializable) = (init.DelegatesFocus, init.Clonable, init.Serializable);
        return root;
    }

    // ---- a shadow tree's sheets

    /// <summary>
    /// After a change in a shadow tree that may change its sheets (a <c>style</c> inserted or removed, its text set): the
    /// root's sheets read again. Only when a style element is involved, so other changes cost one walk up.
    /// </summary>
    internal static void Changed(Node changed)
    {
        if (!changed.Document.HasShadowRoots || RootOf(changed) is not ShadowRoot root)
            return;
        if (changed is Element { Tag: KnownAtoms.Style } || changed is TextNode { Parent: Element { Tag: KnownAtoms.Style } } || Contains(changed, KnownAtoms.Style))
            Refresh(root);
    }

    /// <summary>A removal from a shadow tree: <paramref name="parent"/> is where the node was.</summary>
    internal static void Removed(ParentNode parent, Node removed)
    {
        if (parent.Document?.HasShadowRoots == true && RootOf(parent) is ShadowRoot root && (removed is Element { Tag: KnownAtoms.Style } || Contains(removed, KnownAtoms.Style)))
            Refresh(root);
    }

    /// <summary>Before <paramref name="parent"/>'s children are replaced (innerHTML, textContent): whether they hold a
    /// sheet of a shadow tree, which <see cref="Replaced"/> then reads again; the children inserted are seen by
    /// <see cref="Changed"/>.</summary>
    /// <remarks>Every <c>textContent</c> set in a shadow tree parsed its sheets again: a third of the CSS parser's work in
    /// Speedometer's web component suites (sites/Speedometer-Plan.md, "W46, second step").</remarks>
    internal static bool HoldsSheet(ParentNode parent) =>
        parent.Document?.HasShadowRoots == true && (parent is Element { Tag: KnownAtoms.Style } || Contains(parent, KnownAtoms.Style)) && RootOf(parent) is ShadowRoot;

    internal static void Replaced(ParentNode parent)
    {
        if (RootOf(parent) is ShadowRoot root)
            Refresh(root);
    }

    private static bool Contains(Node node, int tag)
    {
        if (node is not ParentNode parent)
            return false;
        for (Node n = parent.FirstChild; n != null; n = Tree.Next(n, parent))
        {
            if (n is Element e && e.Tag == tag)
                return true;
        }
        return false;
    }

    /// <summary>The root's sheets: its <c>style</c> elements in tree order (not those of nested shadow trees), then its adopted sheets.</summary>
    internal static void Refresh(ShadowRoot root)
    {
        var sheets = new List<CssStyleSheet>();
        for (Node n = root.FirstChild; n != null; n = Tree.Next(n, root))
        {
            if (n is Element { Tag: KnownAtoms.Style, Namespace: ElementNamespace.Html } style)
                sheets.Add(Parsed(root.Document, style.TextContent));
        }
        foreach (CssStyleSheetNative adopted in StateOf(root).Adopted)
        {
            if (adopted.Sheet(root.Document.Atoms) is { } sheet)
                sheets.Add(sheet);
        }
        root.StyleSheets = sheets;
    }

    /// <summary>A document's shadow trees' style texts parsed, by text and the base URL: the instances of one component
    /// share their sheet's text, parsed once (a parsed sheet is immutable, and its atoms are the document's).</summary>
    private static readonly ConditionalWeakTable<Document, Dictionary<(string Base, string Text), CssStyleSheet>> ParsedSheets = new ConditionalWeakTable<Document, Dictionary<(string, string), CssStyleSheet>>();
    private const int ParsedSheetsKept = 256;

    private static CssStyleSheet Parsed(Document document, string text)
    {
        Dictionary<(string, string), CssStyleSheet> parsed = ParsedSheets.GetValue(document, static _ => new Dictionary<(string, string), CssStyleSheet>());
        if (parsed.TryGetValue((document.Source, text), out CssStyleSheet sheet))
            return sheet;
        if (parsed.Count >= ParsedSheetsKept)
            parsed.Clear();
        sheet = CssStyleSheet.Parse(text, "shadow style", CssOrigin.Author, document.Atoms, new Diagnostics(), document.Source);
        parsed.Add((document.Source, text), sheet);
        return sheet;
    }
}

public static partial class ElementImpl
{
    public static ShadowRoot attachShadow(DomRealm dom, Element self, Dict_ShadowRootInit init) => Shadows.Attach(dom, self, init);

    public static ShadowRoot get_shadowRoot(DomRealm dom, Element self) => self.ShadowRoot is { Mode: ShadowRootMode.Open } root ? root : null;
}

public static class SlottableImpl
{
    /// <summary>assignedSlot (DOM §4.2.9): the slot it is assigned to, when that slot's shadow root is open.</summary>
    public static Element get_assignedSlot(DomRealm dom, Node self)
        => FlatTree.SlotOf(self) is { } slot && Shadows.RootOf(slot) is ShadowRoot { Mode: ShadowRootMode.Open } ? slot : null;
}

public static class ShadowRootImpl
{
    public static string get_mode(DomRealm dom, ShadowRoot self) => self.Mode == ShadowRootMode.Closed ? "closed" : "open";
    public static Element get_host(DomRealm dom, ShadowRoot self) => self.Host;
    public static bool get_delegatesFocus(DomRealm dom, ShadowRoot self) => Shadows.StateOf(self).DelegatesFocus;
    public static string get_slotAssignment(DomRealm dom, ShadowRoot self) => "named";
    public static bool get_clonable(DomRealm dom, ShadowRoot self) => Shadows.StateOf(self).Clonable;
    public static bool get_serializable(DomRealm dom, ShadowRoot self) => Shadows.StateOf(self).Serializable;

    public static string get_innerHTML(DomRealm dom, ShadowRoot self) => HtmlSerializer.SerializeChildren(self);

    /// <summary>innerHTML's setter (HTML §8.5): parsed in the host as context, the result replacing the root's children.</summary>
    public static void set_innerHTML(DomRealm dom, ShadowRoot self, string value)
    {
        Element parsed = HtmlParser.ParseFragment(value, self.Host);
        DocumentFragment fragment = self.Document.CreateDocumentFragment();
        while (parsed.FirstChild is { } child)
            fragment.InsertBefore(child, null);
        Tree.ReplaceAll(fragment, self);
    }
}

public static class HTMLSlotElementImpl
{
    /// <summary>assignedNodes (HTML §4.12.4): the nodes assigned to the slot; with <c>flatten</c>, slots among them replaced by theirs, and the fallback content when none.</summary>
    public static Node[] assignedNodes(DomRealm dom, Element self, Dict_AssignedNodesOptions options) => [.. Assigned(self, options.Flatten)];

    public static Element[] assignedElements(DomRealm dom, Element self, Dict_AssignedNodesOptions options) => [.. Assigned(self, options.Flatten).OfType<Element>()];

    private static List<Node> Assigned(Element slot, bool flatten)
    {
        var nodes = new List<Node>();
        if (Shadows.RootOf(slot) is not ShadowRoot root)
            return nodes;
        root.AssignedNodes(slot, nodes);
        if (!flatten)
            return nodes;
        if (nodes.Count == 0)
        {
            for (Node child = slot.FirstChild; child != null; child = child.NextSibling)
                nodes.Add(child);
        }
        var flat = new List<Node>();
        foreach (Node node in nodes)
        {
            if (node is Element e && FlatTree.IsShadowSlot(e))
                flat.AddRange(Assigned(e, flatten: true));
            else
                flat.Add(node);
        }
        return flat;
    }
}
