namespace BlazorNative.Browser.App.Model;

/// <summary>
/// Fetches what a URL names: a page or one of its resources. The browser's one door to the network and the file system.
/// </summary>
/// <remarks>
/// BR0's <see cref="SimplePageLoader"/> is temporary: Browser-Plan NET1's network layer (cookies, the cache, redirects
/// reported, streaming, priorities) replaces it behind this interface (Tech-Debt N1).
/// </remarks>
public interface IPageLoader
{
    /// <summary>The whole response; <see cref="PageLoadException"/> when there is none (no such file, no connection, a scheme not served).</summary>
    Task<PageResponse> LoadAsync(Uri url, CancellationToken cancellation = default);
}

/// <summary>A response: where it came from after redirects, its HTTP status (200 for a file), its media type and charset, its bytes.</summary>
public sealed record PageResponse(Uri Url, int Status, string MediaType, string Charset, byte[] Body)
{
    public bool IsSuccess => Status is >= 200 and < 300;
}

/// <summary>A URL that gave no response at all; its message is shown on the error page.</summary>
public sealed class PageLoadException(string message, Exception inner = null) : Exception(message, inner);
