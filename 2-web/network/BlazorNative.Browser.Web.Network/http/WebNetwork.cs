using BlazorNative.Browser.Web.Url;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace BlazorNative.Browser.Web.Network;

/// <summary>
/// The browser's network layer (Browser-Plan §3.8, §4.4, NET1): every fetch of a page, a resource or (from WP4) a
/// script's request goes through it. <c>http:</c> and <c>https:</c> over one <see cref="HttpClient"/> whose
/// <see cref="SocketsHttpHandler"/> pools up to <see cref="NetworkOptions.MaxConnectionsPerOrigin"/> connections per
/// origin; redirects followed here, each hop's cookies stored and the chain reported; the <see cref="CookieJar"/>; the
/// <see cref="HttpCache"/>; bodies streamed as they arrive. <c>file:</c> and <c>data:</c> too.
/// </summary>
/// <remarks>
/// HTTP/1.1 only: HTTP/2 through ALPN is NET2. gzip and deflate always, Brotli where the runtime has it (os.net has not
/// yet, Browser-Plan §4.3 item 4). Thread-safe; one per profile.
/// </remarks>
public sealed class WebNetwork : IDisposable
{
    private readonly HttpClient _http;
    private readonly NetworkOptions _options;
    private long _requests;

    public WebNetwork(NetworkOptions options = null)
    {
        _options = options ?? new NetworkOptions();
        var handler = new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | (BrotliWorks ? DecompressionMethods.Brotli : 0),
            MaxConnectionsPerServer = _options.MaxConnectionsPerOrigin,
            ConnectTimeout = _options.ConnectTimeout,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(90),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        };
        if (_options.TrustedRoots is { } roots)
        {
            var policy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
            policy.CustomTrustStore.AddRange(roots);
            handler.SslOptions = new SslClientAuthenticationOptions { CertificateChainPolicy = policy };
        }
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public CookieJar Cookies => _options.Cookies;

    public HttpCache Cache => _options.Cache;

    /// <summary>Requests sent to servers, redirects and revalidations each counted; what the cache saved shows against it.</summary>
    public long RequestsSent => Interlocked.Read(ref _requests);

    /// <summary>Whether the runtime decodes Brotli: probed once, since os.net's has no Brotli yet and fails at its first use.</summary>
    public static bool BrotliWorks { get; } = ProbeBrotli();

    private static bool ProbeBrotli()
    {
        try
        {
            Span<byte> compressed = stackalloc byte[64], plain = stackalloc byte[8];
            return BrotliEncoder.TryCompress("brotli"u8, compressed, out int size) && BrotliDecoder.TryDecompress(compressed[..size], plain, out int length) && length == 6;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or TypeInitializationException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// The response to <paramref name="request"/>; <see cref="NetworkException"/> when there is none. An HTTP error status
    /// is a response. The caller disposes it.
    /// </summary>
    public Task<WebResponse> FetchAsync(WebRequest request, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Url.Scheme switch
        {
            "http" or "https" => FetchHttpAsync(request, cancellation),
            "file" => Task.FromResult(LocalResources.File(request.Url)),
            "data" => Task.FromResult(LocalResources.Data(request.Url)),
            _ => throw new NetworkException($"The scheme '{request.Url.Scheme}:' is not supported."),
        };
    }

    /// <summary>One hop's outcome: a response, or a redirect to follow with the request it makes.</summary>
    private readonly record struct Hop(WebResponse Response, WebRequest Next);

    private async Task<WebResponse> FetchHttpAsync(WebRequest request, CancellationToken cancellation)
    {
        var redirects = new List<Uri>();
        WebRequest hop = request;
        while (true)
        {
            Hop outcome = await HopAsync(hop, cancellation).ConfigureAwait(false);
            if (outcome.Response is { } response)
            {
                return redirects.Count == 0 ? response
                    : new WebResponse(response.Url, response.Status, response.Reason, response.Headers, response.Body) { Redirects = redirects, Cache = response.Cache };
            }
            if (redirects.Count >= _options.MaxRedirects)
                throw new NetworkException($"{request.Url.Host}: more than {_options.MaxRedirects} redirects.");
            redirects.Add(hop.Url);
            hop = outcome.Next;
        }
    }

    private async Task<Hop> HopAsync(WebRequest request, CancellationToken cancellation)
    {
        Uri url = request.Url;
        List<KeyValuePair<string, string>> headers = RequestHeaders(request);
        HttpCache cache = _options.Cache;
        CacheEntry stored = null;
        bool readsCache = request.Method == "GET" && request.Cache is not (CacheMode.NoStore or CacheMode.Reload);
        if (readsCache && (stored = cache.Find(url, headers)) != null)
        {
            if (request.Cache == CacheMode.ForceCache || request.Cache == CacheMode.Default && stored.IsFresh(cache.Now))
                return Serve(request, stored, revalidated: false);
            if (!stored.HasValidator)
                stored = null;
        }
        if (readsCache)
            cache.CountMiss();

        using var message = new HttpRequestMessage(new HttpMethod(request.Method), url) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
        if (request.Body is { } body)
        {
            message.Content = new ByteArrayContent(body.Content);
            if (body.MediaType != null)
                message.Content.Headers.TryAddWithoutValidation("Content-Type", body.MediaType);
        }
        // .NET refuses content headers (Content-Encoding, Content-Language, …) on the message: they go on its content,
        // and without a body there is none to carry them.
        foreach ((string name, string value) in headers)
            if (!message.Headers.TryAddWithoutValidation(name, value) && message.Content != null)
                message.Content.Headers.TryAddWithoutValidation(name, value);
        if (_options.Cookies.HeaderFor(url, request) is { } cookies)
            message.Headers.TryAddWithoutValidation("Cookie", cookies);
        if (Referer(request) is { } referer)
            message.Headers.TryAddWithoutValidation("Referer", referer);
        if (request.Method is not ("GET" or "HEAD") && request.Initiator is { } initiator)
            message.Headers.TryAddWithoutValidation("Origin", initiator.ToString());
        if (stored?.ETag is { } etag)
            message.Headers.TryAddWithoutValidation("If-None-Match", etag);
        if (stored?.LastModified is { } modified)
            message.Headers.TryAddWithoutValidation("If-Modified-Since", modified);

        DateTimeOffset requested = cache.Now;
        HttpResponseMessage response = await SendAsync(message, cancellation).ConfigureAwait(false);
        DateTimeOffset received = cache.Now;
        try
        {
            if (response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string> setCookies))
            {
                foreach (string setCookie in setCookies)
                    _options.Cookies.Store(url, setCookie, request);
            }
            List<KeyValuePair<string, string>> responseHeaders = HeadersOf(response);
            int status = (int)response.StatusCode;
            if (status == 304 && stored != null)
            {
                cache.Refresh(stored, responseHeaders, requested, received);
                response.Dispose();
                return Serve(request, stored, revalidated: true);
            }
            if (request.Method is not ("GET" or "HEAD" or "OPTIONS" or "TRACE") && status < 400)
                cache.Invalidate(url, responseHeaders);
            if (status is 301 or 302 or 303 or 307 or 308 && CacheEntry.HeaderOf(responseHeaders, "Location") is { } location && Resolve(url, location) is { } target)
            {
                response.Dispose();
                return new Hop(null, Redirect(request, status, target));
            }
            Stream content = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            bool storing = request.Cache != CacheMode.NoStore && HttpCache.Storable(request.Method, status, responseHeaders, default);
            if (storing)
            {
                content = new CachingStream(content, cache.MaxEntryBytes,
                    bytes => cache.Store(url, headers, status, response.ReasonPhrase, responseHeaders, bytes, requested, received));
            }
            var result = new WebResponse(url, status, response.ReasonPhrase, responseHeaders, new OwningStream(content, response))
            {
                Cache = storing ? CacheOutcome.Stored : CacheOutcome.Network,
            };
            return new Hop(result, null);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellation)
    {
        Interlocked.Increment(ref _requests);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(_options.ResponseTimeout);
        try
        {
            return await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new NetworkException($"{message.RequestUri!.Host}: {Describe(e)}", e);
        }
        catch (OperationCanceledException e) when (!cancellation.IsCancellationRequested)
        {
            throw new NetworkException($"{message.RequestUri!.Host} did not answer in {_options.ResponseTimeout.TotalSeconds:F0} s.", e);
        }
    }

    /// <summary>The innermost cause too: a TLS failure's says why the certificate was refused.</summary>
    private static string Describe(HttpRequestException e)
        => e.InnerException is { } inner && inner.Message != e.Message ? $"{e.Message} ({inner.InnerException?.Message ?? inner.Message})" : e.Message;

    /// <summary>A redirect's <c>Location</c> parsed against the response's URL by the URL Standard's parser (Fetch §4.4).</summary>
    private static Uri Resolve(Uri url, string location) => WebUrl.Parse(location, WebUrl.Parse(url.AbsoluteUri))?.ToUri();

    /// <summary>The cached response for <paramref name="request"/>, counted.</summary>
    private Hop Serve(WebRequest request, CacheEntry entry, bool revalidated)
    {
        _options.Cache.CountHit(entry, revalidated);
        if (entry.Status is 301 or 302 or 303 or 307 or 308 && CacheEntry.HeaderOf(entry.Headers, "Location") is { } location && Resolve(entry.Url, location) is { } next)
            return new Hop(null, Redirect(request, entry.Status, next));
        return new Hop(new WebResponse(request.Url, entry.Status, entry.Reason, entry.Headers, new MemoryStream(entry.Body, writable: false))
        {
            Cache = revalidated ? CacheOutcome.Revalidated : CacheOutcome.Hit,
        }, null);
    }

    /// <summary>The next hop (Fetch §4.4): 303 makes a GET (but of a HEAD), 301 and 302 make a POST a GET, the body dropped with it; the fragment kept when the new URL has none.</summary>
    private static WebRequest Redirect(WebRequest request, int status, Uri next)
    {
        if (next.Fragment.Length == 0 && request.Url.Fragment.Length > 0)
            next = new UriBuilder(next) { Fragment = request.Url.Fragment[1..] }.Uri;
        bool toGet = status == 303 && request.Method != "HEAD" || status is 301 or 302 && request.Method == "POST";
        WebRequest hop = request with { Url = next };
        return toGet ? hop with { Method = "GET", Body = null } : hop;
    }

    private List<KeyValuePair<string, string>> RequestHeaders(WebRequest request)
    {
        var headers = new List<KeyValuePair<string, string>>
        {
            new("User-Agent", _options.UserAgent),
            new("Accept", AcceptFor(request.Destination)),
            new("Accept-Language", _options.AcceptLanguage),
        };
        foreach (KeyValuePair<string, string> header in request.Headers)
        {
            headers.RemoveAll(h => string.Equals(h.Key, header.Key, StringComparison.OrdinalIgnoreCase));
            headers.Add(header);
        }
        if (request.Cache is CacheMode.NoCache or CacheMode.Reload)
            headers.Add(new("Cache-Control", request.Cache == CacheMode.Reload ? "no-cache" : "max-age=0"));
        return headers;
    }

    /// <summary>Fetch §5.1's <c>Accept</c> by destination; images limited to what the engine decodes first.</summary>
    private static string AcceptFor(RequestDestination destination) => destination switch
    {
        RequestDestination.Document or RequestDestination.Frame => "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8",
        RequestDestination.Style => "text/css,*/*;q=0.1",
        RequestDestination.Image => "image/png,image/svg+xml,image/*;q=0.8,*/*;q=0.5",
        _ => "*/*",
    };

    /// <summary>
    /// The <c>Referer</c> by the default policy, <c>strict-origin-when-cross-origin</c> (Referrer Policy §3): the whole URL
    /// to the same origin, the origin alone to another, nothing from <c>https</c> to <c>http</c>; never a fragment or
    /// credentials.
    /// </summary>
    internal static string Referer(WebRequest request)
    {
        if (request.Referrer is not { Scheme: "http" or "https" } from)
            return null;
        if (from.Scheme == "https" && request.Url.Scheme == "http")
            return null;
        return Origin.Of(from).Equals(Origin.Of(request.Url))
            ? new UriBuilder(from) { Fragment = "", UserName = "", Password = "" }.Uri.AbsoluteUri
            : Origin.Of(from) + "/";
    }

    private static List<KeyValuePair<string, string>> HeadersOf(HttpResponseMessage response)
    {
        var headers = new List<KeyValuePair<string, string>>();
        foreach (KeyValuePair<string, IEnumerable<string>> header in response.Headers)
        {
            if (!header.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase))
                headers.Add(new(header.Key, string.Join(", ", header.Value)));
        }
        foreach (KeyValuePair<string, IEnumerable<string>> header in response.Content.Headers)
            headers.Add(new(header.Key, string.Join(", ", header.Value)));
        return headers;
    }

    public void Dispose() => _http.Dispose();
}
