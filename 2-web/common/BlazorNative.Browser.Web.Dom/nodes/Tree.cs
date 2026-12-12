using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// The DOM's mutation algorithms (DOM §4.2.3) over the engine's tree: the validity checks that name each failure (a
/// HierarchyRequestError, a NotFoundError), then the engine's own insertion, which adopts a node of another document and
/// inserts a fragment's children in its place.
/// </summary>
public static class Tree
{
    public static bool IsCharacterData(Node n) => n is TextNode or Comment;

    /// <summary>Whether <paramref name="ancestor"/> is <paramref name="node"/> or one of its ancestors.</summary>
    public static bool IsInclusiveAncestor(Node ancestor, Node node)
    {
        for (Node n = node; n != null; n = n.Parent)
        {
            if (n == ancestor)
                return true;
        }
        return false;
    }

    public static Node Root(Node node)
    {
        Node n = node;
        while (n.Parent != null)
            n = n.Parent;
        return n;
    }

    /// <summary>"Ensure pre-insertion validity" (§4.2.3), and for a replacement its variant ("replace", steps 1–6).</summary>
    public static void EnsureValid(DomRealm dom, Node node, Node parent, Node child, bool replacing)
    {
        if (parent is not (Document or DocumentFragment or Element))
            throw DomError.HierarchyRequest(dom, "The parent cannot have children.");
        if (IsInclusiveAncestor(node, parent))
            throw DomError.HierarchyRequest(dom, "The new child contains the parent.");
        if (child != null && child.Parent != parent)
            throw DomError.NotFound(dom, replacing ? "The node to be replaced is not a child of this node." : "The node before which the new node is to be inserted is not a child of this node.");
        if (node is not (DocumentFragment or DocumentType or Element or TextNode or Comment))
            throw DomError.HierarchyRequest(dom, "The node cannot be inserted.");
        if (node is TextNode && parent is Document || node is DocumentType && parent is not Document)
            throw DomError.HierarchyRequest(dom, $"A {(node is TextNode ? "text node" : "doctype")} cannot be a child of this node.");
        if (parent is not Document document)
            return;
        switch (node)
        {
            case DocumentFragment fragment:
                int elements = 0;
                for (Node c = fragment.FirstChild; c != null; c = c.NextSibling)
                {
                    if (c is Element)
                        elements++;
                    else if (c is TextNode)
                        throw DomError.HierarchyRequest(dom, "A document cannot hold text.");
                }
                if (elements > 1 || elements == 1 && (HasElementChild(document, replacing ? child : null) || child is DocumentType || child != null && DoctypeAfter(child)))
                    throw DomError.HierarchyRequest(dom, "A document has one root element.");
                break;
            case Element:
                if (HasElementChild(document, replacing ? child : null) || child is DocumentType && !replacing || child != null && DoctypeAfter(child))
                    throw DomError.HierarchyRequest(dom, "A document has one root element, after its doctype.");
                break;
            case DocumentType:
                for (Node c = document.FirstChild; c != null; c = c.NextSibling)
                {
                    if (c is DocumentType && c != (replacing ? child : null))
                        throw DomError.HierarchyRequest(dom, "A document has one doctype.");
                }
                if (child != null && ElementBefore(child) || child == null && document.FirstElementChild != null)
                    throw DomError.HierarchyRequest(dom, "The doctype must come before the root element.");
                break;
        }
    }

    private static bool HasElementChild(Document document, Node except)
    {
        for (Node c = document.FirstChild; c != null; c = c.NextSibling)
        {
            if (c is Element && c != except)
                return true;
        }
        return false;
    }

    private static bool DoctypeAfter(Node child)
    {
        for (Node c = child.NextSibling; c != null; c = c.NextSibling)
        {
            if (c is DocumentType)
                return true;
        }
        return false;
    }

    private static bool ElementBefore(Node child)
    {
        for (Node c = child.PreviousSibling; c != null; c = c.PreviousSibling)
        {
            if (c is Element)
                return true;
        }
        return false;
    }

    /// <summary>"Pre-insert" (§4.2.3).</summary>
    public static Node PreInsert(DomRealm dom, Node node, Node parent, Node child)
    {
        EnsureValid(dom, node, parent, child, replacing: false);
        Node reference = child == node ? node.NextSibling : child;
        ((ParentNode)parent).InsertBefore(node, reference);
        return node;
    }

    /// <summary>"Replace" (§4.2.3).</summary>
    public static Node Replace(DomRealm dom, Node child, Node node, Node parent)
    {
        EnsureValid(dom, node, parent, child, replacing: true);
        Node reference = child.NextSibling;
        if (reference == node)
            reference = node.NextSibling;
        var p = (ParentNode)parent;
        if (child != node)
            p.RemoveChild(child);
        p.InsertBefore(node, reference);
        return child;
    }

    /// <summary>"Pre-remove" (§4.2.3).</summary>
    public static Node PreRemove(DomRealm dom, Node child, Node parent)
    {
        if (child.Parent != parent)
            throw DomError.NotFound(dom, "The node to be removed is not a child of this node.");
        ((ParentNode)parent).RemoveChild(child);
        return child;
    }

    /// <summary>"Replace all" (§4.2.3) with <paramref name="node"/> (null: none).</summary>
    public static void ReplaceAll(Node node, ParentNode parent)
    {
        while (parent.FirstChild != null)
            parent.RemoveChild(parent.FirstChild);
        if (node != null)
            parent.InsertBefore(node, null);
    }

    /// <summary>"Convert nodes into a node" (§4.2.6): strings become text, several nodes a fragment.</summary>
    public static Node FromNodes(Document document, Union_Node_or_DOMString[] nodes)
    {
        if (nodes.Length == 1)
            return nodes[0].Which == 0 ? nodes[0].V0 : document.CreateText(nodes[0].V1);
        DocumentFragment fragment = document.CreateDocumentFragment();
        foreach (Union_Node_or_DOMString n in nodes)
            fragment.InsertBefore(n.Which == 0 ? n.V0 : document.CreateText(n.V1), null);
        return fragment;
    }

    /// <summary>The descendants of <paramref name="root"/> in tree order (not itself).</summary>
    public static IEnumerable<Node> Descendants(Node root)
    {
        if (root is not ParentNode p)
            yield break;
        for (Node n = p.FirstChild; n != null; n = Next(n, root))
            yield return n;
    }

    /// <summary>The node after <paramref name="node"/> in tree order within <paramref name="root"/>, or null.</summary>
    public static Node Next(Node node, Node root)
    {
        if (node is ParentNode { FirstChild: { } first })
            return first;
        for (Node n = node; n != null && n != root; n = n.Parent)
        {
            if (n.NextSibling != null)
                return n.NextSibling;
        }
        return null;
    }

    /// <summary>The node before <paramref name="node"/> in tree order within <paramref name="root"/>, or null.</summary>
    public static Node Previous(Node node, Node root)
    {
        if (node == root)
            return null;
        if (node.PreviousSibling is { } previous)
        {
            while (previous is ParentNode { LastChild: { } last })
                previous = last;
            return previous;
        }
        return node.Parent;
    }

    public static int Index(Node node)
    {
        int i = 0;
        for (Node n = node.PreviousSibling; n != null; n = n.PreviousSibling)
            i++;
        return i;
    }

    public static int Length(Node node) => node switch
    {
        TextNode t => t.Data.Length,
        Comment c => c.Data.Length,
        DocumentType => 0,
        ParentNode p => Count(p),
        _ => 0,
    };

    private static int Count(ParentNode p)
    {
        int n = 0;
        for (Node c = p.FirstChild; c != null; c = c.NextSibling)
            n++;
        return n;
    }

    /// <summary>The text of the node's text descendants (DOM's descendant text content).</summary>
    public static string DescendantText(Node node)
    {
        if (node is not ParentNode p)
            return "";
        if (p.FirstChild is TextNode only && only.NextSibling == null)
            return only.Data;
        var text = new System.Text.StringBuilder();
        foreach (Node n in Descendants(node))
        {
            if (n is TextNode t)
                text.Append(t.Data);
        }
        return text.ToString();
    }
}
