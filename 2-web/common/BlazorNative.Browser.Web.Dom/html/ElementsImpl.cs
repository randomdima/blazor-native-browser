using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>The URL decomposition attributes of links (HTML §4.6.4, HTMLHyperlinkElementUtils): read from <c>href</c> resolved against the base URL; setting a part rewrites <c>href</c>.</summary>
public static class HTMLHyperlinkElementUtilsImpl
{
    internal static Uri Url(DomRealm dom, Element e)
        => e.GetAttribute(KnownAtoms.Href) is { } href && Uri.TryCreate(dom.BaseUrl(e.Document), href.Trim(), out Uri url) ? url : null;

    public static string get_href(DomRealm dom, Element self) => Url(dom, self)?.AbsoluteUri ?? self.GetAttribute(KnownAtoms.Href) ?? "";
    public static void set_href(DomRealm dom, Element self, string value) => self.SetAttribute(KnownAtoms.Href, value);
}

public static class HyperlinkElementUtilsImpl
{
    private static string Part(DomRealm dom, Element e, Func<Uri, string> part) => HTMLHyperlinkElementUtilsImpl.Url(dom, e) is { } url ? part(url) : "";

    private static void Change(DomRealm dom, Element e, Action<UriBuilder> change)
    {
        if (HTMLHyperlinkElementUtilsImpl.Url(dom, e) is not { } url)
            return;
        var builder = new UriBuilder(url);
        change(builder);
        e.SetAttribute(KnownAtoms.Href, builder.Uri.AbsoluteUri);
    }

    public static string get_origin(DomRealm dom, Element self) => Part(dom, self, u => u.Scheme is "http" or "https" ? u.GetLeftPart(UriPartial.Authority) : "null");
    public static string get_protocol(DomRealm dom, Element self) => Part(dom, self, u => u.Scheme + ":") is { Length: > 0 } p ? p : ":";
    public static void set_protocol(DomRealm dom, Element self, string value) => Change(dom, self, b => b.Scheme = value.TrimEnd(':'));
    public static string get_host(DomRealm dom, Element self) => Part(dom, self, u => u.IsDefaultPort ? u.Host : u.Host + ":" + u.Port);
    public static void set_host(DomRealm dom, Element self, string value) => Change(dom, self, b => b.Host = value.Split(':')[0]);
    public static string get_hostname(DomRealm dom, Element self) => Part(dom, self, u => u.Host);
    public static void set_hostname(DomRealm dom, Element self, string value) => Change(dom, self, b => b.Host = value);
    public static string get_port(DomRealm dom, Element self) => Part(dom, self, u => u.IsDefaultPort ? "" : u.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
    public static void set_port(DomRealm dom, Element self, string value) => Change(dom, self, b => b.Port = int.TryParse(value, out int p) ? p : -1);
    public static string get_pathname(DomRealm dom, Element self) => Part(dom, self, u => u.AbsolutePath);
    public static void set_pathname(DomRealm dom, Element self, string value) => Change(dom, self, b => b.Path = value);
    public static string get_search(DomRealm dom, Element self) => Part(dom, self, u => u.Query.Length > 1 ? u.Query : "");
    public static void set_search(DomRealm dom, Element self, string value) => Change(dom, self, b => b.Query = value.TrimStart('?'));
    public static string get_hash(DomRealm dom, Element self) => Part(dom, self, u => u.Fragment.Length > 1 ? u.Fragment : "");
    public static void set_hash(DomRealm dom, Element self, string value) => Change(dom, self, b => b.Fragment = value.TrimStart('#'));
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
    public static void set_src(DomRealm dom, Element self, string value) => self.SetAttribute(KnownAtoms.Src, value);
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
    /// <summary>A template's contents: the engine keeps them in a detached element, not a fragment yet (Tech-Debt E29 in Blazor Native), which is what script gets.</summary>
    public static Node get_content(DomRealm dom, Element self) => self.Document.TemplateContent(self) ?? (Node)self.Document.CreateDocumentFragment();
}
