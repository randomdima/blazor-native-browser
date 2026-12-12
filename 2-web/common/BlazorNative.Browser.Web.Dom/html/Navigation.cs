using BlazorNative.Browser.JavaScript;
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
    /// only by a fragment, by GET, is a fragment navigation; anything else goes to the navigable.
    /// </summary>
    public static void Navigate(DomRealm dom, Uri url, bool replace = false, string method = "GET", (byte[], string)? body = null)
    {
        if (dom.Host is not { } host || host.Document is not { } page)
            return;
        if (url.Scheme == "javascript")
        {
            string source = Uri.UnescapeDataString(url.OriginalString["javascript:".Length..]);
            host.QueueTask(() => RunJavaScriptUrl(dom, source));
            return;
        }
        Uri current = dom.StateOf(page).Url;
        if (method == "GET" && body == null && url.OriginalString.Contains('#') && SameButFragment(url, current))
        {
            NavigateToFragment(dom, url, replace);
            return;
        }
        // A navigation while the document loads replaces its entry (§7.4.2.2, "completely loaded").
        host.Navigable?.Navigate(new NavigationRequest(url) { Method = method, Body = body, Replace = replace || host.ReadyState != "complete", Referrer = current });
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
        return Uri.TryCreate(baseUrl, url, out Uri parsed) ? parsed : throw DomError.Syntax(dom, $"'{url}' is not a valid URL.");
    }
}

/// <summary>The window's <c>location</c> (HTML §7.10.4): the page's URL, and navigations by changing it.</summary>
public sealed class LocationNative : DomNative
{
}

public static class LocationImpl
{
    private static Uri Url(DomRealm dom) => Navigation.UrlOf(dom);

    public static string get_href(DomRealm dom, LocationNative self) => Url(dom).AbsoluteUri;
    public static void set_href(DomRealm dom, LocationNative self, string value) => Go(dom, Navigation.Parse(dom, value));

    /// <summary>"Location-object navigate" (§7.10.4.1): a replace while the document is not completely loaded (Navigation's).</summary>
    private static void Go(DomRealm dom, Uri url, bool replace = false) => Navigation.Navigate(dom, url, replace);

    public static string get_origin(DomRealm dom, LocationNative self) => Origin(Url(dom));

    internal static string Origin(Uri u) => u.Scheme is "http" or "https" or "ws" or "wss" or "ftp" ? u.GetLeftPart(UriPartial.Authority) : "null";

    public static string get_protocol(DomRealm dom, LocationNative self) => Url(dom).Scheme + ":";

    public static void set_protocol(DomRealm dom, LocationNative self, string value)
    {
        string scheme = value.Split(':')[0].ToLowerInvariant();
        if (scheme.Length == 0 || !char.IsAsciiLetter(scheme[0]) || !scheme.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.'))
            throw DomError.Syntax(dom, $"'{value}' is not a valid scheme.");
        Uri url = Url(dom);
        if (url.Scheme is not ("http" or "https") || scheme is not ("http" or "https"))
            return;
        Change(dom, b => b.Scheme = scheme, keepDefaultPort: false);
    }

    public static string get_host(DomRealm dom, LocationNative self) => Url(dom) is var u && u.IsDefaultPort ? u.Host : u.Host + ":" + u.Port;

    public static void set_host(DomRealm dom, LocationNative self, string value)
    {
        string[] parts = value.Split(':', 2);
        if (parts[0].Length == 0)
            return;
        Change(dom, b =>
        {
            b.Host = parts[0];
            if (parts.Length > 1 && int.TryParse(parts[1], out int port))
                b.Port = port;
        });
    }

    public static string get_hostname(DomRealm dom, LocationNative self) => Url(dom).Host;

    public static void set_hostname(DomRealm dom, LocationNative self, string value)
    {
        if (value.Length > 0)
            Change(dom, b => b.Host = value);
    }

    public static string get_port(DomRealm dom, LocationNative self) => Url(dom) is var u && !u.IsDefaultPort ? u.Port.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";

    public static void set_port(DomRealm dom, LocationNative self, string value)
    {
        string digits = new string(value.TakeWhile(char.IsAsciiDigit).ToArray());
        if (value.Length > 0 && digits.Length == 0)
            return;
        Change(dom, b => b.Port = digits.Length == 0 ? -1 : int.Parse(digits, System.Globalization.CultureInfo.InvariantCulture));
    }

    public static string get_pathname(DomRealm dom, LocationNative self) => Url(dom).AbsolutePath;

    public static void set_pathname(DomRealm dom, LocationNative self, string value)
    {
        if (Url(dom).Scheme is not ("http" or "https" or "file"))
            return;
        Change(dom, b => b.Path = value.Replace("?", "%3F").Replace("#", "%23"));
    }

    public static string get_search(DomRealm dom, LocationNative self) => Url(dom).Query is { Length: > 1 } q ? q : "";
    public static void set_search(DomRealm dom, LocationNative self, string value) => Change(dom, b => b.Query = value.StartsWith('?') ? value[1..] : value);

    public static string get_hash(DomRealm dom, LocationNative self) => Navigation.FragmentOf(Url(dom)) is { Length: > 0 } f ? "#" + f : "";

    public static void set_hash(DomRealm dom, LocationNative self, string value)
    {
        string fragment = value.StartsWith('#') ? value[1..] : value;
        Uri url = Url(dom);
        string next = Navigation.WithoutFragment(url) + "#" + fragment;
        if (Uri.TryCreate(next, UriKind.Absolute, out Uri target) && Navigation.FragmentOf(target) != Navigation.FragmentOf(url))
            Go(dom, target);
    }

    /// <summary>A URL changed from the page's, then navigated to; an empty query or fragment stays empty.</summary>
    private static void Change(DomRealm dom, Action<UriBuilder> change, bool keepDefaultPort = true)
    {
        Uri url = Url(dom);
        var builder = new UriBuilder(url);
        if (url.IsDefaultPort && !keepDefaultPort)
            builder.Port = -1;
        change(builder);
        Go(dom, builder.Uri);
    }

    public static void assign(DomRealm dom, LocationNative self, string url) => Go(dom, Navigation.Parse(dom, url));
    public static void replace(DomRealm dom, LocationNative self, string url) => Go(dom, Navigation.Parse(dom, url), replace: true);
    public static void reload(DomRealm dom, LocationNative self) => dom.Host?.Navigable?.Reload();
}

/// <summary>The window's <c>history</c> (HTML §7.4.3): the session history's length, traversal, and the page's own entries and state.</summary>
public sealed class HistoryNative : DomNative
{
}

public static class HistoryImpl
{
    public static uint get_length(DomRealm dom, HistoryNative self) => (uint)Math.Max(1, dom.Host?.Navigable?.HistoryLength ?? 1);

    public static string get_scrollRestoration(DomRealm dom, HistoryNative self) => Navigation.Page(dom) is { } page ? dom.StateOf(page).ScrollRestoration : "auto";

    public static void set_scrollRestoration(DomRealm dom, HistoryNative self, string value)
    {
        if (Navigation.Page(dom) is { } page)
            dom.StateOf(page).ScrollRestoration = value;
    }

    public static JsValue get_state(DomRealm dom, HistoryNative self) => Navigation.Page(dom) is { } page ? dom.StateOf(page).HistoryState : JsValue.Null;

    /// <summary>go (§7.4.3): 0 reloads; any other delta traverses, later.</summary>
    public static void go(DomRealm dom, HistoryNative self, int delta)
    {
        if (dom.Host?.Navigable is not { } navigable)
            return;
        if (delta == 0)
            navigable.Reload();
        else
            navigable.Traverse(delta);
    }

    public static void back(DomRealm dom, HistoryNative self) => go(dom, self, -1);
    public static void forward(DomRealm dom, HistoryNative self) => go(dom, self, 1);
    public static void pushState(DomRealm dom, HistoryNative self, JsValue data, string unused, string url) => PushOrReplace(dom, data, url, replace: false);
    public static void replaceState(DomRealm dom, HistoryNative self, JsValue data, string unused, string url) => PushOrReplace(dom, data, url, replace: true);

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
