using System.Net;
using System.Text;

namespace BlazorNative.Browser.Web.Network;

/// <summary>
/// The cookie jar (RFC 6265bis, §5.7 storing and §5.8.3 retrieving): cookies by domain and path, host-only or for
/// subdomains, <c>Secure</c> only over <c>https</c>, <c>SameSite</c> kept from cross-site requests (a missing one taken
/// as <c>Lax</c>), the <c>__Secure-</c> and <c>__Host-</c> prefixes, expiry, and at most 50 cookies a domain.
/// </summary>
/// <remarks>
/// Thread-safe. Kept in memory for the browser's life: persisting it per profile is WP5's (Browser-Plan §4.4). Not
/// <see cref="CookieContainer"/>, which has no <c>SameSite</c> (Browser-Plan §4.4). Without the Public Suffix List
/// (Tech-Debt N2) a <c>Domain</c> attribute is refused only when it is a single label (<c>com</c>), so a page on
/// <c>a.example.co.uk</c> can set a cookie for <c>co.uk</c>.
/// </remarks>
public sealed class CookieJar
{
    private const int MaxPerDomain = 50, MaxTotal = 3000;

    private readonly object _lock = new object();
    private readonly List<WebCookie> _cookies = new List<WebCookie>();
    private readonly Func<DateTimeOffset> _now;

    public CookieJar(Func<DateTimeOffset> now = null) => _now = now ?? (() => DateTimeOffset.UtcNow);

    /// <summary>The cookies stored and not expired, for a settings page and the tests.</summary>
    public IReadOnlyList<WebCookie> Cookies
    {
        get
        {
            lock (_lock)
            {
                RemoveExpired(_now());
                return [.. _cookies];
            }
        }
    }

    /// <summary>
    /// Stores what a response's <c>Set-Cookie</c> header sets, for the request <paramref name="request"/> was to
    /// <paramref name="url"/> (a redirect's hop, say); whether it stored or removed a cookie. A header that sets
    /// nothing is ignored, as browsers ignore it.
    /// </summary>
    public bool Store(Uri url, string header, WebRequest request) => Store(url, header, request, http: true);

    /// <summary>
    /// Stores what a <c>document.cookie</c> assignment sets on a page at <paramref name="url"/> (§5.7 with a non-HTTP API):
    /// no <c>HttpOnly</c> cookie set, none replaced.
    /// </summary>
    public bool StoreFromScript(Uri url, string text) => Store(url, text, null, http: false);

    /// <summary>What <c>document.cookie</c> reads on a page at <paramref name="url"/>: the cookies sent to it, less <c>HttpOnly</c> ones; empty for none.</summary>
    public string ScriptCookies(Uri url) => HeaderFor(url, null, http: false) ?? "";

    /// <param name="request">The request whose response set it; null for a page's script, same-site with its document.</param>
    private bool Store(Uri url, string header, WebRequest request, bool http)
    {
        DateTimeOffset now = _now();
        if (SetCookie.Parse(header, now) is not { } set || set.HttpOnly && !http)
            return false;
        string host = url.IdnHost.ToLowerInvariant();
        bool secureOrigin = IsSecure(url);
        // §5.7 steps 5–6: Domain.
        string domain = host;
        bool hostOnly = true;
        if (set.Domain is { } attribute && attribute != host)
        {
            if (IsIp(host) || !DomainMatches(host, attribute) || !attribute.Contains('.'))
                return false;
            (domain, hostOnly) = (attribute, false);
        }
        else if (set.Domain != null)
            hostOnly = false;
        string path = set.Path ?? DefaultPath(url);
        // §5.7: a Secure cookie from an insecure origin, and the prefixes' rules.
        if (set.Secure && !secureOrigin)
            return false;
        if (set.Name.StartsWith("__Secure-", StringComparison.OrdinalIgnoreCase) && !set.Secure)
            return false;
        if (set.Name.StartsWith("__Host-", StringComparison.OrdinalIgnoreCase) && (!set.Secure || set.Domain != null || path != "/"))
            return false;
        // §5.7 step 16: SameSite=None needs Secure (§4.1.2.7); a SameSite cookie from a cross-site response is refused unless it navigates the top level.
        if (set.SameSite == SameSite.None && !set.Secure)
            return false;
        if (set.SameSite != SameSite.None && request != null && !IsSameSite(url, request) && !IsTopLevelNavigation(request))
            return false;
        lock (_lock)
        {
            RemoveExpired(now);
            int existing = _cookies.FindIndex(c => c.Name == set.Name && c.Domain == domain && c.HostOnly == hostOnly && c.Path == path);
            if (existing >= 0 && _cookies[existing].HttpOnly && !http)
                return false;
            // §5.7 step 19: an insecure origin cannot replace or shadow a Secure cookie of the same name and domain.
            if (!secureOrigin && _cookies.Exists(c => c.Secure && c.Name == set.Name && (DomainMatches(c.Domain, domain) || DomainMatches(domain, c.Domain)) && PathMatches(path, c.Path)))
                return false;
            DateTimeOffset created = existing >= 0 ? _cookies[existing].Created : now;
            if (existing >= 0)
                _cookies.RemoveAt(existing);
            if (set.Expires is { } expires && expires <= now)
                return existing >= 0;                       // an expiry in the past deletes it
            _cookies.Add(new WebCookie(set.Name, set.Value, domain, path)
            {
                HostOnly = hostOnly,
                Expires = set.Expires,
                Secure = set.Secure,
                HttpOnly = set.HttpOnly,
                SameSite = set.SameSite,
                Created = created,
                LastAccess = now,
            });
            Evict(domain);
            return true;
        }
    }

    /// <summary>The <c>Cookie</c> header for <paramref name="request"/> to <paramref name="url"/>; null when no cookie is sent.</summary>
    public string HeaderFor(Uri url, WebRequest request) => HeaderFor(url, request, http: true);

    private string HeaderFor(Uri url, WebRequest request, bool http)
    {
        DateTimeOffset now = _now();
        string host = url.IdnHost.ToLowerInvariant();
        bool secure = IsSecure(url), sameSite = request == null || IsSameSite(url, request), laxAllowed = sameSite || IsTopLevelNavigation(request) && IsSafe(request.Method);
        string path = url.AbsolutePath.Length > 0 ? url.AbsolutePath : "/";
        lock (_lock)
        {
            RemoveExpired(now);
            List<WebCookie> sent = null;
            foreach (WebCookie cookie in _cookies)
            {
                if (cookie.HostOnly ? cookie.Domain != host : !DomainMatches(host, cookie.Domain))
                    continue;
                if (!PathMatches(path, cookie.Path) || cookie.Secure && !secure || cookie.HttpOnly && !http)
                    continue;
                if (cookie.SameSite == SameSite.Strict && !sameSite || cookie.SameSite is SameSite.Lax or SameSite.Default && !laxAllowed)
                    continue;
                (sent ??= new List<WebCookie>()).Add(cookie);
            }
            if (sent == null)
                return null;
            var header = new StringBuilder();
            // §5.8.3 step 2: longer paths first, then the earlier made, then as stored (a stable order).
            foreach (WebCookie cookie in sent.OrderByDescending(c => c.Path.Length).ThenBy(c => c.Created))
            {
                cookie.LastAccess = now;
                if (header.Length > 0)
                    header.Append("; ");
                if (cookie.Name.Length > 0)
                    header.Append(cookie.Name).Append('=');
                header.Append(cookie.Value);
            }
            return header.ToString();
        }
    }

    /// <summary>Forgets every cookie (the settings' "clear browsing data").</summary>
    public void Clear()
    {
        lock (_lock)
            _cookies.Clear();
    }

    /// <summary>
    /// Whether the request is same-site (RFC 6265bis §5.2): its URL's site is the top-level document's, and the
    /// initiator's (a page's request; the user's own requests have none). A request with no top level is the top level.
    /// </summary>
    private static bool IsSameSite(Uri url, WebRequest request)
    {
        if (request.TopLevel != null && !Origin.SameSite(url, request.TopLevel))
            return false;
        return request.Initiator is not { } initiator || !initiator.IsOpaque && initiator.Site == Origin.Of(url).Site;
    }

    private static bool IsTopLevelNavigation(WebRequest request) => request.Destination == RequestDestination.Document;

    private static bool IsSafe(string method) => method is "GET" or "HEAD" or "OPTIONS" or "TRACE";

    private static bool IsSecure(Uri url) => url.Scheme is "https" or "wss";

    private static bool IsIp(string host) => IPAddress.TryParse(host.Trim('[', ']'), out _);

    /// <summary>§5.1.3: <paramref name="host"/> is <paramref name="domain"/> or a subdomain of it, and not an IP address.</summary>
    internal static bool DomainMatches(string host, string domain)
        => host == domain || host.Length > domain.Length && host.EndsWith(domain, StringComparison.Ordinal) && host[^(domain.Length + 1)] == '.' && !IsIp(host);

    /// <summary>§5.1.4: the request path is the cookie path or below it.</summary>
    internal static bool PathMatches(string requestPath, string cookiePath)
        => requestPath == cookiePath
            || requestPath.StartsWith(cookiePath, StringComparison.Ordinal) && (cookiePath.EndsWith('/') || requestPath[cookiePath.Length] == '/');

    /// <summary>§5.1.4: the directory of the request's path.</summary>
    internal static string DefaultPath(Uri url)
    {
        string path = url.AbsolutePath;
        if (path.Length == 0 || path[0] != '/')
            return "/";
        int last = path.LastIndexOf('/');
        return last == 0 ? "/" : path[..last];
    }

    private void RemoveExpired(DateTimeOffset now) => _cookies.RemoveAll(c => c.Expires is { } expires && expires <= now);

    /// <summary>§5.7 step 22: past the limits, the least recently used go first.</summary>
    private void Evict(string domain)
    {
        int count = 0;
        foreach (WebCookie cookie in _cookies)
        {
            if (cookie.Domain == domain)
                count++;
        }
        while (count-- > MaxPerDomain)
            _cookies.Remove(_cookies.Where(c => c.Domain == domain).MinBy(c => c.LastAccess));
        while (_cookies.Count > MaxTotal)
            _cookies.Remove(_cookies.MinBy(c => c.LastAccess));
    }
}
