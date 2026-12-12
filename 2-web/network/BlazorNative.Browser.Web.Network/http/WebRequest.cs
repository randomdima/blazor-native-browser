namespace BlazorNative.Browser.Web.Network;

/// <summary>What a request is for (the Fetch standard's destination): its <c>Accept</c> header and, from NET2, its priority.</summary>
public enum RequestDestination
{
    Document,
    Frame,
    Style,
    Script,
    Image,
    Font,

    /// <summary>A script's <c>fetch</c> or <c>XMLHttpRequest</c> (WP4).</summary>
    Fetch,
}

/// <summary>How a request uses the HTTP cache (the Fetch standard's cache modes).</summary>
public enum CacheMode
{
    /// <summary>A fresh stored response is used, a stale one revalidated, a new one stored.</summary>
    Default,

    /// <summary>Neither read nor written.</summary>
    NoStore,

    /// <summary>Not read; the response stored.</summary>
    Reload,

    /// <summary>A stored response is always revalidated first (a reload).</summary>
    NoCache,

    /// <summary>A stored response is used however stale (history navigation); the network only when there is none.</summary>
    ForceCache,
}

/// <summary>
/// A request: what to fetch, how, and on whose behalf. <see cref="Initiator"/> and <see cref="TopLevelSite"/> are kept on
/// every request (CLAUDE.md: origins tracked from the start); today they decide cookies' <c>SameSite</c> and the
/// <c>Referer</c>, and nothing checks them otherwise (security deferred, Browser-Plan §5).
/// </summary>
public sealed record WebRequest(Uri Url)
{
    public string Method { get; init; } = "GET";

    public RequestDestination Destination { get; init; } = RequestDestination.Document;

    public CacheMode Cache { get; init; } = CacheMode.Default;

    /// <summary>The origin of the document that made the request; null for one the user made (the address bar, a bookmark).</summary>
    public Origin Initiator { get; init; }

    /// <summary>The URL of the document whose request this is, sent as <c>Referer</c> by the default policy; null for none.</summary>
    public Uri Referrer { get; init; }

    /// <summary>
    /// The URL of the top-level document the request is made for (for a navigation of the top level, <see cref="Url"/>
    /// itself): a request whose site differs is cross-site, which <c>SameSite</c> cookies are kept from.
    /// </summary>
    public Uri TopLevel { get; init; }

    /// <summary>The body and its media type, for <c>POST</c> and the like; null for none.</summary>
    public (byte[] Content, string MediaType)? Body { get; init; }

    /// <summary>Headers of the request's own, beside those the network layer sets (<c>Cookie</c>, <c>Accept</c>, <c>User-Agent</c>).</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];
}
