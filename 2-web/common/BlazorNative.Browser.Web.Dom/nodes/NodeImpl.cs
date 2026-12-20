using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>Node (DOM §4.4) over the engine's tree.</summary>
public static class NodeImpl
{
    public static ushort get_nodeType(DomRealm dom, Node self) => self switch
    {
        Element => 1,
        TextNode => 3,
        Comment => 8,
        Document => 9,
        DocumentType => 10,
        DocumentFragment => 11,
        _ => 0,
    };

    public static string get_nodeName(DomRealm dom, Node self) => self switch
    {
        Element e => ElementImpl.get_tagName(dom, e),
        TextNode => "#text",
        Comment => "#comment",
        Document => "#document",
        DocumentType d => d.Name,
        DocumentFragment => "#document-fragment",
        _ => "",
    };

    public static bool get_isConnected(DomRealm dom, Node self) => self.IsConnected;

    public static Document get_ownerDocument(DomRealm dom, Node self) => self is Document ? null : self.Document;

    public static Node getRootNode(DomRealm dom, Node self, Dict_GetRootNodeOptions options) => Tree.Root(self);

    public static Node get_parentNode(DomRealm dom, Node self) => self.Parent;

    public static Element get_parentElement(DomRealm dom, Node self) => self.Parent as Element;

    public static bool hasChildNodes(DomRealm dom, Node self) => self is ParentNode { FirstChild: not null };

    public static NodeListNative get_childNodes(DomRealm dom, Node self) => Host.Make(dom, new ChildNodeList(self as ParentNode), InterfaceIds.NodeList);

    public static Node get_firstChild(DomRealm dom, Node self) => (self as ParentNode)?.FirstChild;
    public static Node get_lastChild(DomRealm dom, Node self) => (self as ParentNode)?.LastChild;
    public static Node get_previousSibling(DomRealm dom, Node self) => self.PreviousSibling;
    public static Node get_nextSibling(DomRealm dom, Node self) => self.NextSibling;

    public static string get_nodeValue(DomRealm dom, Node self) => self switch
    {
        TextNode t => t.Data,
        Comment c => c.Data,
        _ => null,
    };

    public static void set_nodeValue(DomRealm dom, Node self, string value)
    {
        if (Tree.IsCharacterData(self))
            CharacterDataImpl.Replace(self, 0, CharacterDataImpl.Data(self).Length, value ?? "");
    }

    public static string get_textContent(DomRealm dom, Node self) => self switch
    {
        TextNode t => t.Data,
        Comment c => c.Data,
        Element or DocumentFragment => Tree.DescendantText(self),
        _ => null,
    };

    public static void set_textContent(DomRealm dom, Node self, string value)
    {
        switch (self)
        {
            case Element or DocumentFragment:
                var parent = (ParentNode)self;
                // One text child takes the new text in place, unless an observer must see the replacement's record.
                if (parent.FirstChild is TextNode only && only.NextSibling == null && !string.IsNullOrEmpty(value) && !Mutations.Active)
                {
                    only.Data = value;
                    Shadows.Changed(only);
                    HTMLScriptElementImpl.ChildrenChanged(parent);
                    return;
                }
                Tree.ReplaceAll(string.IsNullOrEmpty(value) ? null : self.Document.CreateText(value), parent);
                break;
            case TextNode or Comment:
                set_nodeValue(dom, self, value);
                break;
        }
    }

    /// <summary>"Normalize" (§4.4): empty text nodes removed, adjacent ones merged.</summary>
    public static void normalize(DomRealm dom, Node self)
    {
        foreach (TextNode text in Tree.Descendants(self).OfType<TextNode>().ToList())
        {
            if (text.Parent == null)
                continue;
            if (text.Data.Length == 0)
            {
                Tree.Remove(text);
                continue;
            }
            if (text.NextSibling is not TextNode)
                continue;
            var merged = new System.Text.StringBuilder(text.Data);
            for (Node n = text.NextSibling; n is TextNode sibling; n = n.NextSibling)
                merged.Append(sibling.Data);
            Mutations.CharacterData(text);
            text.Data = merged.ToString();
            while (text.NextSibling is TextNode sibling)
                Tree.Remove(sibling);
        }
    }

    public static Node cloneNode(DomRealm dom, Node self, bool deep)
    {
        return Clone(dom, self, self is Document d ? d : self.Document, deep);
    }

    /// <summary>
    /// "Clone a node" (§4.4) into <paramref name="document"/>. Its elements are made with the synchronous custom elements
    /// flag unset, so their upgrades are reactions run once the whole copy exists, in tree order, as the [CEReactions] of
    /// <c>cloneNode</c> and <c>importNode</c> run them: a constructor sees its element's children and parent.
    /// </summary>
    public static Node Clone(DomRealm dom, Node node, Document document, bool deep)
    {
        var made = new List<Element>();
        Node copy = Clone(node, document, deep, made, dom);
        foreach (Element element in made)
            CustomElements.Created(dom, element);
        return copy;
    }

    private static Node Clone(Node node, Document document, bool deep, List<Element> made, DomRealm dom)
    {
        Node copy;
        switch (node)
        {
            case Element e:
                Element element = document.CreateElement(e.Document.Atoms.Name(e.Tag), e.Namespace);
                for (int i = 0; i < e.AttributeCount; i++)
                    element.SetAttribute(e.Document.Atoms.Name(e.AttributeName(i)), e.AttributeValue(i));
                FormControlsImpl.CloneState(e, element);
                HTMLScriptElementImpl.Cloned(e, element);
                made.Add(element);
                copy = element;
                break;
            case TextNode t:
                copy = document.CreateText(t.Data);
                break;
            case Comment c:
                copy = document.CreateComment(c.Data);
                break;
            case DocumentType d:
                copy = document.CreateDocumentType(d.Name, d.PublicId, d.SystemId);
                break;
            case DocumentFragment:
                copy = document.CreateDocumentFragment();
                break;
            case Document original:
                var clone = new Document(original.Atoms);
                DocumentState from = dom.StateOf(original), to = dom.StateOf(clone);
                (to.Url, to.ContentType, to.IsHtml) = (from.Url, from.ContentType, from.IsHtml);
                copy = clone;
                document = clone;
                break;
            default:
                throw new NotSupportedException(node.GetType().Name);
        }
        if (deep && node is ParentNode parent)
        {
            for (Node child = parent.FirstChild; child != null; child = child.NextSibling)
                ((ParentNode)copy).InsertBefore(Clone(child, document, true, made, dom), null);
        }
        // HTML §4.12.3's cloning steps: a deep clone of a template clones its contents into the copy's, in the copy's
        // template contents owner, so nothing there is upgraded.
        if (deep && node is Element { TemplateContent: { } contents } && copy is Element { TemplateContent: { } copied })
        {
            for (Node child = contents.FirstChild; child != null; child = child.NextSibling)
                copied.InsertBefore(Clone(child, copied.Document, true, made, dom), null);
        }
        return copy;
    }

    public static bool isEqualNode(DomRealm dom, Node self, Node other) => other != null && Equal(self, other);

    private static bool Equal(Node a, Node b)
    {
        if (a.GetType() != b.GetType())
            return false;
        switch (a)
        {
            case DocumentType da:
                var db = (DocumentType)b;
                if (da.Name != db.Name || (da.PublicId ?? "") != (db.PublicId ?? "") || (da.SystemId ?? "") != (db.SystemId ?? ""))
                    return false;
                break;
            case Element ea:
                var eb = (Element)b;
                if (ea.Namespace != eb.Namespace || ea.Document.Atoms.Name(ea.Tag) != eb.Document.Atoms.Name(eb.Tag) || ea.AttributeCount != eb.AttributeCount)
                    return false;
                for (int i = 0; i < ea.AttributeCount; i++)
                {
                    if (eb.GetAttribute(ea.Document.Atoms.Name(ea.AttributeName(i))) != ea.AttributeValue(i))
                        return false;
                }
                break;
            case TextNode ta:
                if (ta.Data != ((TextNode)b).Data)
                    return false;
                break;
            case Comment ca:
                if (ca.Data != ((Comment)b).Data)
                    return false;
                break;
        }
        if (a is not ParentNode pa)
            return true;
        Node x = pa.FirstChild, y = ((ParentNode)b).FirstChild;
        for (; x != null && y != null; x = x.NextSibling, y = y.NextSibling)
        {
            if (!Equal(x, y))
                return false;
        }
        return x == null && y == null;
    }

    public static bool isSameNode(DomRealm dom, Node self, Node other) => self == other;

    /// <summary>compareDocumentPosition (§4.4), attributes apart.</summary>
    public static ushort compareDocumentPosition(DomRealm dom, Node self, Node other)
    {
        const ushort Disconnected = 1, Preceding = 2, Following = 4, Contains = 8, ContainedBy = 16, Implementation = 32;
        if (self == other)
            return 0;
        if (Tree.Root(self) != Tree.Root(other))
            return (ushort)(Disconnected | Implementation | (System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(self) < System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(other) ? Preceding : Following));
        if (Tree.IsInclusiveAncestor(other, self))
            return Contains | Preceding;
        if (Tree.IsInclusiveAncestor(self, other))
            return ContainedBy | Following;
        return Precedes(other, self) ? Preceding : Following;
    }

    /// <summary>Whether <paramref name="a"/> comes before <paramref name="b"/> in tree order (same tree, neither an ancestor of the other).</summary>
    public static bool Precedes(Node a, Node b)
    {
        var pathA = new List<Node>();
        for (Node n = a; n != null; n = n.Parent)
            pathA.Insert(0, n);
        var pathB = new List<Node>();
        for (Node n = b; n != null; n = n.Parent)
            pathB.Insert(0, n);
        int k = 0;
        while (k < pathA.Count && k < pathB.Count && pathA[k] == pathB[k])
            k++;
        if (k == pathA.Count)
            return true;
        if (k == pathB.Count)
            return false;
        for (Node n = pathA[k].NextSibling; n != null; n = n.NextSibling)
        {
            if (n == pathB[k])
                return true;
        }
        return false;
    }

    public static string get_baseURI(DomRealm dom, Node self) => dom.BaseUrl(self as Document ?? self.Document).AbsoluteUri;
    public static string lookupPrefix(DomRealm dom, Node self, string ns) => NamespaceLookup.Prefix(dom, self, ns);
    public static string lookupNamespaceURI(DomRealm dom, Node self, string prefix) => NamespaceLookup.Namespace(dom, self, prefix);
    public static bool isDefaultNamespace(DomRealm dom, Node self, string ns) => NamespaceLookup.Namespace(dom, self, null) == (ns == "" ? null : ns);

    public static bool contains(DomRealm dom, Node self, Node other) => other != null && Tree.IsInclusiveAncestor(self, other);

    public static Node insertBefore(DomRealm dom, Node self, Node node, Node child) => Tree.PreInsert(dom, node, self, child);
    public static Node appendChild(DomRealm dom, Node self, Node node) => Tree.PreInsert(dom, node, self, null);
    public static Node replaceChild(DomRealm dom, Node self, Node node, Node child) => Tree.Replace(dom, child, node, self);
    public static Node removeChild(DomRealm dom, Node self, Node child) => Tree.PreRemove(dom, child, self);
}

/// <summary>CharacterData (§4.10) over text and comment nodes.</summary>
public static class CharacterDataImpl
{
    public static string Data(Node n) => n switch { TextNode t => t.Data, Comment c => c.Data, _ => "" };

    private static void SetData(Node n, string data)
    {
        Mutations.CharacterData(n);
        if (n is TextNode t)
            t.Data = data;
        else if (n is Comment c)
            c.Data = data;
        Shadows.Changed(n);
    }

    /// <summary>"Replace data" (§4.10); the caller checked the offset.</summary>
    public static void Replace(Node node, int offset, int count, string data)
    {
        string old = Data(node);
        count = Math.Min(count, old.Length - offset);
        SetData(node, string.Concat(old.AsSpan(0, offset), data, old.AsSpan(offset + count)));
    }

    private static void Check(DomRealm dom, Node self, uint offset)
    {
        if (offset > Data(self).Length)
            throw DomError.IndexSize(dom, "The offset is greater than the data's length.");
    }

    public static string get_data(DomRealm dom, Node self) => Data(self);
    public static void set_data(DomRealm dom, Node self, string value) => Replace(self, 0, Data(self).Length, value);
    public static uint get_length(DomRealm dom, Node self) => (uint)Data(self).Length;

    public static string substringData(DomRealm dom, Node self, uint offset, uint count)
    {
        Check(dom, self, offset);
        string data = Data(self);
        return data.Substring((int)offset, (int)Math.Min(count, data.Length - offset));
    }

    public static void appendData(DomRealm dom, Node self, string data) => Replace(self, Data(self).Length, 0, data);

    public static void insertData(DomRealm dom, Node self, uint offset, string data)
    {
        Check(dom, self, offset);
        Replace(self, (int)offset, 0, data);
    }

    public static void deleteData(DomRealm dom, Node self, uint offset, uint count)
    {
        Check(dom, self, offset);
        Replace(self, (int)offset, (int)Math.Min(count, int.MaxValue), "");
    }

    public static void replaceData(DomRealm dom, Node self, uint offset, uint count, string data)
    {
        Check(dom, self, offset);
        Replace(self, (int)offset, (int)Math.Min(count, int.MaxValue), data);
    }
}

public static class TextImpl
{
    public static TextNode Construct(DomRealm dom, string data) => dom.CurrentDocument.CreateText(data);

    public static TextNode splitText(DomRealm dom, TextNode self, uint offset)
    {
        if (offset > self.Data.Length)
            throw DomError.IndexSize(dom, "The offset is greater than the text's length.");
        string data = self.Data;
        TextNode rest = self.Document.CreateText(data[(int)offset..]);
        if (self.Parent is { } parent)
            Tree.Insert(parent, rest, self.NextSibling);
        Mutations.CharacterData(self);
        self.Data = data[..(int)offset];
        return rest;
    }

    public static string get_wholeText(DomRealm dom, TextNode self)
    {
        Node first = self;
        while (first.PreviousSibling is TextNode previous)
            first = previous;
        var text = new System.Text.StringBuilder();
        for (Node n = first; n is TextNode t; n = n.NextSibling)
            text.Append(t.Data);
        return text.ToString();
    }
}

public static class CommentImpl
{
    public static Comment Construct(DomRealm dom, string data) => dom.CurrentDocument.CreateComment(data);
}

/// <summary>The interface without nodes (Tech-Debt W12): no engine node is a processing instruction, so no receiver passes its brand check.</summary>
public static class ProcessingInstructionImpl
{
    public static string get_target(DomRealm dom, Node self) => "";
}

public static class DocumentTypeImpl
{
    public static string get_name(DomRealm dom, DocumentType self) => self.Name;
    public static string get_publicId(DomRealm dom, DocumentType self) => self.PublicId ?? "";
    public static string get_systemId(DomRealm dom, DocumentType self) => self.SystemId ?? "";
}

public static class DocumentFragmentImpl
{
    public static DocumentFragment Construct(DomRealm dom) => dom.CurrentDocument.CreateDocumentFragment();
}

/// <summary>Namespace lookups (DOM §4.4, "locate a namespace" and "locate a namespace prefix") over the engine's names.</summary>
public static class NamespaceLookup
{
    private static Element ContextOf(Node node) => node switch
    {
        Element e => e,
        Document d => d.DocumentElement,
        DocumentType or DocumentFragment => null,
        _ => node.Parent as Element,
    };

    public static string Namespace(DomRealm dom, Node node, string prefix)
    {
        if (prefix == "")
            prefix = null;
        if (prefix == "xml")
            return "http://www.w3.org/XML/1998/namespace";
        if (prefix == "xmlns")
            return "http://www.w3.org/2000/xmlns/";
        for (Element e = ContextOf(node); e != null; e = e.Parent as Element)
        {
            if (ElementImpl.get_prefix(dom, e) == prefix)
                return ElementImpl.get_namespaceURI(dom, e);
            string declared = e.GetAttribute(prefix == null ? "xmlns" : "xmlns:" + prefix);
            if (declared != null)
                return declared.Length == 0 ? null : declared;
        }
        return null;
    }

    public static string Prefix(DomRealm dom, Node node, string ns)
    {
        if (string.IsNullOrEmpty(ns))
            return null;
        for (Element e = ContextOf(node); e != null; e = e.Parent as Element)
        {
            if (ElementImpl.get_namespaceURI(dom, e) == ns && ElementImpl.get_prefix(dom, e) is { } prefix)
                return prefix;
            for (int i = 0; i < e.AttributeCount; i++)
            {
                string name = e.Document.Atoms.Name(e.AttributeName(i));
                if (name.StartsWith("xmlns:", StringComparison.Ordinal) && e.AttributeValue(i) == ns)
                    return name[6..];
            }
        }
        return null;
    }
}
