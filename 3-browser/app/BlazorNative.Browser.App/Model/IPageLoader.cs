using BlazorNative.Browser.Web.Network;

namespace BlazorNative.Browser.App.Model;

/// <summary>Why a page is loaded: what the HTTP cache may give for it.</summary>
public enum PageLoad
{
    /// <summary>A new navigation: a fresh stored response serves, a stale one is revalidated.</summary>
    Navigate,

    /// <summary>Reload: a stored response is revalidated first.</summary>
    Reload,

    /// <summary>Back: what was shown is shown again from the cache however stale, the network only when it has none.</summary>
    History,
}

/// <summary>A page to load: its URL, why, and the page it was reached from (a link's), for the <c>Referer</c>.</summary>
public sealed record PageRequest(Uri Url, PageLoad Load = PageLoad.Navigate, Uri Referrer = null);

/// <summary>
/// Fetches what a URL names as a page: the browser's door to the network and the file system for the documents it
/// navigates to (a page's own resources come through the content area's port).
/// </summary>
public interface IPageLoader
{
    /// <summary>The whole response; <see cref="PageLoadException"/> when there is none (no such file, no connection, a scheme not served).</summary>
    Task<PageResponse> LoadAsync(PageRequest request, CancellationToken cancellation = default);

    Task<PageResponse> LoadAsync(Uri url, CancellationToken cancellation = default) => LoadAsync(new PageRequest(url), cancellation);
}

/// <summary>
/// A response: where it came from after redirects (<see cref="Redirects"/>, the URLs before, in order), its HTTP status
/// (200 for a file), its media type and charset, its bytes, and whether the HTTP cache gave it.
/// </summary>
public sealed record PageResponse(Uri Url, int Status, string MediaType, string Charset, byte[] Body)
{
    public bool IsSuccess => Status is >= 200 and < 300;

    public IReadOnlyList<Uri> Redirects { get; init; } = [];

    public CacheOutcome Cache { get; init; }
}

/// <summary>A URL that gave no response at all; its message is shown on the error page.</summary>
public sealed class PageLoadException(string message, Exception inner = null) : Exception(message, inner);
