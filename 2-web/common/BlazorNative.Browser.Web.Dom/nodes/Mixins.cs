using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>ParentNode (DOM §4.2.6): element children, the variadic insertions and the selector queries.</summary>
public static class ParentNodeImpl
{
    public static HtmlCollectionNative get_children(DomRealm dom, ParentNode self) => HtmlCollectionNative.Children(dom, self);
    public static Element get_firstElementChild(DomRealm dom, ParentNode self) => self.FirstElementChild;

    public static Element get_lastElementChild(DomRealm dom, ParentNode self)
    {
        for (Node n = self.LastChild; n != null; n = n.PreviousSibling)
        {
            if (n is Element e)
                return e;
        }
        return null;
    }

    public static uint get_childElementCount(DomRealm dom, ParentNode self)
    {
        uint count = 0;
        for (Element e = self.FirstElementChild; e != null; e = e.NextElementSibling)
            count++;
        return count;
    }

    private static Document DocumentOf(Node n) => n as Document ?? n.Document;

    public static void prepend(DomRealm dom, ParentNode self, Union_Node_or_DOMString[] nodes) => Tree.PreInsert(dom, Tree.FromNodes(DocumentOf(self), nodes), self, self.FirstChild);

    public static void append(DomRealm dom, ParentNode self, Union_Node_or_DOMString[] nodes) => Tree.PreInsert(dom, Tree.FromNodes(DocumentOf(self), nodes), self, null);

    public static void replaceChildren(DomRealm dom, ParentNode self, Union_Node_or_DOMString[] nodes)
    {
        Node node = Tree.FromNodes(DocumentOf(self), nodes);
        Tree.EnsureValid(dom, node, self, null, replacing: false);
        Tree.ReplaceAll(node, self);
    }

    public static Element querySelector(DomRealm dom, ParentNode self, string selectors) => SelectorQuery.First(self, ElementImpl.Selectors(dom, self, selectors));

    public static NodeListNative querySelectorAll(DomRealm dom, ParentNode self, string selectors)
    {
        var found = new List<Element>();
        SelectorQuery.All(self, ElementImpl.Selectors(dom, self, selectors), found);
        return Host.Make(dom, new StaticNodeList(found), InterfaceIds.NodeList);
    }
}

public static class NonElementParentNodeImpl
{
    public static Element getElementById(DomRealm dom, ParentNode self, string id)
    {
        if (self is Document document)
            return document.GetElementById(id);
        for (Element e = SelectorQuery.Next(self, self); e != null; e = SelectorQuery.Next(e, self))
        {
            if (e.GetAttribute(KnownAtoms.Id) == id)
                return e;
        }
        return null;
    }
}

/// <summary>ChildNode (§4.2.8): before, after, replaceWith, remove.</summary>
public static class ChildNodeImpl
{
    private static Node ViableSibling(Node from, Union_Node_or_DOMString[] nodes, bool previous)
    {
        for (Node n = from; n != null; n = previous ? n.PreviousSibling : n.NextSibling)
        {
            if (!nodes.Any(x => x.Which == 0 && x.V0 == n))
                return n;
        }
        return null;
    }

    public static void before(DomRealm dom, Node self, Union_Node_or_DOMString[] nodes)
    {
        if (self.Parent is not { } parent)
            return;
        Node previous = ViableSibling(self.PreviousSibling, nodes, previous: true);
        Node node = Tree.FromNodes(self.Document, nodes);
        Tree.PreInsert(dom, node, parent, previous == null ? parent.FirstChild : previous.NextSibling);
    }

    public static void after(DomRealm dom, Node self, Union_Node_or_DOMString[] nodes)
    {
        if (self.Parent is not { } parent)
            return;
        Node next = ViableSibling(self.NextSibling, nodes, previous: false);
        Tree.PreInsert(dom, Tree.FromNodes(self.Document, nodes), parent, next);
    }

    public static void replaceWith(DomRealm dom, Node self, Union_Node_or_DOMString[] nodes)
    {
        if (self.Parent is not { } parent)
            return;
        Node next = ViableSibling(self.NextSibling, nodes, previous: false);
        Node node = Tree.FromNodes(self.Document, nodes);
        if (self.Parent == parent)
            Tree.Replace(dom, self, node, parent);
        else
            Tree.PreInsert(dom, node, parent, next);
    }

    public static void remove(DomRealm dom, Node self) => self.Parent?.RemoveChild(self);
}

public static class NonDocumentTypeChildNodeImpl
{
    public static Element get_previousElementSibling(DomRealm dom, Node self) => self.PreviousElementSibling;
    public static Element get_nextElementSibling(DomRealm dom, Node self) => self.NextElementSibling;
}

public static class DocumentOrShadowRootImpl
{
    public static Element get_activeElement(DomRealm dom, Document self)
    {
        if (!dom.StateOf(self).HasBrowsingContext)
            return null;
        Element focused = dom.Host?.Focused ?? dom.ScriptFocus;
        if (focused != null && focused.IsConnected && focused.Document == self)
            return focused;
        return DocumentImpl.get_body(dom, self) ?? self.DocumentElement;
    }
}
