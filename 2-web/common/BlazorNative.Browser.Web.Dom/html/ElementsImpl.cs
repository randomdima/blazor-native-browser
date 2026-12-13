using BlazorNative.Browser.Web.Url;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// The URL decomposition attributes of links (HTML §4.6.4, HTMLHyperlinkElementUtils): <c>href</c> parsed against the base
/// URL by the URL Standard's parser; setting a part runs the URL API's setter on a copy and writes <c>href</c> back.
/// </summary>
public static class HTMLHyperlinkElementUtilsImpl
{
    internal static WebUrl WebUrlOf(DomRealm dom, Element e)
        => e.GetAttribute(KnownAtoms.Href) is { } href ? WebUrl.Parse(href, dom.BaseWebUrl(e.Document)) : null;

    internal static Uri Url(DomRealm dom, Element e) => WebUrlOf(dom, e)?.ToUri();

    public static string get_href(DomRealm dom, Element self) => WebUrlOf(dom, self)?.Href ?? self.GetAttribute(KnownAtoms.Href) ?? "";
    public static void set_href(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, KnownAtoms.Href, value);
}

public static class HyperlinkElementUtilsImpl
{
    private static string Part(DomRealm dom, Element e, Func<WebUrl, string> part) => HTMLHyperlinkElementUtilsImpl.WebUrlOf(dom, e) is { } url ? part(url) : "";

    private static void Change(DomRealm dom, Element e, Action<WebUrl> change, Func<WebUrl, bool> applies = null)
    {
        if (HTMLHyperlinkElementUtilsImpl.WebUrlOf(dom, e) is not { } url || applies != null && !applies(url))
            return;
        change(url);
        Mutations.SetAttribute(e, KnownAtoms.Href, url.Href);
    }

    public static string get_origin(DomRealm dom, Element self) => Part(dom, self, u => u.Origin) is { Length: > 0 } o ? o : "";
    public static string get_protocol(DomRealm dom, Element self) => Part(dom, self, u => u.Protocol) is { Length: > 0 } p ? p : ":";
    public static void set_protocol(DomRealm dom, Element self, string value) => Change(dom, self, u => u.Protocol = value);
    public static string get_username(DomRealm dom, Element self) => Part(dom, self, u => u.Username);
    public static void set_username(DomRealm dom, Element self, string value) => Change(dom, self, u => u.SetUsername(value));
    public static string get_password(DomRealm dom, Element self) => Part(dom, self, u => u.Password);
    public static void set_password(DomRealm dom, Element self, string value) => Change(dom, self, u => u.SetPassword(value));
    public static string get_host(DomRealm dom, Element self) => Part(dom, self, u => u.HostAndPort);
    public static void set_host(DomRealm dom, Element self, string value) => Change(dom, self, u => u.HostAndPort = value, u => !u.HasOpaquePath);
    public static string get_hostname(DomRealm dom, Element self) => Part(dom, self, u => u.Hostname);
    public static void set_hostname(DomRealm dom, Element self, string value) => Change(dom, self, u => u.Hostname = value, u => !u.HasOpaquePath);
    public static string get_port(DomRealm dom, Element self) => Part(dom, self, u => u.PortString);
    public static void set_port(DomRealm dom, Element self, string value) => Change(dom, self, u => u.PortString = value);
    public static string get_pathname(DomRealm dom, Element self) => Part(dom, self, u => u.Pathname);
    public static void set_pathname(DomRealm dom, Element self, string value) => Change(dom, self, u => u.Pathname = value, u => !u.HasOpaquePath);
    public static string get_search(DomRealm dom, Element self) => Part(dom, self, u => u.Search);
    public static void set_search(DomRealm dom, Element self, string value) => Change(dom, self, u => u.Search = value);
    public static string get_hash(DomRealm dom, Element self) => Part(dom, self, u => u.Hash);
    public static void set_hash(DomRealm dom, Element self, string value) => Change(dom, self, u => u.Hash = value);
}

public static class HTMLAnchorElementImpl
{
    public static string get_text(DomRealm dom, Element self) => Tree.DescendantText(self);
    public static void set_text(DomRealm dom, Element self, string value) => NodeImpl.set_textContent(dom, self, value);
}

public static class HTMLTitleElementImpl
{
    public static string get_text(DomRealm dom, Element self) => Tree.DescendantText(self);
    public static void set_text(DomRealm dom, Element self, string value) => NodeImpl.set_textContent(dom, self, value);
}

public static class HTMLScriptElementImpl
{
    public static string get_src(DomRealm dom, Element self) => Reflection.GetUrl(dom, self, KnownAtoms.Src, "src");
    public static void set_src(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, KnownAtoms.Src, value);
    public static string get_text(DomRealm dom, Element self) => Tree.DescendantText(self);
    public static void set_text(DomRealm dom, Element self, string value) => NodeImpl.set_textContent(dom, self, value);
}

public static class HTMLImageElementImpl
{
    private static (float Width, float Height) Box(DomRealm dom, Element e) => Geometry.BoundingBox(dom, e) is { } r ? (r.Width, r.Height) : (0, 0);

    public static uint get_width(DomRealm dom, Element self) => (uint)(Box(dom, self).Width is > 0 and var w ? w : Reflection.GetUnsignedLong(self, KnownAtoms.Width, "width", 0, false));
    public static void set_width(DomRealm dom, Element self, uint value) => Reflection.SetUnsignedLong(self, KnownAtoms.Width, "width", value, 0, false);
    public static uint get_height(DomRealm dom, Element self) => (uint)(Box(dom, self).Height is > 0 and var h ? h : Reflection.GetUnsignedLong(self, KnownAtoms.Height, "height", 0, false));
    public static void set_height(DomRealm dom, Element self, uint value) => Reflection.SetUnsignedLong(self, KnownAtoms.Height, "height", value, 0, false);

    /// <summary>The image's natural size is the engine's image store's, not reachable from here yet: 0 (Tech-Debt W13).</summary>
    public static uint get_naturalWidth(DomRealm dom, Element self) => 0;
    public static uint get_naturalHeight(DomRealm dom, Element self) => 0;
    public static bool get_complete(DomRealm dom, Element self) => true;
}

public static class HTMLCanvasElementImpl
{
    public static uint get_width(DomRealm dom, Element self) => Reflection.GetUnsignedLong(self, KnownAtoms.Width, "width", 300, false);
    public static void set_width(DomRealm dom, Element self, uint value) => Reflection.SetUnsignedLong(self, KnownAtoms.Width, "width", value, 300, false);
    public static uint get_height(DomRealm dom, Element self) => Reflection.GetUnsignedLong(self, KnownAtoms.Height, "height", 150, false);
    public static void set_height(DomRealm dom, Element self, uint value) => Reflection.SetUnsignedLong(self, KnownAtoms.Height, "height", value, 150, false);
}

public static class HTMLTemplateElementImpl
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Element, DocumentFragment> Contents = new System.Runtime.CompilerServices.ConditionalWeakTable<Element, DocumentFragment>();

    /// <summary>
    /// A template's contents as a <c>DocumentFragment</c> (HTML §4.12.3), the same each time. The engine keeps a parsed
    /// template's in a detached element (Blazor Native's E29): they move into the fragment the first time script asks,
    /// as templating libraries clone the content (<c>importNode(template.content, true)</c>) and must get its children.
    /// </summary>
    public static DocumentFragment get_content(DomRealm dom, Element self)
    {
        if (Contents.TryGetValue(self, out DocumentFragment content))
            return content;
        content = self.Document.CreateDocumentFragment();
        if (self.Document.TemplateContent(self) is { } parsed)
        {
            while (parsed.FirstChild is { } child)
                content.InsertBefore(child, null);
        }
        Contents.AddOrUpdate(self, content);
        return content;
    }
}

/// <summary>HTMLBaseElement (HTML §4.2.3): <c>href</c> its frozen base URL, parsed against the document's URL.</summary>
public static class HTMLBaseElementImpl
{
    public static string get_href(DomRealm dom, Element self)
    {
        string href = self.GetAttribute(KnownAtoms.Href) ?? "";
        WebUrl documentUrl = WebUrl.Parse(dom.StateOf(self.Document).Url.AbsoluteUri);
        return WebUrl.Parse(href, documentUrl)?.Href ?? href;
    }

    public static void set_href(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, KnownAtoms.Href, value);
}

/// <summary>
/// The dialog element (HTML §4.11.4) as far as BR1's target sites need it: <c>open</c> shown and hidden by the user agent
/// sheet, <c>close</c> fired as a task. No top layer, modality or focus steps: a modal dialog shows in place (Tech-Debt W25).
/// </summary>
public static class HTMLDialogElementImpl
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Element, string> ReturnValues = new System.Runtime.CompilerServices.ConditionalWeakTable<Element, string>();

    public static string get_returnValue(DomRealm dom, Element self) => ReturnValues.TryGetValue(self, out string value) ? value : "";
    public static void set_returnValue(DomRealm dom, Element self, string value) => ReturnValues.AddOrUpdate(self, value);

    public static void show(DomRealm dom, Element self)
    {
        if (self.GetAttribute("open") == null)
            Mutations.SetAttribute(self, "open", "");
    }

    public static void showModal(DomRealm dom, Element self)
    {
        if (self.GetAttribute("open") != null)
            return;
        if (!self.IsConnected)
            throw DomError.InvalidState(dom, "Failed to execute 'showModal' on 'HTMLDialogElement': The element is not in a Document.");
        Mutations.SetAttribute(self, "open", "");
    }

    public static void close(DomRealm dom, Element self, string returnValue)
    {
        if (self.GetAttribute("open") == null)
            return;
        Mutations.RemoveAttribute(self, "open");
        if (returnValue != null)
            set_returnValue(dom, self, returnValue);
        dom.Host?.QueueTask(() => EventTargetImpl.Dispatch(dom, Host.WrapperOf(dom, self), EventImpl.Make(dom, new EventNative(), InterfaceIds.Event, "close")));
    }

    public static void requestClose(DomRealm dom, Element self, string returnValue) => close(dom, self, returnValue);
}
