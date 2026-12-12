using System.Collections.Concurrent;
using BlazorNative.Browser.App.Model;
using BlazorNative.Images;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// The engine's resource port for one page: URLs resolved against the page's (<see cref="Locate"/>), bytes from what was
/// fetched before the page was shown (<see cref="PrefetchAsync"/>), else fetched through the loader there and then.
/// </summary>
/// <remarks>
/// The engine's port is synchronous (Blazor Native's Browser-Requirements WR11), so a resource not fetched beforehand (a
/// background image, a font, an image a later change adds) blocks the thread that asks for it, the UI thread at worst, for
/// one request (Tech-Debt B1). Thread-safe: the engine decodes images on worker threads.
/// </remarks>
public sealed class PageResources(IPageLoader loader) : IResourcePort
{
    private readonly ConcurrentDictionary<string, Task<byte[]>> _fetched = new ConcurrentDictionary<string, Task<byte[]>>(StringComparer.Ordinal);

    /// <summary>The absolute URL <paramref name="url"/> names, relative to <paramref name="documentLocation"/> (an absolute URL itself).</summary>
    public string Locate(string url, string documentLocation)
    {
        // Only a URL that names its scheme is absolute: Uri takes "/style.css" for a file path on Unix.
        if (HasScheme(url) && Uri.TryCreate(url, UriKind.Absolute, out Uri absolute))
            return absolute.AbsoluteUri;
        if (documentLocation != null && Uri.TryCreate(documentLocation, UriKind.Absolute, out Uri baseUrl) && Uri.TryCreate(baseUrl, url, out Uri resolved))
            return resolved.AbsoluteUri;
        return url;
    }

    private static bool HasScheme(string url)
    {
        int colon = url.IndexOf(':');
        return colon > 1 && char.IsAsciiLetter(url[0]) && url.AsSpan(0, colon).IndexOfAnyExcept(Scheme) < 0;
    }

    private static readonly System.Buffers.SearchValues<char> Scheme = System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+.-");

    public byte[] Load(string url, string documentLocation)
    {
        string location = Locate(url, documentLocation);
        try
        {
            return Fetch(location).GetAwaiter().GetResult();
        }
        catch (PageLoadException e)
        {
            throw new IOException(e.Message, e);
        }
    }

    /// <summary>Fetches <paramref name="url"/> (relative to <paramref name="documentLocation"/>) ahead of its use; failures are left for <see cref="Load"/> to report.</summary>
    public async Task PrefetchAsync(string url, string documentLocation)
    {
        try
        {
            await Fetch(Locate(url, documentLocation));
        }
        catch (PageLoadException)
        {
        }
        catch (IOException)
        {
        }
    }

    /// <summary>How many resources were asked for, prefetched or not.</summary>
    public int Count => _fetched.Count;

    /// <summary>The absolute URLs asked for.</summary>
    public IEnumerable<string> Locations => _fetched.Keys;

    // Off the caller's context: Load blocks on it, perhaps on the UI thread, whose dispatcher must not be needed to finish it.
    private Task<byte[]> Fetch(string location) => _fetched.GetOrAdd(location, at => Task.Run(() => FetchAsync(at)));

    private async Task<byte[]> FetchAsync(string location)
    {
        if (!Uri.TryCreate(location, UriKind.Absolute, out Uri url))
            throw new PageLoadException($"'{location}' is not a URL.");
        PageResponse response = await loader.LoadAsync(url);
        if (!response.IsSuccess)
            throw new PageLoadException($"{location}: HTTP {response.Status}");
        return response.Body;
    }
}
