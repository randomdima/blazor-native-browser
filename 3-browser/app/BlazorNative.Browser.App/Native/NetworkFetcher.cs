using BlazorNative.Browser.Web.Dom;
using BlazorNative.Browser.Web.Network;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// The pages' <c>fetch</c>, <c>XMLHttpRequest</c>, the images their img elements load and their frames' documents through the network layer
/// (Browser-Plan WP4a): its cookies, cache and redirects, the request's origin kept. The request and credentials modes are
/// passed on but not enforced (CORS is deferred with the rest of security); the redirect mode is always "follow".
/// </summary>
public sealed class NetworkFetcher(WebNetwork network) : IFetcher
{
    /// <summary>The page's image requests, shared with the engine's port (Tech-Debt W29); null for a fetcher of no one page.</summary>
    public PageImages Images { get; init; }

    public async Task<FetchResponse> FetchAsync(FetchRequest request, CancellationToken cancellation)
    {
        if (Images != null && request.Destination == "image" && request.Method == "GET")
        {
            ImageResponse image = await Images.FetchAsync(request.Url).WaitAsync(cancellation).ConfigureAwait(false);
            return new FetchResponse(image.Url, image.Status, image.Reason, image.Headers, image.Body) { Redirected = image.Redirected };
        }
        string type = request.Headers.FirstOrDefault(h => h.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase)).Value;
        var web = new WebRequest(request.Url)
        {
            Method = request.Method,
            Destination = request.Destination switch { "image" => RequestDestination.Image, "iframe" => RequestDestination.Frame, _ => RequestDestination.Fetch },
            Cache = request.Cache switch
            {
                "no-store" => CacheMode.NoStore,
                "reload" => CacheMode.Reload,
                "no-cache" => CacheMode.NoCache,
                "force-cache" or "only-if-cached" => CacheMode.ForceCache,
                _ => CacheMode.Default,
            },
            Initiator = request.Client is { } client ? Origin.Of(client) : null,
            Referrer = request.Client,
            TopLevel = request.Client,
            Body = request.Body is { } body ? (body, type ?? "text/plain;charset=UTF-8") : null,
            Headers = [.. request.Headers.Where(h => !h.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase))],
        };
        using WebResponse response = await network.FetchAsync(web, cancellation).ConfigureAwait(false);
        byte[] content = await response.ReadAllAsync(cancellation).ConfigureAwait(false);
        return new FetchResponse(response.Url, response.Status, response.Reason ?? "", response.Headers, content) { Redirected = response.Redirects.Count > 0 };
    }

    public string ScriptCookies(Uri url) => network.Cookies.ScriptCookies(url);

    public void StoreScriptCookie(Uri url, string text) => network.Cookies.StoreFromScript(url, text);
}
