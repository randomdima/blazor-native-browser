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
/// <c>decode()</c>. Thread-safe.
/// </summary>
/// <remarks>The images asked for last stay, up to <paramref name="capacityBytes"/>: a page scrolled for long would keep
/// every image it ever showed. One dropped is asked of the network layer again, whose cache usually has it.</remarks>
public sealed class PageImages(WebNetwork network, Uri page, long capacityBytes = PageImages.DefaultCapacityBytes)
{
    /// <summary>Several times what the reference pages' images come to (Memory-Plan ME16).</summary>
    public const long DefaultCapacityBytes = 16L << 20;

    private sealed class Entry
    {
        public Task<ImageResponse> Fetch;
        public long Used;

        /// <summary>Zero while the request is on its way, and for one that failed.</summary>
        public long Bytes;
    }

    private readonly Lock _gate = new Lock();
    private readonly Dictionary<string, Entry> _images = new Dictionary<string, Entry>(StringComparer.Ordinal);
    private long _bytes, _clock;
    private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
    private int _requests;

    /// <summary>The requests that went to the network: one per URL.</summary>
    public int Requests => Volatile.Read(ref _requests);

    /// <summary>The image at <paramref name="url"/>: the request already made for it, else a new one as the page's.</summary>
    public Task<ImageResponse> FetchAsync(Uri url)
    {
        string key = url.AbsoluteUri;
        lock (_gate)
        {
            if (!_images.TryGetValue(key, out Entry entry))
            {
                _images[key] = entry = new Entry();
                entry.Fetch = Task.Run(() => FetchNowAsync(url, entry));
            }
            entry.Used = ++_clock;
            return entry.Fetch;
        }
    }

    /// <summary>Counts an image that arrived, and drops the ones asked for longest ago past the capacity, never the last.</summary>
    private void Arrived(Entry arrived, int bytes)
    {
        lock (_gate)
        {
            arrived.Bytes = bytes;
            _bytes += bytes;
            while (_bytes > capacityBytes)
            {
                string oldest = _images.Where(i => i.Value.Bytes > 0 && i.Value != arrived).OrderBy(i => i.Value.Used).Select(i => i.Key).FirstOrDefault();
                if (oldest == null)
                    break;
                _images.Remove(oldest, out Entry dropped);
                _bytes -= dropped.Bytes;
            }
        }
    }

    private async Task<ImageResponse> FetchNowAsync(Uri url, Entry entry)
    {
        Interlocked.Increment(ref _requests);
        var request = new WebRequest(url) { Destination = RequestDestination.Image, Initiator = Origin.Of(page), Referrer = page, TopLevel = page };
        using WebResponse response = await network.FetchAsync(request, _cancel.Token).ConfigureAwait(false);
        byte[] body = await response.ReadAllAsync(_cancel.Token).ConfigureAwait(false);
        Arrived(entry, body.Length);
        return new ImageResponse(response.Url, response.Status, response.Reason ?? "", response.Headers, response.MediaType, response.Charset, body, response.Redirects.Count > 0);
    }

    /// <summary>Ends the requests still on their way: the page is gone.</summary>
    public void Cancel() => _cancel.Cancel();
}
