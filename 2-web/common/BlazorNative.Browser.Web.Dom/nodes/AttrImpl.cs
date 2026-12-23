using System.Runtime.CompilerServices;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// An <c>Attr</c> (DOM §4.9.2): an attribute of an element by its qualified name, or one not attached (made by
/// <c>createAttribute</c> or removed), which keeps its value. The same object each time for an element's attribute.
/// Its Node members (it is a Node in the DOM) are not bound on it: an Attr is no engine node (Tech-Debt W12).
/// </summary>
public sealed class AttrNative : DomNative
{
    private static readonly ConditionalWeakTable<Element, Dictionary<string, AttrNative>> Attached = new ConditionalWeakTable<Element, Dictionary<string, AttrNative>>();

    internal static void Forget(Element owner) => Attached.Remove(owner);

    public Element Owner { get; private set; }
    public Document Document { get; private set; }
    public string Name { get; private set; }
    public string DetachedValue { get; private set; }

    public string Value => Owner?.GetAttribute(Name) ?? DetachedValue;

    public static AttrNative Of(DomRealm dom, Element element, string name)
    {
        Dictionary<string, AttrNative> map = Attached.GetValue(element, static _ => new Dictionary<string, AttrNative>(StringComparer.Ordinal));
        if (!map.TryGetValue(name, out AttrNative attr))
            map[name] = attr = Host.Make(dom, new AttrNative { Owner = element, Document = element.Document, Name = name }, InterfaceIds.Attr);
        return attr;
    }

    public static AttrNative Detached(DomRealm dom, Document document, string name, string value)
        => Host.Make(dom, new AttrNative { Document = document, Name = name, DetachedValue = value }, InterfaceIds.Attr);

    internal void Attach(DomRealm dom, Element element)
    {
        Owner = element;
        Document = element.Document;
        Attached.GetValue(element, static _ => new Dictionary<string, AttrNative>(StringComparer.Ordinal))[Name] = this;
    }

    internal void Detach(string value)
    {
        if (Owner != null && Attached.TryGetValue(Owner, out var map) && map.GetValueOrDefault(Name) == this)
            map.Remove(Name);
        DetachedValue = value;
        Owner = null;
    }

    public static string LocalOf(string qualified) => qualified.IndexOf(':') is > 0 and var i ? qualified[(i + 1)..] : qualified;

    public static string PrefixOf(string qualified) => qualified.IndexOf(':') is > 0 and var i ? qualified[..i] : null;

    /// <summary>The namespace a qualified attribute name stands for, as the HTML parser makes them on foreign elements; null for none.</summary>
    public static string NamespaceOf(string qualified) => PrefixOf(qualified) switch
    {
        "xlink" => "http://www.w3.org/1999/xlink",
        "xml" => "http://www.w3.org/XML/1998/namespace",
        "xmlns" => "http://www.w3.org/2000/xmlns/",
        _ => qualified == "xmlns" ? "http://www.w3.org/2000/xmlns/" : null,
    };
}

public static class AttrImpl
{
    public static string get_namespaceURI(DomRealm dom, AttrNative self) => AttrNative.NamespaceOf(self.Name);
    public static string get_prefix(DomRealm dom, AttrNative self) => AttrNative.PrefixOf(self.Name);
    public static string get_localName(DomRealm dom, AttrNative self) => AttrNative.LocalOf(self.Name);
    public static string get_name(DomRealm dom, AttrNative self) => self.Name;
    public static string get_value(DomRealm dom, AttrNative self) => self.Value;

    public static void set_value(DomRealm dom, AttrNative self, string value)
    {
        if (self.Owner != null)
        {
            Mutations.SetAttribute(self.Owner, self.Name, value);
            FormControlsImpl.AttributeChanged(self.Owner, self.Name);
        }
        else
            self.Detach(value);
    }

    public static Element get_ownerElement(DomRealm dom, AttrNative self) => self.Owner;
    public static bool get_specified(DomRealm dom, AttrNative self) => true;
}

/// <summary>An element's attributes as a <c>NamedNodeMap</c> (§4.9.1): indexed, and named by qualified name.</summary>
public sealed class NamedNodeMapNative(DomRealm dom, Element element) : LegacyNative
{
    public Element Element => element;
    public override bool HasIndexedProperties => true;
    public override bool HasNamedProperties => true;
    public override bool NamedEnumerable => false;
    public override int Length => element.AttributeCount;

    public override bool TryGetIndexed(uint index, out JsValue value)
    {
        if (index < element.AttributeCount)
        {
            value = new JsValue(AttrNative.Of(dom, element, element.Document.Atoms.Name(element.AttributeName((int)index))).Wrapper);
            return true;
        }
        value = default;
        return false;
    }

    public override bool IsSupportedName(string name) => element.GetAttribute(name) != null;

    public override bool TryGetNamed(string name, out JsValue value)
    {
        value = element.GetAttribute(name) != null ? new JsValue(AttrNative.Of(dom, element, name).Wrapper) : default;
        return value.O != null;
    }

    public override IEnumerable<string> SupportedNames()
    {
        for (int i = 0; i < element.AttributeCount; i++)
            yield return element.Document.Atoms.Name(element.AttributeName(i));
    }
}

public static class NamedNodeMapImpl
{
    public static uint get_length(DomRealm dom, NamedNodeMapNative self) => (uint)self.Length;

    public static AttrNative item(DomRealm dom, NamedNodeMapNative self, uint index)
        => self.TryGetIndexed(index, out JsValue v) ? (AttrNative)((PlatformObject)v.O).Native : null;

    public static AttrNative getNamedItem(DomRealm dom, NamedNodeMapNative self, string name)
        => ElementImpl.getAttributeNode(dom, self.Element, name);

    public static AttrNative getNamedItemNS(DomRealm dom, NamedNodeMapNative self, string ns, string localName)
    {
        Element e = self.Element;
        for (int i = 0; i < e.AttributeCount; i++)
        {
            string name = e.Document.Atoms.Name(e.AttributeName(i));
            if (AttrNative.LocalOf(name) == localName && AttrNative.NamespaceOf(name) == (ns == "" ? null : ns))
                return AttrNative.Of(dom, e, name);
        }
        return null;
    }

    public static AttrNative setNamedItem(DomRealm dom, NamedNodeMapNative self, AttrNative attr) => ElementImpl.setAttributeNode(dom, self.Element, attr);
    public static AttrNative setNamedItemNS(DomRealm dom, NamedNodeMapNative self, AttrNative attr) => ElementImpl.setAttributeNode(dom, self.Element, attr);

    public static AttrNative removeNamedItem(DomRealm dom, NamedNodeMapNative self, string name)
        => getNamedItem(dom, self, name) is { } attr ? ElementImpl.removeAttributeNode(dom, self.Element, attr) : throw DomError.NotFound(dom, $"No attribute '{name}'.");

    public static AttrNative removeNamedItemNS(DomRealm dom, NamedNodeMapNative self, string ns, string localName)
        => getNamedItemNS(dom, self, ns, localName) is { } attr ? ElementImpl.removeAttributeNode(dom, self.Element, attr) : throw DomError.NotFound(dom, $"No attribute '{localName}'.");
}
