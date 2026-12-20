using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;
using BlazorNative.Html;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>The names the DOM accepts (DOM §1.4, 2025's relaxed rules) and namespaces as the engine keeps them.</summary>
public static class Names
{
    public const string Html = "http://www.w3.org/1999/xhtml", Svg = "http://www.w3.org/2000/svg", MathML = "http://www.w3.org/1998/Math/MathML";

    public static bool IsValidElementLocalName(string name)
    {
        if (name.Length == 0)
            return false;
        if (name[0] is >= 'a' and <= 'z' or >= 'A' and <= 'Z')
            return name.IndexOfAny([' ', '\t', '\n', '\f', '\r', '\0', '/', '>']) < 0;
        if (name[0] is not (':' or '_') && name[0] < 0x80)
            return false;
        foreach (char c in name.AsSpan(1))
        {
            if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '.' or ':' or '_' || c >= 0x80))
                return false;
        }
        return true;
    }

    public static bool IsValidAttributeLocalName(string name) => name.Length > 0 && name.IndexOfAny([' ', '\t', '\n', '\f', '\r', '\0', '/', '=', '>']) < 0;

    public static bool IsValidDoctypeName(string name) => name.IndexOfAny([' ', '\t', '\n', '\f', '\r', '\0', '>']) < 0;

    public static string NamespaceOf(ElementNamespace ns) => ns switch { ElementNamespace.Svg => Svg, ElementNamespace.MathML => MathML, _ => Html };

    /// <summary>The engine's namespace for a namespace URL; null for one it cannot hold (Tech-Debt W12).</summary>
    public static ElementNamespace? FromUrl(string url) => url switch
    {
        Html => ElementNamespace.Html,
        Svg => ElementNamespace.Svg,
        MathML => ElementNamespace.MathML,
        _ => null,
    };
}

public static partial class DocumentImpl
{
    public static Document Construct(DomRealm dom)
    {
        var document = new Document(dom.Atoms);
        DocumentState state = dom.StateOf(document);
        (state.IsHtml, state.ContentType, state.Url) = (false, "application/xml", dom.StateOf(dom.CurrentDocument).Url);
        return document;
    }

    /// <summary>A document of the realm with no browsing context, as DOMParser and createHTMLDocument make them.</summary>
    internal static Document Wrapped(DomRealm dom, Document document, string contentType, bool html)
    {
        DocumentState state = dom.StateOf(document);
        (state.ContentType, state.IsHtml, state.Url) = (contentType, html, dom.StateOf(dom.CurrentDocument).Url);
        return document;
    }

    /// <summary><c>document.location</c>: the window's for the page's document, null for any other (HTML §7.10.1).</summary>
    public static LocationNative get_location(DomRealm dom, Document self) => dom.StateOf(self).HasBrowsingContext ? WindowImpl.get_location(dom, dom.Global) : null;

    public static string get_referrer(DomRealm dom, Document self) => dom.StateOf(self).HasBrowsingContext ? dom.Host?.Referrer?.AbsoluteUri ?? "" : "";

    public static HtmlCollectionNative get_forms(DomRealm dom, Document self) => HtmlCollectionNative.Filtered(dom, self, static e => e.Tag == KnownAtoms.Form && e.Namespace == ElementNamespace.Html);
    public static HtmlCollectionNative get_images(DomRealm dom, Document self) => HtmlCollectionNative.Filtered(dom, self, static e => e.Tag == KnownAtoms.Img && e.Namespace == ElementNamespace.Html);
    public static HtmlCollectionNative get_scripts(DomRealm dom, Document self) => HtmlCollectionNative.Filtered(dom, self, static e => e.Tag == KnownAtoms.Script && e.Namespace == ElementNamespace.Html);
    public static HtmlAllCollectionNative get_all(DomRealm dom, Document self) => HtmlAllCollectionNative.Of(dom, self);
    public static HtmlCollectionNative get_links(DomRealm dom, Document self) => HtmlCollectionNative.Filtered(dom, self, static e => e.Tag is KnownAtoms.A or KnownAtoms.Area && e.Namespace == ElementNamespace.Html && e.GetAttribute(KnownAtoms.Href) != null);

    public static DomImplementationNative get_implementation(DomRealm dom, Document self) => Host.Make(dom, new DomImplementationNative { Document = self }, InterfaceIds.DOMImplementation);

    public static string get_URL(DomRealm dom, Document self) => dom.StateOf(self).Url.AbsoluteUri;
    public static string get_documentURI(DomRealm dom, Document self) => get_URL(dom, self);
    public static string get_compatMode(DomRealm dom, Document self) => self.Mode == DocumentMode.Quirks ? "BackCompat" : "CSS1Compat";
    public static string get_characterSet(DomRealm dom, Document self) => "UTF-8";
    public static string get_charset(DomRealm dom, Document self) => "UTF-8";
    public static string get_inputEncoding(DomRealm dom, Document self) => "UTF-8";
    public static string get_contentType(DomRealm dom, Document self) => dom.StateOf(self).ContentType;
    public static DocumentType get_doctype(DomRealm dom, Document self) => self.Doctype;
    public static Element get_documentElement(DomRealm dom, Document self) => self.DocumentElement;

    public static HtmlCollectionNative getElementsByTagName(DomRealm dom, Document self, string name) => HtmlCollectionNative.ByTagName(dom, self, name);
    public static HtmlCollectionNative getElementsByTagNameNS(DomRealm dom, Document self, string ns, string name) => HtmlCollectionNative.ByTagNameNS(dom, self, ns, name);
    public static HtmlCollectionNative getElementsByClassName(DomRealm dom, Document self, string names) => HtmlCollectionNative.ByClassName(dom, self, names);

    public static RangeNative createRange(DomRealm dom, Document self) => RangeImpl.Make(dom, RangeImpl.New(self));

    public static Element elementFromPoint(DomRealm dom, Document self, double x, double y) => HitTesting.ElementAt(dom, self, x, y);
    public static Element[] elementsFromPoint(DomRealm dom, Document self, double x, double y) => [.. HitTesting.ElementsAt(dom, self, x, y)];
    public static CaretPositionNative caretPositionFromPoint(DomRealm dom, Document self, double x, double y, Dict_CaretPositionFromPointOptions options) => HitTesting.CaretPosition(dom, self, x, y);

    public static bool execCommand(DomRealm dom, Document self, string commandId, bool showUI, string value) => Editing.Execute(dom, self, commandId, value);
    public static bool queryCommandEnabled(DomRealm dom, Document self, string commandId) => Editing.Enabled(dom, self, commandId);
    public static bool queryCommandIndeterm(DomRealm dom, Document self, string commandId) => false;
    public static bool queryCommandState(DomRealm dom, Document self, string commandId) => false;
    public static bool queryCommandSupported(DomRealm dom, Document self, string commandId) => Editing.Supported(commandId);
    public static string queryCommandValue(DomRealm dom, Document self, string commandId) => "";

    public static SelectionNative getSelection(DomRealm dom, Document self) => dom.StateOf(self).HasBrowsingContext ? SelectionNative.Of(dom, self) : null;

    /// <summary>CSSOM View's <c>scrollingElement</c>: the root element in standards mode, the body in quirks mode.</summary>
    public static Element get_scrollingElement(DomRealm dom, Document self)
    {
        if (self.Mode != DocumentMode.Quirks)
            return self.DocumentElement;
        for (Element e = self.DocumentElement?.FirstElementChild; e != null; e = e.NextElementSibling)
        {
            if (e.Tag == KnownAtoms.Body && e.Namespace == ElementNamespace.Html)
                return e;
        }
        return null;
    }

    public static Element createElement(DomRealm dom, Document self, string localName, Union_DOMString_or_ElementCreationOptions options)
    {
        if (!Names.IsValidElementLocalName(localName))
            throw DomError.InvalidCharacter(dom, $"'{localName}' is not a valid element name.");
        if (dom.StateOf(self).IsHtml)
            localName = Ascii.Lower(localName);
        Element element = self.CreateElement(localName, ElementNamespace.Html);
        if (options.Which == 1 && options.V1.Is is { } isValue)
            element.SetAttribute("is", isValue);
        HTMLScriptElementImpl.Created(element);
        return CustomElements.Created(dom, element);
    }

    public static Element createElementNS(DomRealm dom, Document self, string ns, string qualifiedName, Union_DOMString_or_ElementCreationOptions options)
    {
        (string prefix, string local) = ValidateAndExtract(dom, ns, qualifiedName);
        ElementNamespace engine = Names.FromUrl(ns) ?? ElementNamespace.Html;
        Element element = self.CreateElement(prefix == null ? local : prefix + ":" + local, engine);
        HTMLScriptElementImpl.Created(element);
        return element;
    }

    /// <summary>"Validate and extract" (DOM §1.4).</summary>
    internal static (string Prefix, string Local) ValidateAndExtract(DomRealm dom, string ns, string qualifiedName)
    {
        if (ns == "")
            ns = null;
        string prefix = null, local = qualifiedName;
        int colon = qualifiedName.IndexOf(':');
        if (colon >= 0)
        {
            prefix = qualifiedName[..colon];
            local = qualifiedName[(colon + 1)..];
        }
        if (prefix != null && (prefix.Length == 0 || prefix.IndexOfAny([' ', '\t', '\n', '\f', '\r', '\0', '/', '>']) >= 0) || !Names.IsValidElementLocalName(local) && !(local.Length > 0 && Names.IsValidAttributeLocalName(local) && prefix != null))
            throw DomError.InvalidCharacter(dom, $"'{qualifiedName}' is not a valid qualified name.");
        if (prefix != null && ns == null
            || prefix == "xml" && ns != "http://www.w3.org/XML/1998/namespace"
            || (qualifiedName == "xmlns" || prefix == "xmlns") != (ns == "http://www.w3.org/2000/xmlns/"))
            throw DomError.Namespace(dom, $"The namespace of '{qualifiedName}' is not valid.");
        return (prefix, local);
    }

    public static DocumentFragment createDocumentFragment(DomRealm dom, Document self) => self.CreateDocumentFragment();
    public static TextNode createTextNode(DomRealm dom, Document self, string data) => self.CreateText(data);
    public static Comment createComment(DomRealm dom, Document self, string data) => self.CreateComment(data);

    public static Node importNode(DomRealm dom, Document self, Node node, Union_Boolean_or_ImportNodeOptions options)
    {
        if (node is Document)
            throw DomError.NotSupported(dom, "A document cannot be imported.");
        bool deep = options.Which switch { 0 => options.V0, 1 => !options.V1.SelfOnly, _ => false };
        return NodeImpl.Clone(dom, node, self, deep);
    }

    public static Node adoptNode(DomRealm dom, Document self, Node node)
    {
        if (node is Document)
            throw DomError.NotSupported(dom, "A document cannot be adopted.");
        // "Adopt" (§4.4) removes the node first, with its removing steps: a connected custom element is told it left.
        if (node.Parent != null)
            Tree.Remove(node);
        self.Adopt(node);
        return node;
    }

    public static AttrNative createAttribute(DomRealm dom, Document self, string localName)
    {
        if (!Names.IsValidAttributeLocalName(localName))
            throw DomError.InvalidCharacter(dom, $"'{localName}' is not a valid attribute name.");
        return AttrNative.Detached(dom, self, dom.StateOf(self).IsHtml ? Ascii.Lower(localName) : localName, "");
    }

    public static EventNative createEvent(DomRealm dom, Document self, string interfaceName)
    {
        (EventNative e, int id) = Ascii.Lower(interfaceName) switch
        {
            "event" or "events" or "htmlevents" or "svgevents" => (new EventNative(), InterfaceIds.Event),
            "customevent" => (new CustomEventNative(), InterfaceIds.CustomEvent),
            "uievent" or "uievents" => (new UIEventNative(), InterfaceIds.UIEvent),
            "mouseevent" or "mouseevents" => (new MouseEventNative(), InterfaceIds.MouseEvent),
            "keyboardevent" => (new KeyboardEventNative(), InterfaceIds.KeyboardEvent),
            "focusevent" => (new FocusEventNative(), InterfaceIds.FocusEvent),
            "errorevent" => (new ErrorEventNative(), InterfaceIds.ErrorEvent),
            "hashchangeevent" => (new HashChangeEventNative(), InterfaceIds.HashChangeEvent),
            _ => (null, 0),
        };
        if (e == null)
            throw DomError.NotSupported(dom, $"The interface '{interfaceName}' is not supported.");
        return Host.Make(dom, e, id);
    }

    public static NodeIteratorNative createNodeIterator(DomRealm dom, Document self, Node root, uint whatToShow, JsObject filter)
        => Host.Make(dom, new NodeIteratorNative(root, whatToShow, filter), InterfaceIds.NodeIterator);

    public static TreeWalkerNative createTreeWalker(DomRealm dom, Document self, Node root, uint whatToShow, JsObject filter)
        => Host.Make(dom, new TreeWalkerNative(root, whatToShow, filter), InterfaceIds.TreeWalker);

    public static string get_readyState(DomRealm dom, Document self) => dom.StateOf(self).HasBrowsingContext && dom.Host != null ? dom.Host.ReadyState : "complete";

    /// <summary>The title element: the first <c>title</c> in the document (HTML §3.1.4).</summary>
    private static Element TitleElement(Document document)
    {
        for (Element e = SelectorQuery.Next(document, document); e != null; e = SelectorQuery.Next(e, document))
        {
            if (e.Tag == KnownAtoms.Title && e.Namespace == ElementNamespace.Html)
                return e;
        }
        return null;
    }

    public static string get_title(DomRealm dom, Document self)
    {
        string text = TitleElement(self) is { } title ? Tree.DescendantText(title) : "";
        return string.Join(' ', text.Split((char[])[' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries));
    }

    public static void set_title(DomRealm dom, Document self, string value)
    {
        Element title = TitleElement(self);
        if (title == null)
        {
            if (get_head(dom, self) is not { } head)
                return;
            Tree.Insert(head, title = self.CreateElement(KnownAtoms.Title), null);
        }
        Tree.ReplaceAll(value.Length == 0 ? null : self.CreateText(value), title);
    }

    public static Element get_body(DomRealm dom, Document self)
    {
        if (self.DocumentElement is not { Tag: KnownAtoms.Html } html)
            return null;
        for (Element e = html.FirstElementChild; e != null; e = e.NextElementSibling)
        {
            if (e.Tag is KnownAtoms.Body or KnownAtoms.Frameset && e.Namespace == ElementNamespace.Html)
                return e;
        }
        return null;
    }

    public static void set_body(DomRealm dom, Document self, Element value)
    {
        if (value == null || value.Tag is not (KnownAtoms.Body or KnownAtoms.Frameset))
            throw DomError.HierarchyRequest(dom, "The new body must be a body or frameset element.");
        Element old = get_body(dom, self);
        if (old == value)
            return;
        if (old != null)
        {
            Tree.Replace(dom, old, value, old.Parent);
            return;
        }
        if (self.DocumentElement is not { } root)
            throw DomError.HierarchyRequest(dom, "The document has no root element.");
        Tree.PreInsert(dom, value, root, null);
    }

    public static Element get_head(DomRealm dom, Document self)
    {
        if (self.DocumentElement is not { Tag: KnownAtoms.Html } html)
            return null;
        for (Element e = html.FirstElementChild; e != null; e = e.NextElementSibling)
        {
            if (e.Tag == KnownAtoms.Head && e.Namespace == ElementNamespace.Html)
                return e;
        }
        return null;
    }

    public static NodeListNative getElementsByName(DomRealm dom, Document self, string name)
    {
        var found = new List<Node>();
        for (Element e = SelectorQuery.Next(self, self); e != null; e = SelectorQuery.Next(e, self))
        {
            if (e.Namespace == ElementNamespace.Html && e.GetAttribute(KnownAtoms.Name) == name)
                found.Add(e);
        }
        return Host.Make(dom, new StaticNodeList(found), InterfaceIds.NodeList);
    }

    public static Element get_currentScript(DomRealm dom, Document self) => dom.StateOf(self).HasBrowsingContext ? dom.Host?.CurrentScript : null;

    public static void write(DomRealm dom, Document self, string[] text) => Write(dom, self, string.Concat(text));

    public static void writeln(DomRealm dom, Document self, string[] text) => Write(dom, self, string.Concat(text) + "\n");

    private static void Write(DomRealm dom, Document self, string text)
    {
        DocumentState state = dom.StateOf(self);
        if (!state.IsHtml)
            throw DomError.InvalidState(dom, "document.write is not allowed in XML documents.");
        if (!state.HasBrowsingContext || dom.Host == null || !dom.Host.Write(text))
            return;
    }

    public static JsObject get_defaultView(DomRealm dom, Document self) => dom.StateOf(self).HasBrowsingContext ? dom.Global : null;
    public static bool hasFocus(DomRealm dom, Document self) => dom.StateOf(self).HasBrowsingContext;
    public static bool get_hidden(DomRealm dom, Document self) => false;
    public static string get_visibilityState(DomRealm dom, Document self) => "visible";
}

public sealed class DomImplementationNative : DomNative
{
    public Document Document;
}

public static class DOMImplementationImpl
{
    public static DocumentType createDocumentType(DomRealm dom, DomImplementationNative self, string name, string publicId, string systemId)
    {
        if (!Names.IsValidDoctypeName(name))
            throw DomError.InvalidCharacter(dom, $"'{name}' is not a valid doctype name.");
        return self.Document.CreateDocumentType(name, publicId, systemId);
    }

    /// <summary>createHTMLDocument (§4.5.1): a doctype, <c>html</c>, <c>head</c> with a <c>title</c> when given one, and <c>body</c>.</summary>
    public static Document createHTMLDocument(DomRealm dom, DomImplementationNative self, string title)
    {
        var document = DocumentImpl.Wrapped(dom, new Document(dom.Atoms), "text/html", true);
        document.AppendChild(document.CreateDocumentType("html", null, null));
        Element html = document.CreateElement(KnownAtoms.Html), head = document.CreateElement(KnownAtoms.Head);
        document.AppendChild(html);
        html.AppendChild(head);
        if (title != null)
        {
            Element t = document.CreateElement(KnownAtoms.Title);
            head.AppendChild(t);
            if (title.Length > 0)
                t.AppendChild(document.CreateText(title));
        }
        html.AppendChild(document.CreateElement(KnownAtoms.Body));
        return document;
    }

    public static bool hasFeature(DomRealm dom, DomImplementationNative self) => true;
}

public sealed class DomParserNative : DomNative
{
}

public static class DOMParserImpl
{
    public static DomParserNative Construct(DomRealm dom) => new DomParserNative();

    /// <summary>parseFromString (HTML §8.5.1): <c>text/html</c> by the HTML parser, scripting off; the XML types are parsed as HTML too until there is an XML parser (Tech-Debt W12).</summary>
    public static Document parseFromString(DomRealm dom, DomParserNative self, string text, string type)
    {
        Document document = HtmlParser.Parse(text, "DOMParser", dom.Atoms, scripting: false);
        return DocumentImpl.Wrapped(dom, document, type, type == "text/html");
    }
}
