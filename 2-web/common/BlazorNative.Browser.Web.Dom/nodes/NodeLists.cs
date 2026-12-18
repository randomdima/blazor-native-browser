using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>A <c>NodeList</c> (DOM §4.2.10.1): live over a parent's children, or a static list.</summary>
public abstract class NodeListNative : LegacyNative
{
    public override bool HasIndexedProperties => true;
    public abstract Node Item(int index);

    public override bool TryGetIndexed(uint index, out JsValue value)
    {
        Node node = index < int.MaxValue ? Item((int)index) : null;
        value = node == null ? default : Host.Wrap(Wrapper.Info.Dom, node);
        return node != null;
    }
}

/// <summary><c>childNodes</c>: live; the children are listed again only when the parent's children changed.</summary>
public sealed class ChildNodeList(ParentNode parent) : NodeListNative
{
    private Node[] _children = [];
    private int _version = -1;

    private Node[] Children()
    {
        if (parent == null)
            return [];
        if (_version != parent.ChildrenVersion)
        {
            var list = new List<Node>();
            for (Node n = parent.FirstChild; n != null; n = n.NextSibling)
                list.Add(n);
            _children = [.. list];
            _version = parent.ChildrenVersion;
        }
        return _children;
    }

    public override int Length => Children().Length;
    public override Node Item(int index) => (uint)index < (uint)Children().Length ? _children[index] : null;
}

public sealed class StaticNodeList(IReadOnlyList<Node> nodes) : NodeListNative
{
    public StaticNodeList(List<Element> elements) : this(elements.Cast<Node>().ToList())
    {
    }

    public override int Length => nodes.Count;
    public override Node Item(int index) => (uint)index < (uint)nodes.Count ? nodes[index] : null;
}

public static class NodeListImpl
{
    public static Node item(DomRealm dom, NodeListNative self, uint index) => index < int.MaxValue ? self.Item((int)index) : null;
    public static uint get_length(DomRealm dom, NodeListNative self) => (uint)self.Length;
}

/// <summary>
/// An <c>HTMLCollection</c> (DOM §4.2.10.2): the elements under a root that a filter takes, live; listed again only when
/// the document's tree changed (<see cref="Document.TreeVersion"/>). Named by id and, for HTML elements, by name.
/// </summary>
public class HtmlCollectionNative : LegacyNative
{
    private readonly ParentNode _root;
    private readonly Func<Element, bool> _filter;
    private readonly bool _childrenOnly;
    private Element[] _items = [];
    private int _version = -1;
    private Document _document;

    protected HtmlCollectionNative(ParentNode root, Func<Element, bool> filter, bool childrenOnly)
    {
        _root = root;
        _filter = filter;
        _childrenOnly = childrenOnly;
    }

    public override bool HasIndexedProperties => true;
    public override bool HasNamedProperties => true;
    public override bool NamedEnumerable => false;

    private Element[] Items()
    {
        Document document = _root as Document ?? _root.Document;
        if (_version != document.TreeVersion || _document != document)
        {
            var list = new List<Element>();
            if (_childrenOnly)
            {
                for (Element e = _root.FirstElementChild; e != null; e = e.NextElementSibling)
                    list.Add(e);
            }
            else
            {
                for (Element e = SelectorQuery.Next(_root, _root); e != null; e = SelectorQuery.Next(e, _root))
                {
                    if (_filter(e))
                        list.Add(e);
                }
            }
            _items = [.. list];
            _version = document.TreeVersion;
            _document = document;
        }
        return _items;
    }

    public override int Length => Items().Length;
    public Element Item(uint index) => index < (uint)Items().Length ? _items[index] : null;

    public override bool TryGetIndexed(uint index, out JsValue value)
    {
        Element e = Item(index);
        value = e == null ? default : Host.Wrap(Wrapper.Info.Dom, e);
        return e != null;
    }

    public Element Named(string name)
    {
        if (name.Length == 0)
            return null;
        foreach (Element e in Items())
        {
            if (e.GetAttribute(KnownAtoms.Id) == name || e.Namespace == ElementNamespace.Html && e.GetAttribute(KnownAtoms.Name) == name)
                return e;
        }
        return null;
    }

    public override bool IsSupportedName(string name) => Named(name) != null;

    public override bool TryGetNamed(string name, out JsValue value)
    {
        Element e = Named(name);
        value = e == null ? default : Host.Wrap(Wrapper.Info.Dom, e);
        return e != null;
    }

    public override IEnumerable<string> SupportedNames()
    {
        var names = new List<string>();
        foreach (Element e in Items())
        {
            if (e.GetAttribute(KnownAtoms.Id) is { Length: > 0 } id && !names.Contains(id))
                names.Add(id);
            if (e.Namespace == ElementNamespace.Html && e.GetAttribute(KnownAtoms.Name) is { Length: > 0 } n && !names.Contains(n))
                names.Add(n);
        }
        return names;
    }

    private static HtmlCollectionNative Make(DomRealm dom, ParentNode root, Func<Element, bool> filter, bool childrenOnly = false)
        => Host.Make(dom, new HtmlCollectionNative(root, filter, childrenOnly), InterfaceIds.HTMLCollection);

    public static HtmlCollectionNative Children(DomRealm dom, ParentNode parent) => Make(dom, parent, null, childrenOnly: true);

    public static HtmlCollectionNative Filtered(DomRealm dom, ParentNode root, Func<Element, bool> filter) => Make(dom, root, filter);

    /// <summary>"The list of elements with qualified name" (§4.4): <c>*</c> for all, else by name, lower case for HTML elements in an HTML document.</summary>
    public static HtmlCollectionNative ByTagName(DomRealm dom, ParentNode root, string name)
    {
        if (name == "*")
            return Make(dom, root, static _ => true);
        bool html = dom.StateOf(root as Document ?? root.Document).IsHtml;
        string lower = Ascii.Lower(name);
        return Make(dom, root, e => ElementImpl.Name(e) == (html && e.Namespace == ElementNamespace.Html ? lower : name));
    }

    public static HtmlCollectionNative ByTagNameNS(DomRealm dom, ParentNode root, string ns, string localName)
    {
        if (ns == "")
            ns = null;
        return Make(dom, root, e => (ns == "*" || Names.NamespaceOf(e.Namespace) == ns) && (localName == "*" || AttrNative.LocalOf(ElementImpl.Name(e)) == localName));
    }

    public static HtmlCollectionNative ByClassName(DomRealm dom, ParentNode root, string names)
    {
        List<string> classes = Ascii.Tokens(names);
        if (classes.Count == 0)
            return Make(dom, root, static _ => false);
        bool quirks = (root as Document ?? root.Document).Mode == DocumentMode.Quirks;
        return Make(dom, root, e =>
        {
            if (e.Classes.Length == 0)
                return false;
            foreach (string c in classes)
            {
                if (!(quirks ? Ascii.Tokens(e.GetAttribute(KnownAtoms.Class)).Any(x => string.Equals(x, c, StringComparison.OrdinalIgnoreCase)) : e.HasClass(c)))
                    return false;
            }
            return true;
        });
    }
}

/// <summary>
/// <c>document.all</c> (HTML §2.6.2.1): every element of the document, with [[IsHTMLDDA]], so it is falsy, <c>typeof</c>
/// "undefined" and <c>== undefined</c> as in browsers, while <c>=== undefined</c> is false (a sanitizer tells a missing value
/// from <c>document.all</c> that way). Not callable (Tech-Debt W12).
/// </summary>
public sealed class HtmlAllCollectionNative(Document document) : HtmlCollectionNative(document, static _ => true, childrenOnly: false)
{
    public static HtmlAllCollectionNative Of(DomRealm dom, Document document)
    {
        HtmlAllCollectionNative all = Host.Make(dom, new HtmlAllCollectionNative(document), InterfaceIds.HTMLAllCollection);
        all.Wrapper.MarkHtmlDda();
        return all;
    }
}

public static class HTMLAllCollectionImpl
{
    public static uint get_length(DomRealm dom, HtmlAllCollectionNative self) => (uint)self.Length;

    /// <summary>A name or an array index; null for none.</summary>
    public static Union_HTMLCollection_or_Element_Nullable item(DomRealm dom, HtmlAllCollectionNative self, string nameOrIndex)
    {
        Element e = nameOrIndex == null ? null : uint.TryParse(nameOrIndex, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out uint index) && index.ToString(System.Globalization.CultureInfo.InvariantCulture) == nameOrIndex ? self.Item(index) : self.Named(nameOrIndex);
        return Found(e);
    }

    public static Union_HTMLCollection_or_Element_Nullable namedItem(DomRealm dom, HtmlAllCollectionNative self, string name) => Found(self.Named(name));

    private static Union_HTMLCollection_or_Element_Nullable Found(Element e)
        => e == null ? new Union_HTMLCollection_or_Element_Nullable { Which = -1 } : new Union_HTMLCollection_or_Element_Nullable { Which = 1, V1 = e };
}

public static class HTMLCollectionImpl
{
    public static uint get_length(DomRealm dom, HtmlCollectionNative self) => (uint)self.Length;
    public static Element item(DomRealm dom, HtmlCollectionNative self, uint index) => self.Item(index);
    public static Element namedItem(DomRealm dom, HtmlCollectionNative self, string name) => self.Named(name);
}
