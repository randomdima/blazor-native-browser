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

    /// <summary>DOM §4.2.1's host-including inclusive ancestor: a template's contents count their template and its ancestors.</summary>
    private static bool IsHostIncludingInclusiveAncestor(Node ancestor, Node node)
    {
        for (Node n = node; n != null; n = n.Parent ?? (n as DocumentFragment)?.TemplateHost)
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
        if (IsHostIncludingInclusiveAncestor(node, parent))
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
        Insert((ParentNode)parent, node, reference);
        return node;
    }

    /// <summary>"Insert" (§4.2.3): <paramref name="node"/>, or a fragment's children, before <paramref name="reference"/> (null: last), its records queued.</summary>
    public static void Insert(ParentNode parent, Node node, Node reference)
    {
        // Adopt's "remove" first (§4.4): a node moved within its tree leaves it, so its custom elements are told they
        // were disconnected before they are connected again, as Shady DOM's distribution expects of a move.
        if (node is not DocumentFragment && node.Parent != null)
            Remove(node);
        Node[] inserted = node is DocumentFragment fragment ? Children(fragment) : null;
        InsertObserved(parent, node, reference);
        foreach (Node n in inserted ?? [node])
        {
            Shadows.Changed(n);
            CustomElements.Inserted(n);
            HTMLImageElementImpl.Inserted(n);
            LinkLoads.Inserted(n);
            Frames.Inserted(n);
        }
        HTMLScriptElementImpl.ChildrenChanged(parent);
        HTMLScriptElementImpl.Connected(inserted ?? [node]);
    }

    private static void InsertObserved(ParentNode parent, Node node, Node reference)
    {
        if (Mutations.Active)
        {
            Node[] added = Leaving(node);
            Node previous = reference != null ? reference.PreviousSibling : parent.LastChild;
            if (previous == node)
                previous = node.PreviousSibling;
            Mutations.ChildList(parent, added, [], previous, reference);
        }
        parent.InsertBefore(node, reference);
    }

    /// <summary>
    /// The nodes an insertion of <paramref name="node"/> adds, the records of where they leave queued first: a fragment's
    /// children leave it (§4.2.3 insert step 4), a node in a tree leaves its parent (adopt's remove).
    /// </summary>
    private static Node[] Leaving(Node node)
    {
        if (node is DocumentFragment fragment)
        {
            Node[] children = Children(fragment);
            foreach (Node c in children)
                Mutations.Removing(c, fragment);
            Mutations.ChildList(fragment, [], children, null, null);
            return children;
        }
        if (node.Parent is { } old)
        {
            Mutations.Removing(node, old);
            Mutations.ChildList(old, [], [node], node.PreviousSibling, node.NextSibling);
        }
        return [node];
    }

    private static Node[] Children(ParentNode parent)
    {
        var list = new List<Node>();
        for (Node c = parent.FirstChild; c != null; c = c.NextSibling)
            list.Add(c);
        return [.. list];
    }

    /// <summary>"Remove" (§4.2.3): <paramref name="child"/> out of its parent, its record queued.</summary>
    public static void Remove(Node child)
    {
        if (child.Parent is not { } parent)
            return;
        if (Mutations.Active)
        {
            Mutations.Removing(child, parent);
            Mutations.ChildList(parent, [], [child], child.PreviousSibling, child.NextSibling);
        }
        List<Element> leaving = CustomElements.Leaving(child), frames = Frames.Leaving(child);
        Document document = child.Document;
        parent.RemoveChild(child);
        Shadows.Removed(parent, child);
        CustomElements.Removed(leaving);
        Frames.Removed(document, frames);
    }

    /// <summary>"Replace" (§4.2.3).</summary>
    public static Node Replace(DomRealm dom, Node child, Node node, Node parent)
    {
        EnsureValid(dom, node, parent, child, replacing: true);
        Node reference = child.NextSibling;
        if (reference == node)
            reference = node.NextSibling;
        if (node != child && node is not DocumentFragment && node.Parent != null)
            Remove(node);
        var p = (ParentNode)parent;
        if (Mutations.Active)
        {
            Node previous = child.PreviousSibling == node ? node.PreviousSibling : child.PreviousSibling;
            Mutations.Removing(child, p);
            Node[] removed = [child];
            // A node replacing itself was removed as the child: its insertion adopts it from no parent.
            Node[] added = child == node ? [node] : Leaving(node);
            Mutations.ChildList(p, added, removed, previous, reference);
        }
        List<Element> leaving = child != node ? CustomElements.Leaving(child) : null, frames = child != node ? Frames.Leaving(child) : null;
        Document document = child.Document;
        Node[] inserted = node is DocumentFragment fragment ? Children(fragment) : [node];
        if (child != node)
            p.RemoveChild(child);
        p.InsertBefore(node, reference);
        Shadows.Removed(p, child);
        CustomElements.Removed(leaving);
        Frames.Removed(document, frames);
        foreach (Node n in inserted)
        {
            Shadows.Changed(n);
            CustomElements.Inserted(n);
            HTMLImageElementImpl.Inserted(n);
            LinkLoads.Inserted(n);
            Frames.Inserted(n);
        }
        HTMLScriptElementImpl.ChildrenChanged(p);
        HTMLScriptElementImpl.Connected(inserted);
        return child;
    }

    /// <summary>"Pre-remove" (§4.2.3).</summary>
    public static Node PreRemove(DomRealm dom, Node child, Node parent)
    {
        if (child.Parent != parent)
            throw DomError.NotFound(dom, "The node to be removed is not a child of this node.");
        Remove(child);
        return child;
    }

    /// <summary>"Replace all" (§4.2.3) with <paramref name="node"/> (null: none): one record of what left and what came.</summary>
    public static void ReplaceAll(Node node, ParentNode parent)
    {
        if (Mutations.Active)
        {
            Node[] removed = Children(parent);
            foreach (Node c in removed)
                Mutations.Removing(c, parent);
            // A child of the parent itself was removed with the rest: its insertion adopts it from no parent.
            Node[] added = node == null ? [] : node.Parent == parent ? [node] : Leaving(node);
            Mutations.ChildList(parent, added, removed, null, null);
        }
        List<Element> leaving = null, frames = null;
        for (Node c = parent.FirstChild; c != null; c = c.NextSibling)
        {
            if (CustomElements.Leaving(c) is { } some)
                (leaving ??= new List<Element>()).AddRange(some);
            if (Frames.Leaving(c) is { } framed)
                (frames ??= new List<Element>()).AddRange(framed);
        }
        Node[] inserted = node is DocumentFragment fragment ? Children(fragment) : node == null ? [] : [node];
        bool heldSheet = parent.FirstChild != null && Shadows.HoldsSheet(parent);
        while (parent.FirstChild != null)
            parent.RemoveChild(parent.FirstChild);
        if (node != null)
            parent.InsertBefore(node, null);
        if (heldSheet)
            Shadows.Replaced(parent);
        CustomElements.Removed(leaving);
        Frames.Removed(parent.Document ?? parent as Document, frames);
        foreach (Node n in inserted)
        {
            Shadows.Changed(n);
            CustomElements.Inserted(n);
            HTMLImageElementImpl.Inserted(n);
            LinkLoads.Inserted(n);
            Frames.Inserted(n);
        }
        if (node != null)
            HTMLScriptElementImpl.ChildrenChanged(parent);
        HTMLScriptElementImpl.Connected(inserted);
    }

    /// <summary>"Convert nodes into a node" (§4.2.6): strings become text, several nodes a fragment.</summary>
    public static Node FromNodes(Document document, Union_Node_or_DOMString[] nodes)
    {
        if (nodes.Length == 1)
            return nodes[0].Which == 0 ? nodes[0].V0 : document.CreateText(nodes[0].V1);
        DocumentFragment fragment = document.CreateDocumentFragment();
        foreach (Union_Node_or_DOMString n in nodes)
            Insert(fragment, n.Which == 0 ? n.V0 : document.CreateText(n.V1), null);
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
