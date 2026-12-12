using BlazorNative.Browser.Web.Network;

namespace BlazorNative.Browser.App.Model;

/// <summary>
/// The browser's loader (Browser-Plan NET1): <c>http:</c>, <c>https:</c>, <c>file:</c> and <c>data:</c> through the
/// network layer (its cookies, cache and redirects), <c>about:</c> from the browser's built-in pages.
/// </summary>
/// <remarks>
/// The body is read whole before it is parsed: Blazor Native's strict parser takes whole text, and streaming into a
/// parser waits for its spec parser's incremental input (Browser-Requirements WR1, WR2; Tech-Debt N4).
/// </remarks>
public sealed class NetworkPageLoader(WebNetwork network) : IPageLoader
{
    public WebNetwork Network => network;

    public async Task<PageResponse> LoadAsync(PageRequest request, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Uri url = request.Url;
        if (url.Scheme == "about")
            return BuiltIn(url);
        var web = new WebRequest(url)
        {
            Destination = RequestDestination.Document,
            Cache = request.Load switch { PageLoad.Reload => CacheMode.NoCache, PageLoad.History => CacheMode.ForceCache, _ => CacheMode.Default },
            Referrer = request.Referrer,
            Initiator = request.Referrer is { } from ? Origin.Of(from) : null,
            TopLevel = url,
        };
        try
        {
            using WebResponse response = await network.FetchAsync(web, cancellation).ConfigureAwait(false);
            byte[] body = await response.ReadAllAsync(cancellation).ConfigureAwait(false);
            return new PageResponse(response.Url, response.Status, response.MediaType, response.Charset, body)
            {
                Redirects = response.Redirects,
                Cache = response.Cache,
            };
        }
        catch (NetworkException e)
        {
            throw new PageLoadException(e.Message, e);
        }
        catch (IOException e) when (!cancellation.IsCancellationRequested)
        {
            throw new PageLoadException($"{url.Host}: the connection broke while the page arrived ({e.Message}).", e);
        }
    }

    /// <summary>A built-in page (<c>about:blank</c>, <c>about:home</c>, <c>about:browser</c>), from the assembly's resources.</summary>
    private static PageResponse BuiltIn(Uri url)
    {
        string name = url.AbsolutePath;
        using Stream stream = typeof(NetworkPageLoader).Assembly.GetManifestResourceStream($"BuiltIn/{name}.html")
            ?? throw new PageLoadException($"There is no page {url}.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return new PageResponse(url, 200, "text/html", "utf-8", memory.ToArray());
    }
}
