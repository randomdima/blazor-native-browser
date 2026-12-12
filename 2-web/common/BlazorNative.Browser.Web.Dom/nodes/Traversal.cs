using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>What TreeWalker and NodeIterator share (DOM §6): the root, whatToShow, the filter, and "filter" itself.</summary>
public abstract class TraversalNative(Node root, uint whatToShow, JsObject filter) : DomNative
{
    public const short Accept = 1, Reject = 2, Skip = 3;

    public Node Root => root;
    public uint WhatToShow => whatToShow;
    public JsObject Filter => filter;
    private bool _active;

    /// <summary>"Filter" (§6.1): whatToShow first, then the callback, never re-entered.</summary>
    public short FilterNode(DomRealm dom, Node node)
    {
        if (_active)
            throw DomError.InvalidState(dom, "The filter is already running.");
        int type = NodeImpl.get_nodeType(dom, node);
        if ((whatToShow >> (type - 1) & 1) == 0)
            return Skip;
        if (filter == null)
            return Accept;
        _active = true;
        try
        {
            JsValue result = filter is JsFunction f
                ? f.Call1(JsValue.Undefined, Host.Wrap(dom, node))
                : filter.Get("acceptNode") is { O: JsFunction accept }
                    ? accept.Call1(new JsValue(filter), Host.Wrap(dom, node))
                    : throw JsException.TypeError("The filter's acceptNode is not a function");
            return (short)Conversions.ToInt32(result);
        }
        finally
        {
            _active = false;
        }
    }
}

public sealed class TreeWalkerNative : TraversalNative
{
    public TreeWalkerNative(Node root, uint whatToShow, JsObject filter) : base(root, whatToShow, filter) => Current = root;

    public Node Current;
}

public sealed class NodeIteratorNative(Node root, uint whatToShow, JsObject filter) : TraversalNative(root, whatToShow, filter)
{
    public Node Reference = root;
    public bool PointerBefore = true;
}

public static class TreeWalkerImpl
{
    public static Node get_root(DomRealm dom, TreeWalkerNative self) => self.Root;
    public static uint get_whatToShow(DomRealm dom, TreeWalkerNative self) => self.WhatToShow;
    public static JsObject get_filter(DomRealm dom, TreeWalkerNative self) => self.Filter;
    public static Node get_currentNode(DomRealm dom, TreeWalkerNative self) => self.Current;
    public static void set_currentNode(DomRealm dom, TreeWalkerNative self, Node node) => self.Current = node;

    public static Node parentNode(DomRealm dom, TreeWalkerNative self)
    {
        Node node = self.Current;
        while (node != null && node != self.Root)
        {
            node = node.Parent;
            if (node != null && self.FilterNode(dom, node) == TraversalNative.Accept)
                return self.Current = node;
        }
        return null;
    }

    private static Node First(Node n) => (n as ParentNode)?.FirstChild;
    private static Node Last(Node n) => (n as ParentNode)?.LastChild;

    /// <summary>"Traverse children" (§6.2).</summary>
    private static Node TraverseChildren(DomRealm dom, TreeWalkerNative self, bool first)
    {
        Node node = first ? First(self.Current) : Last(self.Current);
        while (node != null)
        {
            short result = self.FilterNode(dom, node);
            if (result == TraversalNative.Accept)
                return self.Current = node;
            if (result == TraversalNative.Skip && (first ? First(node) : Last(node)) is { } child)
            {
                node = child;
                continue;
            }
            while (node != null)
            {
                Node sibling = first ? node.NextSibling : node.PreviousSibling;
                if (sibling != null)
                {
                    node = sibling;
                    break;
                }
                Node parent = node.Parent;
                if (parent == null || parent == self.Root || parent == self.Current)
                    return null;
                node = parent;
            }
        }
        return null;
    }

    public static Node firstChild(DomRealm dom, TreeWalkerNative self) => TraverseChildren(dom, self, first: true);
    public static Node lastChild(DomRealm dom, TreeWalkerNative self) => TraverseChildren(dom, self, first: false);

    /// <summary>"Traverse siblings" (§6.2).</summary>
    private static Node TraverseSiblings(DomRealm dom, TreeWalkerNative self, bool next)
    {
        Node node = self.Current;
        if (node == self.Root)
            return null;
        while (true)
        {
            Node sibling = next ? node.NextSibling : node.PreviousSibling;
            while (sibling != null)
            {
                node = sibling;
                short result = self.FilterNode(dom, node);
                if (result == TraversalNative.Accept)
                    return self.Current = node;
                sibling = next ? First(node) : Last(node);
                if (result == TraversalNative.Reject || sibling == null)
                    sibling = next ? node.NextSibling : node.PreviousSibling;
            }
            node = node.Parent;
            if (node == null || node == self.Root)
                return null;
            if (self.FilterNode(dom, node) == TraversalNative.Accept)
                return null;
        }
    }

    public static Node nextSibling(DomRealm dom, TreeWalkerNative self) => TraverseSiblings(dom, self, next: true);
    public static Node previousSibling(DomRealm dom, TreeWalkerNative self) => TraverseSiblings(dom, self, next: false);

    public static Node previousNode(DomRealm dom, TreeWalkerNative self)
    {
        Node node = self.Current;
        while (node != self.Root)
        {
            Node sibling = node.PreviousSibling;
            while (sibling != null)
            {
                node = sibling;
                short result = self.FilterNode(dom, node);
                while (result != TraversalNative.Reject && Last(node) is { } last)
                {
                    node = last;
                    result = self.FilterNode(dom, node);
                }
                if (result == TraversalNative.Accept)
                    return self.Current = node;
                sibling = node.PreviousSibling;
            }
            if (node == self.Root || node.Parent == null)
                return null;
            node = node.Parent;
            if (self.FilterNode(dom, node) == TraversalNative.Accept)
                return self.Current = node;
        }
        return null;
    }

    public static Node nextNode(DomRealm dom, TreeWalkerNative self)
    {
        Node node = self.Current;
        short result = TraversalNative.Accept;
        while (true)
        {
            while (result != TraversalNative.Reject && First(node) is { } child)
            {
                node = child;
                result = self.FilterNode(dom, node);
                if (result == TraversalNative.Accept)
                    return self.Current = node;
            }
            Node sibling = null;
            for (Node temporary = node; temporary != null; temporary = temporary.Parent)
            {
                if (temporary == self.Root)
                    return null;
                sibling = temporary.NextSibling;
                if (sibling != null)
                    break;
            }
            if (sibling == null)
                return null;
            node = sibling;
            result = self.FilterNode(dom, node);
            if (result == TraversalNative.Accept)
                return self.Current = node;
        }
    }
}

public static class NodeIteratorImpl
{
    public static Node get_root(DomRealm dom, NodeIteratorNative self) => self.Root;
    public static Node get_referenceNode(DomRealm dom, NodeIteratorNative self) => self.Reference;
    public static bool get_pointerBeforeReferenceNode(DomRealm dom, NodeIteratorNative self) => self.PointerBefore;
    public static uint get_whatToShow(DomRealm dom, NodeIteratorNative self) => self.WhatToShow;
    public static JsObject get_filter(DomRealm dom, NodeIteratorNative self) => self.Filter;
    public static void detach(DomRealm dom, NodeIteratorNative self)
    {
    }

    /// <summary>"Traverse" (§6.1): no pre-removing steps yet, so a removed reference node is not followed (Tech-Debt W12).</summary>
    private static Node Traverse(DomRealm dom, NodeIteratorNative self, bool next)
    {
        Node node = self.Reference;
        bool before = self.PointerBefore;
        while (true)
        {
            if (next)
            {
                if (!before)
                {
                    node = Tree.Next(node, self.Root);
                    if (node == null)
                        return null;
                }
                else
                    before = false;
            }
            else
            {
                if (before)
                {
                    node = Tree.Previous(node, self.Root);
                    if (node == null)
                        return null;
                }
                else
                    before = true;
            }
            if (self.FilterNode(dom, node) == TraversalNative.Accept)
                break;
        }
        self.Reference = node;
        self.PointerBefore = before;
        return node;
    }

    public static Node nextNode(DomRealm dom, NodeIteratorNative self) => Traverse(dom, self, next: true);
    public static Node previousNode(DomRealm dom, NodeIteratorNative self) => Traverse(dom, self, next: false);
}
