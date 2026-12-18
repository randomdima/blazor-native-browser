using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.Web.Url;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>A navigation to another document a page asks for (HTML §7.4.2 "navigate"): a link, a form, <c>location</c>.</summary>
public sealed record NavigationRequest(Uri Url)
{
    public string Method { get; init; } = "GET";

    /// <summary>A form's entry list, encoded, and its media type; null for none.</summary>
    public (byte[] Content, string MediaType)? Body { get; init; }

    /// <summary>HTML's history handling "replace": the new document takes the current entry's place.</summary>
    public bool Replace { get; init; }

    /// <summary>The document that asked, for the <c>Referer</c>; null for none.</summary>
    public Uri Referrer { get; init; }
}

/// <summary>
/// The navigable a page's document is shown in (HTML §7.3), simplified to one tab: its session history and its
/// navigations, implemented by the browser. A document with none (a test's, DOMParser's) navigates nowhere.
/// </summary>
/// <remarks>
/// Same-document work (a fragment, <c>pushState</c>, <c>popstate</c>) is the bindings' (<see cref="Navigation"/>); the
/// navigable keeps the entries and loads other documents. A traversal it makes to another entry of the same document
/// comes back through <see cref="Navigation.Restore"/>.
/// </remarks>
public interface INavigable
{
    /// <summary><c>history.length</c>: the entries of the session history.</summary>
    int HistoryLength { get; }

    /// <summary>
    /// An entry of the document's own, after the current one (the entries after it dropped), or the current one replaced
    /// (<c>pushState</c>, <c>replaceState</c>, a fragment navigation): its URL and its serialized state
    /// (<see cref="StructuredClone.Serialize"/>), null for none.
    /// </summary>
    void SetEntry(Uri url, object state, bool replace);

    void Navigate(NavigationRequest request);

    void Reload();

    /// <summary><c>history.go(delta)</c>, done later (HTML §7.4.6.2); past either end nothing happens.</summary>
    void Traverse(int delta);
}

/// <summary>
/// A page's nested navigables (HTML §7.3.1, §4.8.5): the browsing context of each of its document's connected
/// <c>iframe</c>s, and the page's own place in its tab's tree of them. Implemented by the page's scripting; the bindings
/// ask it for windows and documents, and tell it what script did to the frames.
/// </summary>
public interface IFrames
{
    /// <summary>The bindings of <paramref name="frame"/>'s content navigable's active document, its navigable made if it has none yet; null for an element that holds none (not connected in the page).</summary>
    DomRealm RealmOf(Element frame);

    /// <summary>The document-tree child navigables (<c>window.length</c>), in tree order.</summary>
    int Count { get; }

    /// <summary>The active document's bindings of the child navigable at <paramref name="index"/>; null past the end.</summary>
    DomRealm At(int index);

    /// <summary>The parent navigable's active document's bindings; null for a top-level page.</summary>
    DomRealm Parent { get; }

    /// <summary>The top-level page's bindings: this page's own when it is top-level.</summary>
    DomRealm Top { get; }

    /// <summary>The element that holds the page as a frame (its container); null for a top-level page.</summary>
    Element FrameElement { get; }

    /// <summary>
    /// "The rules for choosing a navigable" (HTML §7.3.1.7) for a target name that is not empty or <c>_self</c>: the
    /// chosen navigable's active document's bindings; null when it would be a new one (<c>_blank</c>, a name no navigable
    /// of the tab has), which is not modelled.
    /// </summary>
    DomRealm Choose(string target);

    /// <summary>An <c>iframe</c> became connected in the page's document through the bindings (its insertion steps).</summary>
    void Inserted(Element frame);

    /// <summary>An <c>iframe</c> left the page's document (its removing steps): its navigable is destroyed.</summary>
    void Removed(Element frame);

    /// <summary>An <c>iframe</c>'s <c>src</c>, <c>srcdoc</c> or <c>name</c> changed through the bindings.</summary>
    void AttributeChanged(Element frame, string name);
}

/// <summary>The bindings' side of frames: iframes' insertion, removal and attribute changes told to their page, and the choice of a target.</summary>
public static class Frames
{
    /// <summary>The frames of the page whose document holds <paramref name="e"/>; null for a document with no browsing context.</summary>
    internal static IFrames Of(Element e)
        => (e.Document?.HostData as PlatformObject)?.Info.Dom is { Host: { } host, IsWorker: false } dom && host.Document == e.Document ? host.Frames : null;

    public static bool IsFrame(Element e) => e.Tag == KnownAtoms.Iframe && e.Namespace == ElementNamespace.Html;

    /// <summary>Whether any page of the process has made a frame's navigable: until then a removal looks for none.</summary>
    internal static volatile bool Any;

    /// <summary>The insertion steps of the <c>iframe</c>s <paramref name="node"/> brings into a connected tree (§4.8.5).</summary>
    internal static void Inserted(Node node)
    {
        if (!node.IsConnected || node is not ParentNode root)
            return;
        IFrames frames = null;
        for (Node n = root; n != null; n = Tree.Next(n, root))
        {
            if (n is Element e && IsFrame(e) && (frames ??= Of(e)) != null)
                frames.Inserted(e);
        }
    }

    /// <summary>Before <paramref name="node"/> leaves a connected tree: its <c>iframe</c>s, to tell their page once they have (<see cref="Removed"/>).</summary>
    internal static List<Element> Leaving(Node node)
    {
        if (!Any || !node.IsConnected || node is not ParentNode root)
            return null;
        List<Element> leaving = null;
        for (Node n = root; n != null; n = Tree.Next(n, root))
        {
            if (n is Element e && IsFrame(e))
                (leaving ??= new List<Element>()).Add(e);
        }
        return leaving;
    }

    internal static void Removed(Document document, List<Element> leaving)
    {
        if (leaving == null || (document?.HostData as PlatformObject)?.Info.Dom is not { Host: { } host } || host.Document != document || host.Frames is not { } frames)
            return;
        foreach (Element e in leaving)
        {
            if (!e.IsConnected)
                frames.Removed(e);
        }
    }

    internal static void AttributeChanged(Element e, string name)
    {
        if (name is "src" or "srcdoc" or "name" && e.IsConnected && Of(e) is { } frames)
            frames.AttributeChanged(e, name);
    }

    /// <summary>The bindings of the navigable a link's or a form's target names (§7.3.1.7); the page's own for none, <c>_self</c> or a navigable it cannot choose.</summary>
    public static DomRealm Choose(DomRealm dom, string target)
    {
        if (string.IsNullOrEmpty(target) || Ascii.Lower(target) == "_self")
            return dom;
        return dom.Host?.Frames?.Choose(target) ?? dom;
    }

    /// <summary>The target of the document's first <c>base</c> element with one (§4.2.3), or null.</summary>
    public static string BaseTarget(Document document)
    {
        for (Element e = SelectorQuery.Next(document, document); e != null; e = SelectorQuery.Next(e, document))
        {
            if (e.Tag == KnownAtoms.Base && e.Namespace == ElementNamespace.Html && e.GetAttribute("target") is { } target)
                return target;
        }
        return null;
    }
}

public static class HTMLIFrameElementImpl
{
    /// <summary>contentWindow (§4.8.5): the window of the content navigable's active document (no WindowProxy: a new document's window is another object).</summary>
    public static JsObject get_contentWindow(DomRealm dom, Element self) => Frames.Of(self)?.RealmOf(self)?.Global;

    /// <summary>contentDocument (§4.8.5, "the content document"): null unless the active document is same origin with the caller.</summary>
    public static Document get_contentDocument(DomRealm dom, Element self)
    {
        if (Frames.Of(self)?.RealmOf(self) is not { Host: { } child } content)
            return null;
        DomRealm caller = DomRealm.Of(Realm.CurrentOrNull) ?? dom;
        return MessagePortImpl.OriginOf(caller) == MessagePortImpl.OriginOf(content) ? child.Document : null;
    }
}

/// <summary>
/// Navigation within the bindings (HTML §7.4): what a page asks for is a fragment navigation of its own document, a
/// <c>javascript:</c> URL run in it, or a navigation the navigable makes; and a traversal back to an entry of the same
/// document restores its URL and state with <c>popstate</c> and <c>hashchange</c>.
/// </summary>
public static class Navigation
{
    public static Document Page(DomRealm dom) => dom.Host?.Document;

    /// <summary>The page's URL (its document's: what <c>location</c> and <c>document.URL</c> read).</summary>
    public static Uri UrlOf(DomRealm dom) => Page(dom) is { } page ? dom.StateOf(page).Url : dom.WindowUrl ?? new Uri("about:blank");

    /// <summary>
    /// "Navigate" (§7.4.2.2) from the page: a <c>javascript:</c> URL runs as a task; a URL that differs from the document's
    /// only by a fragment, by GET, is a fragment navigation; anything else goes to the navigable. <paramref name="dom"/> is
    /// the navigable's (a frame a target chose), <paramref name="source"/> the page that asked, for the <c>Referer</c>.
    /// </summary>
    public static void Navigate(DomRealm dom, Uri url, bool replace = false, string method = "GET", (byte[], string)? body = null, DomRealm source = null)
    {
        if (dom.Host is not { } host || host.Document is not { } page)
            return;
        if (url.Scheme == "javascript")
        {
            string code = Uri.UnescapeDataString(url.OriginalString["javascript:".Length..]);
            host.QueueTask(() => RunJavaScriptUrl(dom, code));
            return;
        }
        Uri current = dom.StateOf(page).Url;
        if (method == "GET" && body == null && url.OriginalString.Contains('#') && SameButFragment(url, current))
        {
            NavigateToFragment(dom, url, replace);
            return;
        }
        // A navigation while the document loads replaces its entry (§7.4.2.2, "completely loaded").
        Uri referrer = source != null && source != dom ? UrlOf(source) : current;
        host.Navigable?.Navigate(new NavigationRequest(url) { Method = method, Body = body, Replace = replace || host.ReadyState != "complete", Referrer = referrer });
    }

    private static void RunJavaScriptUrl(DomRealm dom, string source)
    {
        if (dom.Global.Get("eval").O is not JsFunction eval)
            return;
        try
        {
            eval.Call1(JsValue.Undefined, new JsValue(source));
        }
        catch (Exception e)
        {
            dom.ReportException(e);
        }
    }

    /// <summary>Whether two URLs are equal with their fragments excluded (URL Standard §4.6 "equal").</summary>
    public static bool SameButFragment(Uri a, Uri b)
        => string.Equals(WithoutFragment(a), WithoutFragment(b), StringComparison.Ordinal);

    public static string WithoutFragment(Uri url)
    {
        string s = url.AbsoluteUri;
        int hash = s.IndexOf('#');
        return hash < 0 ? s : s[..hash];
    }

    /// <summary>A URL's fragment without its <c>#</c>, null for none (an empty one is "").</summary>
    public static string FragmentOf(Uri url)
    {
        string s = url.AbsoluteUri;
        int hash = s.IndexOf('#');
        return hash < 0 ? null : s[(hash + 1)..];
    }

    /// <summary>
    /// "Navigate to a fragment" (§7.4.2.3.3): a new entry for the same document (or the current one replaced), the
    /// document's URL changed, the fragment scrolled to, its state null, then <c>hashchange</c> as a task when the
    /// fragment changed.
    /// </summary>
    public static void NavigateToFragment(DomRealm dom, Uri url, bool replace)
    {
        Document page = Page(dom);
        DocumentState state = dom.StateOf(page);
        Uri old = state.Url;
        dom.Host.Navigable?.SetEntry(url, null, replace);
        state.Url = url;
        state.HistoryState = JsValue.Null;
        ScrollToFragment(dom, page, FragmentOf(url));
        if (FragmentOf(old) != FragmentOf(url))
            QueueHashChange(dom, old, url);
    }

    private static void QueueHashChange(DomRealm dom, Uri old, Uri now)
        => dom.Host.QueueTask(() =>
        {
            HashChangeEventNative e = EventImpl.Make(dom, new HashChangeEventNative(), InterfaceIds.HashChangeEvent, "hashchange");
            (e.OldUrl, e.NewUrl) = (old.AbsoluteUri, now.AbsoluteUri);
            EventTargetImpl.Dispatch(dom, dom.Global, e);
        });

    /// <summary>
    /// "Scroll to the fragment" (§7.4.6.4): the indicated part (an element whose id is the fragment, decoded, else an
    /// <c>a</c> named so; the top for an empty fragment or <c>top</c>) scrolled to; nothing for a fragment naming nothing.
    /// </summary>
    public static void ScrollToFragment(DomRealm dom, Document page, string fragment)
    {
        if (fragment == null)
            return;
        if (IndicatedPart(page, fragment) is { } target)
            dom.Host.RevealFragment(target);
        else if (fragment.Length == 0 || string.Equals(PercentDecode(fragment), "top", StringComparison.OrdinalIgnoreCase))
            dom.Host.RevealFragment(null);
    }

    private static Element IndicatedPart(Document page, string fragment)
    {
        if (fragment.Length == 0)
            return null;
        if (Find(page, fragment) is { } raw)
            return raw;
        string decoded = PercentDecode(fragment);
        return decoded != fragment ? Find(page, decoded) : null;
    }

    /// <summary>Percent-decoded, then UTF-8 decoded without BOM sniffing, invalid bytes as U+FFFD (§7.4.6.4, "decoded fragment").</summary>
    private static string PercentDecode(string s)
    {
        var bytes = new List<byte>(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '%' && i + 2 < s.Length && char.IsAsciiHexDigit(s[i + 1]) && char.IsAsciiHexDigit(s[i + 2]))
            {
                bytes.Add(Convert.ToByte(s.Substring(i + 1, 2), 16));
                i += 2;
            }
            else
                bytes.AddRange(System.Text.Encoding.UTF8.GetBytes(s[i].ToString()));
        }
        return new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false).GetString([.. bytes]);
    }

    private static Element Find(Document page, string name)
    {
        if (page.GetElementById(name) is { } byId)
            return byId;
        for (Element e = SelectorQuery.Next(page, page); e != null; e = SelectorQuery.Next(e, page))
        {
            if (e.Tag == KnownAtoms.A && e.Namespace == ElementNamespace.Html && e.GetAttribute(KnownAtoms.Name) == name)
                return e;
        }
        return null;
    }

    /// <summary>
    /// A traversal to another entry of the page's document (§7.4.6.2, "update document for history step application"):
    /// its URL and state restored; with <paramref name="fire"/> (the document is not new) <c>popstate</c>, then
    /// <c>hashchange</c> as a task when the fragment changed.
    /// </summary>
    public static void Restore(DomRealm dom, Uri url, object state, bool fire)
    {
        if (Page(dom) is not { } page)
            return;
        DocumentState s = dom.StateOf(page);
        Uri old = s.Url;
        s.Url = url;
        s.HistoryState = StructuredClone.Deserialize(dom.Realm, state);
        if (!fire)
            return;
        PopStateEventNative e = EventImpl.Make(dom, new PopStateEventNative(), InterfaceIds.PopStateEvent, "popstate");
        e.State = s.HistoryState;
        EventTargetImpl.Dispatch(dom, dom.Global, e);
        if (FragmentOf(old) != FragmentOf(url))
            QueueHashChange(dom, old, url);
    }

    /// <summary>"Can have its URL rewritten" (§7.4.4): same origin parts; for other than HTTP(S) and <c>file:</c> only the query and fragment may change.</summary>
    public static bool CanRewrite(Uri document, Uri target)
    {
        if (document.Scheme != target.Scheme || document.UserInfo != target.UserInfo || document.Host != target.Host || document.Port != target.Port)
            return false;
        if (target.Scheme is "http" or "https")
            return true;
        if (target.Scheme == "file")
            return document.AbsolutePath == target.AbsolutePath;
        return document.GetComponents(UriComponents.Path, UriFormat.UriEscaped) == target.GetComponents(UriComponents.Path, UriFormat.UriEscaped);
    }

    /// <summary>A URL parsed against the page's base URL; a SyntaxError DOMException when it is not one.</summary>
    public static Uri Parse(DomRealm dom, string url)
    {
        Document page = Page(dom);
        Uri baseUrl = page != null ? dom.BaseUrl(page) : UrlOf(dom);
        return WebUrl.Parse(url, WebUrl.Parse(baseUrl.AbsoluteUri))?.ToUri() ?? throw DomError.Syntax(dom, $"'{url}' is not a valid URL.");
    }
}

/// <summary>The window's <c>location</c> (HTML §7.10.4): the page's URL, and navigations by changing it.</summary>
public sealed class LocationNative : DomNative
{
}

public static class LocationImpl
{
    private static WebUrl Url(DomRealm dom) => WebUrl.Parse(Navigation.UrlOf(dom).AbsoluteUri) ?? new WebUrl { Scheme = "about", OpaquePath = "blank" };

    public static string get_href(DomRealm dom, LocationNative self) => Url(dom).Href;
    public static void set_href(DomRealm dom, LocationNative self, string value) => Go(dom, Navigation.Parse(dom, value));

    /// <summary>"Location-object navigate" (§7.10.4.1): a replace while the document is not completely loaded (Navigation's).</summary>
    private static void Go(DomRealm dom, Uri url, bool replace = false) => Navigation.Navigate(dom, url, replace);

    /// <summary>A setter's steps (§7.10.4): a copy of the URL changed by the URL Standard's setter, then navigated to.</summary>
    private static void Change(DomRealm dom, Action<WebUrl> change, Func<WebUrl, bool> applies = null)
    {
        WebUrl copy = Url(dom);
        if (applies != null && !applies(copy))
            return;
        change(copy);
        if (copy.ToUri() is { } url)
            Go(dom, url);
    }

    public static string get_origin(DomRealm dom, LocationNative self) => Url(dom).Origin;

    internal static string Origin(Uri u) => WebUrl.Parse(u.AbsoluteUri)?.Origin ?? "null";

    public static string get_protocol(DomRealm dom, LocationNative self) => Url(dom).Protocol;

    public static void set_protocol(DomRealm dom, LocationNative self, string value)
    {
        WebUrl copy = Url(dom);
        if (WebUrl.BasicParse(value + ":", null, copy, UrlState.SchemeStart) == null)
            throw DomError.Syntax(dom, $"'{value}' is not a valid scheme.");
        if (copy.Scheme is "http" or "https" && copy.ToUri() is { } url)
            Go(dom, url);
    }

    public static string get_host(DomRealm dom, LocationNative self) => Url(dom).HostAndPort;
    public static void set_host(DomRealm dom, LocationNative self, string value) => Change(dom, u => u.HostAndPort = value, u => !u.HasOpaquePath);
    public static string get_hostname(DomRealm dom, LocationNative self) => Url(dom).Hostname;
    public static void set_hostname(DomRealm dom, LocationNative self, string value) => Change(dom, u => u.Hostname = value, u => !u.HasOpaquePath);
    public static string get_port(DomRealm dom, LocationNative self) => Url(dom).PortString;
    public static void set_port(DomRealm dom, LocationNative self, string value) => Change(dom, u => u.PortString = value, u => !u.CannotHaveUsernamePasswordPort);
    public static string get_pathname(DomRealm dom, LocationNative self) => Url(dom).Pathname;
    public static void set_pathname(DomRealm dom, LocationNative self, string value) => Change(dom, u => u.Pathname = value, u => !u.HasOpaquePath);
    public static string get_search(DomRealm dom, LocationNative self) => Url(dom).Search;
    public static void set_search(DomRealm dom, LocationNative self, string value) => Change(dom, u => u.Search = value);
    public static string get_hash(DomRealm dom, LocationNative self) => Url(dom).Hash;

    /// <summary>hash's setter (§7.10.4): the fragment set as the URL Standard's setter does; nothing when it is the same.</summary>
    public static void set_hash(DomRealm dom, LocationNative self, string value)
    {
        WebUrl copy = Url(dom);
        string before = copy.Fragment;
        copy.Fragment = "";
        WebUrl.BasicParse(value.StartsWith('#') ? value[1..] : value, null, copy, UrlState.Fragment);
        if (copy.Fragment != before && copy.ToUri() is { } url)
            Go(dom, url);
    }

    public static void assign(DomRealm dom, LocationNative self, string url) => Go(dom, Navigation.Parse(dom, url));
    public static void replace(DomRealm dom, LocationNative self, string url) => Go(dom, Navigation.Parse(dom, url), replace: true);
    public static void reload(DomRealm dom, LocationNative self) => dom.Host?.Navigable?.Reload();
}

/// <summary>The window's <c>history</c> (HTML §7.4.3): the session history's length, traversal, and the page's own entries and state.</summary>
public sealed class HistoryNative : DomNative
{
}

/// <remarks>
/// Each member acts on the window its <c>History</c> belongs to, not on the realm of the function called: a page may call
/// another realm's <c>History.prototype.pushState</c> on its own <c>history</c> (a pristine copy taken from a frame).
/// </remarks>
public static class HistoryImpl
{
    private static DomRealm Own(DomRealm dom, HistoryNative self) => self.Wrapper?.Info.Dom ?? dom;

    public static uint get_length(DomRealm dom, HistoryNative self) => (uint)Math.Max(1, Own(dom, self).Host?.Navigable?.HistoryLength ?? 1);

    public static string get_scrollRestoration(DomRealm dom, HistoryNative self)
    {
        dom = Own(dom, self);
        return Navigation.Page(dom) is { } page ? dom.StateOf(page).ScrollRestoration : "auto";
    }

    public static void set_scrollRestoration(DomRealm dom, HistoryNative self, string value)
    {
        dom = Own(dom, self);
        if (Navigation.Page(dom) is { } page)
            dom.StateOf(page).ScrollRestoration = value;
    }

    public static JsValue get_state(DomRealm dom, HistoryNative self)
    {
        dom = Own(dom, self);
        return Navigation.Page(dom) is { } page ? dom.StateOf(page).HistoryState : JsValue.Null;
    }

    /// <summary>go (§7.4.3): 0 reloads; any other delta traverses, later.</summary>
    public static void go(DomRealm dom, HistoryNative self, int delta)
    {
        if (Own(dom, self).Host?.Navigable is not { } navigable)
            return;
        if (delta == 0)
            navigable.Reload();
        else
            navigable.Traverse(delta);
    }

    public static void back(DomRealm dom, HistoryNative self) => go(dom, self, -1);
    public static void forward(DomRealm dom, HistoryNative self) => go(dom, self, 1);
    public static void pushState(DomRealm dom, HistoryNative self, JsValue data, string unused, string url) => PushOrReplace(Own(dom, self), data, url, replace: false);
    public static void replaceState(DomRealm dom, HistoryNative self, JsValue data, string unused, string url) => PushOrReplace(Own(dom, self), data, url, replace: true);

    /// <summary>"The shared history push/replace state steps" (§7.4.3): the state serialized, the URL checked, then the entry and the document's URL and state updated.</summary>
    private static void PushOrReplace(DomRealm dom, JsValue data, string url, bool replace)
    {
        if (Navigation.Page(dom) is not { } page)
            return;
        object serialized = StructuredClone.Serialize(dom, data);
        DocumentState state = dom.StateOf(page);
        Uri target = state.Url;
        if (!string.IsNullOrEmpty(url))
        {
            if (!Uri.TryCreate(dom.BaseUrl(page), url, out target))
                throw DomError.Security(dom, $"'{url}' is not a valid URL.");
            if (!Navigation.CanRewrite(state.Url, target))
                throw DomError.Security(dom, $"A history state object with URL '{target.AbsoluteUri}' cannot be created in a document with URL '{state.Url.AbsoluteUri}'.");
        }
        dom.Host?.Navigable?.SetEntry(target, serialized, replace);
        state.Url = target;
        state.HistoryState = StructuredClone.Deserialize(dom.Realm, serialized);
    }
}


/// <summary>A <c>URL</c> object (URL Standard §6.1): its URL record, and the query object that follows it.</summary>
public sealed class UrlNative : DomNative
{
    public WebUrl Url;
    public UrlSearchParamsNative Query;
}

/// <summary>A <c>URLSearchParams</c> (§6.2): a list of name-value pairs, and the URL object it writes its query back to.</summary>
public sealed class UrlSearchParamsNative : DomNative
{
    public List<KeyValuePair<string, string>> List = new List<KeyValuePair<string, string>>();
    public UrlNative Owner;

    /// <summary>The update steps (§6.2): the owner's query from the list, null when it is empty.</summary>
    public void Update()
    {
        if (Owner == null)
            return;
        string query = UrlEncoded.Serialize(List);
        Owner.Url.Query = query.Length == 0 ? null : query;
    }
}

public static class URLImpl
{
    private static WebUrl ParseWithBase(string url, string baseUrl) => baseUrl == null ? WebUrl.Parse(url) : WebUrl.Parse(url, baseUrl);

    public static UrlNative Construct(DomRealm dom, string url, string baseUrl)
    {
        if (baseUrl != null && WebUrl.Parse(baseUrl) == null)
            throw JsException.TypeError($"Failed to construct 'URL': Invalid base URL '{baseUrl}'.");
        WebUrl parsed = ParseWithBase(url, baseUrl) ?? throw JsException.TypeError($"Failed to construct 'URL': Invalid URL '{url}'.");
        var native = new UrlNative { Url = parsed };
        native.Query = Host.Make(dom, new UrlSearchParamsNative { List = parsed.Query == null ? [] : UrlEncoded.Parse(parsed.Query), Owner = native }, InterfaceIds.URLSearchParams);
        return native;
    }

    public static UrlNative static_parse(DomRealm dom, string url, string baseUrl)
    {
        WebUrl parsed = ParseWithBase(url, baseUrl);
        if (parsed == null)
            return null;
        UrlNative native = Host.Make(dom, new UrlNative { Url = parsed }, InterfaceIds.URL);
        native.Query = Host.Make(dom, new UrlSearchParamsNative { List = parsed.Query == null ? [] : UrlEncoded.Parse(parsed.Query), Owner = native }, InterfaceIds.URLSearchParams);
        return native;
    }

    public static bool static_canParse(DomRealm dom, string url, string baseUrl) => ParseWithBase(url, baseUrl) != null;

    public static string get_href(DomRealm dom, UrlNative self) => self.Url.Href;

    public static void set_href(DomRealm dom, UrlNative self, string value)
    {
        self.Url = WebUrl.Parse(value) ?? throw JsException.TypeError($"Failed to set the 'href' property on 'URL': Invalid URL '{value}'.");
        self.Query.List = self.Url.Query == null ? [] : UrlEncoded.Parse(self.Url.Query);
    }

    public static string toJSON(DomRealm dom, UrlNative self) => self.Url.Href;
    public static string get_origin(DomRealm dom, UrlNative self) => self.Url.Origin;
    public static string get_protocol(DomRealm dom, UrlNative self) => self.Url.Protocol;
    public static void set_protocol(DomRealm dom, UrlNative self, string value) => self.Url.Protocol = value;
    public static string get_username(DomRealm dom, UrlNative self) => self.Url.Username;
    public static void set_username(DomRealm dom, UrlNative self, string value) => self.Url.SetUsername(value);
    public static string get_password(DomRealm dom, UrlNative self) => self.Url.Password;
    public static void set_password(DomRealm dom, UrlNative self, string value) => self.Url.SetPassword(value);
    public static string get_host(DomRealm dom, UrlNative self) => self.Url.HostAndPort;
    public static void set_host(DomRealm dom, UrlNative self, string value) => self.Url.HostAndPort = value;
    public static string get_hostname(DomRealm dom, UrlNative self) => self.Url.Hostname;
    public static void set_hostname(DomRealm dom, UrlNative self, string value) => self.Url.Hostname = value;
    public static string get_port(DomRealm dom, UrlNative self) => self.Url.PortString;
    public static void set_port(DomRealm dom, UrlNative self, string value) => self.Url.PortString = value;
    public static string get_pathname(DomRealm dom, UrlNative self) => self.Url.Pathname;
    public static void set_pathname(DomRealm dom, UrlNative self, string value) => self.Url.Pathname = value;
    public static string get_search(DomRealm dom, UrlNative self) => self.Url.Search;

    public static void set_search(DomRealm dom, UrlNative self, string value)
    {
        self.Url.Search = value;
        self.Query.List = self.Url.Query == null ? [] : UrlEncoded.Parse(self.Url.Query);
    }

    public static UrlSearchParamsNative get_searchParams(DomRealm dom, UrlNative self) => self.Query;

    /// <summary>createObjectURL (File API §8.4): a <c>blob:</c> URL of the global's origin for <paramref name="blob"/>.</summary>
    public static string static_createObjectURL(DomRealm dom, BlobNative blob) => BlobUrls.Add(blob, WindowOrWorkerGlobalScopeImpl.get_origin(dom, null));

    public static void static_revokeObjectURL(DomRealm dom, string url)
    {
        if (WebUrl.Parse(url) is { Scheme: "blob" })
            BlobUrls.Revoke(url);
    }
    public static string get_hash(DomRealm dom, UrlNative self) => self.Url.Hash;
    public static void set_hash(DomRealm dom, UrlNative self, string value) => self.Url.Hash = value;
}

public static class URLSearchParamsImpl
{
    public static UrlSearchParamsNative Construct(DomRealm dom, Union_SequenceSequenceUSVString_or_RecordUSVStringUSVString_or_USVString init)
    {
        var native = new UrlSearchParamsNative();
        switch (init.Which)
        {
            case 0:
                foreach (string[] pair in init.V0)
                {
                    if (pair.Length != 2)
                        throw JsException.TypeError("Failed to construct 'URLSearchParams': a sequence's element does not contain exactly two elements.");
                    native.List.Add(new KeyValuePair<string, string>(pair[0], pair[1]));
                }
                break;
            case 1:
                native.List.AddRange(init.V1);
                break;
            case 2:
                string s = init.V2;
                native.List = UrlEncoded.Parse(s.StartsWith('?') ? s[1..] : s);
                break;
        }
        return native;
    }

    public static uint get_size(DomRealm dom, UrlSearchParamsNative self) => (uint)self.List.Count;

    public static void append(DomRealm dom, UrlSearchParamsNative self, string name, string value)
    {
        self.List.Add(new KeyValuePair<string, string>(name, value));
        self.Update();
    }

    public static void delete(DomRealm dom, UrlSearchParamsNative self, string name, string value)
    {
        self.List.RemoveAll(p => p.Key == name && (value == null || p.Value == value));
        self.Update();
    }

    public static string get(DomRealm dom, UrlSearchParamsNative self, string name) => self.List.FirstOrDefault(p => p.Key == name) is { Key: not null } p ? p.Value : null;
    public static string[] getAll(DomRealm dom, UrlSearchParamsNative self, string name) => [.. self.List.Where(p => p.Key == name).Select(p => p.Value)];
    public static bool has(DomRealm dom, UrlSearchParamsNative self, string name, string value) => self.List.Any(p => p.Key == name && (value == null || p.Value == value));

    public static void set(DomRealm dom, UrlSearchParamsNative self, string name, string value)
    {
        int first = self.List.FindIndex(p => p.Key == name);
        if (first < 0)
            self.List.Add(new KeyValuePair<string, string>(name, value));
        else
        {
            self.List[first] = new KeyValuePair<string, string>(name, value);
            for (int i = self.List.Count - 1; i > first; i--)
            {
                if (self.List[i].Key == name)
                    self.List.RemoveAt(i);
            }
        }
        self.Update();
    }

    /// <summary>sort (§6.2): a stable sort by the names' UTF-16 code units.</summary>
    public static void sort(DomRealm dom, UrlSearchParamsNative self)
    {
        self.List = [.. self.List.OrderBy(p => p.Key, StringComparer.Ordinal)];
        self.Update();
    }

    public static string toString(DomRealm dom, UrlSearchParamsNative self) => UrlEncoded.Serialize(self.List);

    public static IReadOnlyList<KeyValuePair<JsValue, JsValue>> Pairs(DomRealm dom, UrlSearchParamsNative self)
        => [.. self.List.Select(p => new KeyValuePair<JsValue, JsValue>(new JsValue((object)p.Key), new JsValue((object)p.Value)))];
}
