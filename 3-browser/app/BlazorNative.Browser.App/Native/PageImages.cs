using System.Collections.Concurrent;
using BlazorNative.Browser.Web.Network;

namespace BlazorNative.Browser.App.Native;

/// <summary>An image's response as both of a page's readers take it: the engine's port and the bindings' img elements.</summary>
public sealed record ImageResponse(Uri Url, int Status, string Reason, IReadOnlyList<KeyValuePair<string, string>> Headers, string MediaType, string Charset, byte[] Body, bool Redirected)
{
    public bool IsSuccess => Status is >= 200 and < 300;
}

/// <summary>
/// One page's image requests, one per URL whoever asks first (Tech-Debt W29): the engine through <see cref="PageResources"/>
/// to draw an image, the bindings through <see cref="NetworkFetcher"/> for its img element's <c>load</c>, natural size and
/// <c>decode()</c>. The bytes stay as long as the page, which both readers keep anyway. Thread-safe.
/// </summary>
public sealed class PageImages(WebNetwork network, Uri page)
{
    private readonly ConcurrentDictionary<string, Task<ImageResponse>> _fetches = new ConcurrentDictionary<string, Task<ImageResponse>>(StringComparer.Ordinal);
    private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
    private int _requests;

    /// <summary>The requests that went to the network: one per URL.</summary>
    public int Requests => Volatile.Read(ref _requests);

    /// <summary>The image at <paramref name="url"/>: the request already made for it, else a new one as the page's.</summary>
    public Task<ImageResponse> FetchAsync(Uri url) => _fetches.GetOrAdd(url.AbsoluteUri, _ => Task.Run(() => FetchNowAsync(url)));

    private async Task<ImageResponse> FetchNowAsync(Uri url)
    {
        Interlocked.Increment(ref _requests);
        var request = new WebRequest(url) { Destination = RequestDestination.Image, Initiator = Origin.Of(page), Referrer = page, TopLevel = page };
        using WebResponse response = await network.FetchAsync(request, _cancel.Token).ConfigureAwait(false);
        byte[] body = await response.ReadAllAsync(_cancel.Token).ConfigureAwait(false);
        return new ImageResponse(response.Url, response.Status, response.Reason ?? "", response.Headers, response.MediaType, response.Charset, body, response.Redirects.Count > 0);
    }

    /// <summary>Ends the requests still on their way: the page is gone.</summary>
    public void Cancel() => _cancel.Cancel();
}
