using BlazorNative.Browser.JavaScript;
using BlazorNative.Css;
using BlazorNative.Dom;
using BlazorNative.Html;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// Element (DOM §4.9) over the engine's element. Attributes are the engine's by name, in the order set; a namespaced
/// attribute is kept by its qualified name (the engine has no attribute namespaces: Tech-Debt W12).
/// </summary>
public static partial class ElementImpl
{
    private static bool HtmlInHtml(DomRealm dom, Element e) => e.Namespace == ElementNamespace.Html && dom.StateOf(e.Document).IsHtml;

    // ---- pointer capture (Pointer Events §10.1): one pointer, the mouse's or the primary touch's, id 1 (UiEvents)

    private static BlazorNative.Interaction PointerOwner(DomRealm dom, Element e)
        => dom.Host?.View is { } view && view.Document == e.Document ? view.Interaction : null;

    private static void ActivePointer(DomRealm dom, int pointerId)
    {
        if (pointerId != UiEvents.PointerId)
            throw DomError.NotFound(dom, $"No active pointer with the id {pointerId}.");
    }

    /// <summary>setPointerCapture: the pending capture set, taking effect (gotpointercapture) at the next pointer event; nothing without a button down.</summary>
    public static void setPointerCapture(DomRealm dom, Element self, int pointerId)
    {
        ActivePointer(dom, pointerId);
        if (!self.IsConnected)
            throw DomError.InvalidState(dom, "The element is not connected.");
        PointerOwner(dom, self)?.SetPointerCapture(self);
    }

    public static void releasePointerCapture(DomRealm dom, Element self, int pointerId)
    {
        ActivePointer(dom, pointerId);
        PointerOwner(dom, self)?.ReleasePointerCapture(self);
    }

    public static bool hasPointerCapture(DomRealm dom, Element self, int pointerId)
        => pointerId == UiEvents.PointerId && PointerOwner(dom, self) is { } owner && owner.HasPointerCapture(self);

    public static string Name(Element e) => e.Document.Atoms.Name(e.Tag);

    public static string get_namespaceURI(DomRealm dom, Element self) => Names.NamespaceOf(self.Namespace);

    public static string get_prefix(DomRealm dom, Element self) => Name(self) is var n && n.IndexOf(':') is > 0 and var i ? n[..i] : null;

    public static string get_localName(DomRealm dom, Element self) => Name(self) is var n && n.IndexOf(':') is > 0 and var i ? n[(i + 1)..] : n;

    public static string get_tagName(DomRealm dom, Element self) => HtmlInHtml(dom, self) ? Ascii.Upper(Name(self)) : Name(self);

    public static DOMTokenListNative get_classList(DomRealm dom, Element self) => DOMTokenListImpl.Make(dom, self, KnownAtoms.Class, "class");

    public static bool hasAttributes(DomRealm dom, Element self) => self.AttributeCount > 0;

    public static NamedNodeMapNative get_attributes(DomRealm dom, Element self) => Host.Make(dom, new NamedNodeMapNative(dom, self), InterfaceIds.NamedNodeMap);

    public static string[] getAttributeNames(DomRealm dom, Element self)
    {
        var names = new string[self.AttributeCount];
        for (int i = 0; i < names.Length; i++)
            names[i] = self.Document.Atoms.Name(self.AttributeName(i));
        return names;
    }

    /// <summary>The name an attribute is looked up by: lower case on an HTML element of an HTML document.</summary>
    private static string Lookup(DomRealm dom, Element e, string name) => HtmlInHtml(dom, e) ? Ascii.Lower(name) : name;

    public static string getAttribute(DomRealm dom, Element self, string name) => self.GetAttribute(Lookup(dom, self, name));

    public static string getAttributeNS(DomRealm dom, Element self, string ns, string localName)
    {
        for (int i = 0; i < self.AttributeCount; i++)
        {
            string name = self.Document.Atoms.Name(self.AttributeName(i));
            if (AttrNative.LocalOf(name) == localName && AttrNative.NamespaceOf(name) == (ns == "" ? null : ns))
                return self.AttributeValue(i);
        }
        return null;
    }

    public static void setAttribute(DomRealm dom, Element self, string name, string value)
    {
        if (!Names.IsValidAttributeLocalName(name))
            throw DomError.InvalidCharacter(dom, $"'{name}' is not a valid attribute name.");
        name = Lookup(dom, self, name);
        Mutations.SetAttribute(self, name, value);
        FormControlsImpl.AttributeChanged(self, name);
    }

    public static void setAttributeNS(DomRealm dom, Element self, string ns, string qualifiedName, string value)
    {
        DocumentImpl.ValidateAndExtract(dom, ns, qualifiedName);
        Mutations.SetAttribute(self, qualifiedName, value);
        FormControlsImpl.AttributeChanged(self, qualifiedName);
    }

    public static void removeAttribute(DomRealm dom, Element self, string name)
    {
        name = Lookup(dom, self, name);
        if (Mutations.RemoveAttribute(self, name))
            FormControlsImpl.AttributeChanged(self, name);
    }

    public static void removeAttributeNS(DomRealm dom, Element self, string ns, string localName)
    {
        for (int i = 0; i < self.AttributeCount; i++)
        {
            string name = self.Document.Atoms.Name(self.AttributeName(i));
            if (AttrNative.LocalOf(name) == localName && AttrNative.NamespaceOf(name) == (ns == "" ? null : ns))
            {
                Mutations.RemoveAttribute(self, self.AttributeName(i));
                return;
            }
        }
    }

    public static bool toggleAttribute(DomRealm dom, Element self, string name, bool? force)
    {
        if (!Names.IsValidAttributeLocalName(name))
            throw DomError.InvalidCharacter(dom, $"'{name}' is not a valid attribute name.");
        name = Lookup(dom, self, name);
        if (self.GetAttribute(name) == null)
        {
            if (force == false)
                return false;
            Mutations.SetAttribute(self, name, "");
            FormControlsImpl.AttributeChanged(self, name);
            return true;
        }
        if (force == true)
            return true;
        Mutations.RemoveAttribute(self, name);
        FormControlsImpl.AttributeChanged(self, name);
        return false;
    }

    public static bool hasAttribute(DomRealm dom, Element self, string name) => self.GetAttribute(Lookup(dom, self, name)) != null;

    public static bool hasAttributeNS(DomRealm dom, Element self, string ns, string localName) => getAttributeNS(dom, self, ns, localName) != null;

    public static AttrNative getAttributeNode(DomRealm dom, Element self, string name)
    {
        name = Lookup(dom, self, name);
        return self.GetAttribute(name) == null ? null : AttrNative.Of(dom, self, name);
    }

    public static AttrNative setAttributeNode(DomRealm dom, Element self, AttrNative attr)
    {
        if (attr.Owner != null && attr.Owner != self)
            throw DomError.InUseAttribute(dom, "The attribute is in use by another element.");
        AttrNative old = self.GetAttribute(attr.Name) != null ? AttrNative.Of(dom, self, attr.Name) : null;
        if (old == attr)
            return attr;
        if (old != null)
            old.Detach(self.GetAttribute(attr.Name));
        Mutations.SetAttribute(self, attr.Name, attr.DetachedValue);
        attr.Attach(dom, self);
        FormControlsImpl.AttributeChanged(self, attr.Name);
        return old;
    }

    public static AttrNative removeAttributeNode(DomRealm dom, Element self, AttrNative attr)
    {
        if (attr.Owner != self)
            throw DomError.NotFound(dom, "The attribute is not one of this element's.");
        string value = self.GetAttribute(attr.Name);
        Mutations.RemoveAttribute(self, attr.Name);
        attr.Detach(value);
        FormControlsImpl.AttributeChanged(self, attr.Name);
        return attr;
    }

    /// <summary>The selector list of <paramref name="text"/>, parsed once per realm (pages ask for the same selectors again and again).</summary>
    internal static Selector[] Selectors(DomRealm dom, Node scope, string text)
    {
        AtomTable atoms = (scope as Document ?? scope.Document).Atoms;
        bool cacheable = atoms == dom.Atoms;
        if (cacheable && dom.Selectors.TryGetValue(text, out Selector[] cached))
            return cached;
        Selector[] parsed = SelectorQuery.Parse(text, atoms) ?? throw DomError.Syntax(dom, $"'{text}' is not a valid selector.");
        if (cacheable)
        {
            if (dom.Selectors.Count >= DomRealm.SelectorCacheSize)
                dom.Selectors.Clear();
            dom.Selectors[text] = parsed;
        }
        return parsed;
    }

    public static Element closest(DomRealm dom, Element self, string selectors) => SelectorQuery.Closest(self, Selectors(dom, self, selectors));

    public static bool matches(DomRealm dom, Element self, string selectors) => SelectorQuery.Matches(self, Selectors(dom, self, selectors));

    public static bool webkitMatchesSelector(DomRealm dom, Element self, string selectors) => matches(dom, self, selectors);

    public static HtmlCollectionNative getElementsByTagName(DomRealm dom, Element self, string name) => HtmlCollectionNative.ByTagName(dom, self, name);
    public static HtmlCollectionNative getElementsByTagNameNS(DomRealm dom, Element self, string ns, string name) => HtmlCollectionNative.ByTagNameNS(dom, self, ns, name);
    public static HtmlCollectionNative getElementsByClassName(DomRealm dom, Element self, string names) => HtmlCollectionNative.ByClassName(dom, self, names);

    /// <summary>"Insert adjacent" (§4.9): beforebegin, afterbegin, beforeend, afterend; null where there is no parent.</summary>
    private static Node InsertAdjacent(DomRealm dom, Element self, string where, Node node)
    {
        switch (Ascii.Lower(where))
        {
            case "beforebegin":
                return self.Parent == null ? null : Tree.PreInsert(dom, node, self.Parent, self);
            case "afterbegin":
                return Tree.PreInsert(dom, node, self, self.FirstChild);
            case "beforeend":
                return Tree.PreInsert(dom, node, self, null);
            case "afterend":
                return self.Parent == null ? null : Tree.PreInsert(dom, node, self.Parent, self.NextSibling);
            default:
                throw DomError.Syntax(dom, $"'{where}' is not one of beforebegin, afterbegin, beforeend, afterend.");
        }
    }

    public static Element insertAdjacentElement(DomRealm dom, Element self, string where, Element element) => (Element)InsertAdjacent(dom, self, where, element);

    public static void insertAdjacentText(DomRealm dom, Element self, string where, string data) => InsertAdjacent(dom, self, where, self.Document.CreateText(data));

    public static string get_innerHTML(DomRealm dom, Element self)
        => HtmlSerializer.SerializeChildren(self.Tag == KnownAtoms.Template && self.Namespace == ElementNamespace.Html ? HTMLTemplateElementImpl.get_content(dom, self) : self);

    /// <summary>innerHTML's setter (HTML §8.5): the fragment parsed in the element as context, its nodes replacing the children (a template's contents).</summary>
    public static void set_innerHTML(DomRealm dom, Element self, string value)
    {
        Element parsed = HtmlParser.ParseFragment(value, self);
        ParentNode target = self.Tag == KnownAtoms.Template && self.Namespace == ElementNamespace.Html ? HTMLTemplateElementImpl.get_content(dom, self) : self;
        DocumentFragment fragment = self.Document.CreateDocumentFragment();
        while (parsed.FirstChild is { } child)
            fragment.InsertBefore(child, null);
        Tree.ReplaceAll(fragment, target);
    }

    public static string get_outerHTML(DomRealm dom, Element self) => HtmlSerializer.Serialize(self);

    public static void set_outerHTML(DomRealm dom, Element self, string value)
    {
        ParentNode parent = self.Parent;
        if (parent == null)
            return;
        if (parent is Document)
            throw DomError.Make(dom, "NoModificationAllowedError", "The element's parent is the document.");
        Element context = parent as Element ?? self.Document.CreateElement(KnownAtoms.Body);
        Element parsed = HtmlParser.ParseFragment(value, context);
        DocumentFragment fragment = self.Document.CreateDocumentFragment();
        while (parsed.FirstChild is { } child)
            fragment.InsertBefore(child, null);
        Tree.Replace(dom, self, fragment, parent);
    }

    public static void insertAdjacentHTML(DomRealm dom, Element self, string where, string html)
    {
        string position = Ascii.Lower(where);
        Element context = position is "beforebegin" or "afterend" ? self.Parent as Element : self;
        if (position is "beforebegin" or "afterend" && (self.Parent == null || self.Parent is Document))
            throw DomError.Make(dom, "NoModificationAllowedError", "The element has no parent element.");
        context ??= self.Document.CreateElement(KnownAtoms.Body);
        Element parsed = HtmlParser.ParseFragment(html, context);
        DocumentFragment fragment = self.Document.CreateDocumentFragment();
        while (parsed.FirstChild is { } child)
            fragment.InsertBefore(child, null);
        InsertAdjacent(dom, self, where, fragment);
    }

    // ---- CSSOM View (geometry, §6)

    public static DomRectListNative getClientRects(DomRealm dom, Element self) => Geometry.ClientRects(dom, self);
    public static DomRectNative getBoundingClientRect(DomRealm dom, Element self) => Geometry.BoundingClientRect(dom, self);

    internal static void ScrollIntoViewNow(DomRealm dom, Element self, Union_Boolean_or_ScrollIntoViewOptions arg) => Geometry.ScrollIntoView(dom, self);

    internal static void ScrollNow(DomRealm dom, Element self, Dict_ScrollToOptions options)
    {
        Geometry.ScrollTo(dom, self, options.Left, options.Top);
    }

    internal static void ScrollNow(DomRealm dom, Element self, double x, double y)
    {
        Geometry.ScrollTo(dom, self, x, y);
    }

    internal static void ScrollToNow(DomRealm dom, Element self, Dict_ScrollToOptions options) => ScrollNow(dom, self, options);
    internal static void ScrollToNow(DomRealm dom, Element self, double x, double y) => ScrollNow(dom, self, x, y);

    internal static void ScrollByNow(DomRealm dom, Element self, Dict_ScrollToOptions options)
    {
        (double x, double y) = Geometry.ScrollOffset(dom, self);
        Geometry.ScrollTo(dom, self, x + (options.Left ?? 0), y + (options.Top ?? 0));
    }

    internal static void ScrollByNow(DomRealm dom, Element self, double x, double y)
    {
        (double sx, double sy) = Geometry.ScrollOffset(dom, self);
        Geometry.ScrollTo(dom, self, sx + x, sy + y);
    }

    public static double get_scrollTop(DomRealm dom, Element self) => Geometry.ScrollOffset(dom, self).Y;
    public static void set_scrollTop(DomRealm dom, Element self, double value) => Geometry.ScrollTo(dom, self, null, value);
    public static double get_scrollLeft(DomRealm dom, Element self) => Geometry.ScrollOffset(dom, self).X;
    public static void set_scrollLeft(DomRealm dom, Element self, double value) => Geometry.ScrollTo(dom, self, value, null);
    public static int get_scrollWidth(DomRealm dom, Element self) => Geometry.ScrollSize(dom, self).Width;
    public static int get_scrollHeight(DomRealm dom, Element self) => Geometry.ScrollSize(dom, self).Height;
    public static int get_clientTop(DomRealm dom, Element self) => Geometry.ClientBox(dom, self).Top;
    public static int get_clientLeft(DomRealm dom, Element self) => Geometry.ClientBox(dom, self).Left;
    public static int get_clientWidth(DomRealm dom, Element self) => Geometry.ClientBox(dom, self).Width;
    public static int get_clientHeight(DomRealm dom, Element self) => Geometry.ClientBox(dom, self).Height;

    // CSSOM View's scrolls return a promise of their ScrollResult; scrolling is instant here, so it is settled at once.
    public static JsValue scrollIntoView(DomRealm dom, Element self, Union_Boolean_or_ScrollIntoViewOptions arg) => Geometry.Scrolled(dom, () => ScrollIntoViewNow(dom, self, arg));
    public static JsValue scroll(DomRealm dom, Element self, Dict_ScrollToOptions options) => Geometry.Scrolled(dom, () => ScrollNow(dom, self, options));
    public static JsValue scroll(DomRealm dom, Element self, double x, double y) => Geometry.Scrolled(dom, () => ScrollNow(dom, self, x, y));
    public static JsValue scrollTo(DomRealm dom, Element self, Dict_ScrollToOptions options) => Geometry.Scrolled(dom, () => ScrollToNow(dom, self, options));
    public static JsValue scrollTo(DomRealm dom, Element self, double x, double y) => Geometry.Scrolled(dom, () => ScrollToNow(dom, self, x, y));
    public static JsValue scrollBy(DomRealm dom, Element self, Dict_ScrollToOptions options) => Geometry.Scrolled(dom, () => ScrollByNow(dom, self, options));
    public static JsValue scrollBy(DomRealm dom, Element self, double x, double y) => Geometry.Scrolled(dom, () => ScrollByNow(dom, self, x, y));
}
