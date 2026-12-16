using System.Collections.Concurrent;
using BlazorNative.Browser.Web.Network;
using BlazorNative.Images;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// One page's resources as the engine's asynchronous port (Blazor Native's Web-Pages-Plan WE1, Browser-Requirements WR11):
/// URLs resolved against the page's (<see cref="Locate"/>), fetched through the network layer as the page's requests
/// (its origin the initiator, its URL the referrer and the top level), each response's final URL and media type given
/// to the engine with its bytes. The engine's <see cref="BlazorNative.FetchedResources"/> keeps them per document.
/// </summary>
/// <remarks>
/// <see cref="Load"/>, synchronous, is for the mirror's guest side (a desktop tab), which reads on the browser's UI
/// thread: there the page's sheets and images are fetched beforehand (<see cref="PrefetchAsync"/>) and anything else
/// blocks for its request (Blazor Native's Tech-Debt S131). Thread-safe. <see cref="Cancel"/> ends what is on its way
/// when the page goes.
/// </remarks>
public sealed class PageResources(WebNetwork network, Uri page) : IResourcePort
{
    private readonly ConcurrentDictionary<string, Task<byte[]>> _fetched = new ConcurrentDictionary<string, Task<byte[]>>(StringComparer.Ordinal);
    private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
    private int _requests;

    /// <summary>The page the resources are for.</summary>
    public Uri Page => page;

    public bool Asynchronous => true;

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

    /// <summary>How many requests the page made through this port (each location once on the synchronous path).</summary>
    public int Requests => Volatile.Read(ref _requests);

    /// <summary>The page's image requests when its scripts run, which its img elements share (Tech-Debt W29); null otherwise.</summary>
    public PageImages Images { get; set; }

    public async Task<ResourceResponse> FetchAsync(string url, string documentLocation, ResourceDestination destination, CancellationToken cancellation)
    {
        string location = Locate(url, documentLocation);
        if (!Uri.TryCreate(location, UriKind.Absolute, out Uri absolute))
            throw new IOException($"'{location}' is not a URL.");
        Interlocked.Increment(ref _requests);
        if (destination == ResourceDestination.Image && Images is { } images && absolute.Scheme is "http" or "https")
        {
            ImageResponse image = await images.FetchAsync(absolute).WaitAsync(cancellation).ConfigureAwait(false);
            if (!image.IsSuccess)
                throw new IOException($"{location}: HTTP {image.Status}");
            return new ResourceResponse(image.Url.AbsoluteUri, image.Body) { Status = image.Status, ContentType = image.MediaType, Charset = image.Charset };
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _cancel.Token);
        var request = new WebRequest(absolute)
        {
            Destination = destination switch
            {
                ResourceDestination.Style => RequestDestination.Style,
                ResourceDestination.Font => RequestDestination.Font,
                ResourceDestination.Image => RequestDestination.Image,
                ResourceDestination.Frame => RequestDestination.Frame,
                _ => RequestDestination.Document,
            },
            Initiator = Origin.Of(page),
            Referrer = page,
            TopLevel = page,
        };
        try
        {
            using WebResponse response = await network.FetchAsync(request, linked.Token).ConfigureAwait(false);
            if (!response.IsSuccess)
                throw new IOException($"{location}: HTTP {response.Status}");
            byte[] body = await response.ReadAllAsync(linked.Token).ConfigureAwait(false);
            return new ResourceResponse(response.Url.AbsoluteUri, body) { Status = response.Status, ContentType = response.MediaType, Charset = response.Charset };
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            throw new IOException($"{location}: the page is gone");
        }
    }

    public byte[] Load(string url, string documentLocation)
    {
        Task<byte[]> fetch = Fetch(Locate(url, documentLocation));
        try
        {
            return fetch.GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is not IOException)
        {
            throw new IOException($"{Locate(url, documentLocation)}: {e.Message}", e);
        }
    }

    // Off the caller's context: Load blocks on it, perhaps on the UI thread, whose dispatcher must not be needed to finish it.
    private Task<byte[]> Fetch(string location)
        => _fetched.GetOrAdd(location, at => Task.Run(async () => (await FetchAsync(at, null, ResourceDestination.Image, default).ConfigureAwait(false)).Body));

    /// <summary>Fetches <paramref name="url"/> (relative to <paramref name="documentLocation"/>) for <see cref="Load"/> ahead of its use; failures are left for it to report.</summary>
    public async Task PrefetchAsync(string url, string documentLocation)
    {
        try
        {
            await Fetch(Locate(url, documentLocation)).ConfigureAwait(false);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>The absolute URLs <see cref="Load"/> was asked for.</summary>
    public IEnumerable<string> Locations => _fetched.Keys;

    /// <summary>Ends the fetches still on their way: the page is no longer shown.</summary>
    public void Cancel()
    {
        _cancel.Cancel();
        Images?.Cancel();
    }
}
