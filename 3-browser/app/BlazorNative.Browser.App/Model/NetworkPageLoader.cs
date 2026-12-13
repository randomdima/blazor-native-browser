using BlazorNative.Browser.Web.Network;

namespace BlazorNative.Browser.App.Model;

/// <summary>
/// The browser's loader (Browser-Plan NET1): <c>http:</c>, <c>https:</c>, <c>file:</c> and <c>data:</c> through the
/// network layer (its cookies, cache and redirects), <c>about:</c> from the browser's built-in pages.
/// </summary>
/// <remarks>
/// <see cref="OpenAsync"/> hands an HTML body over as it arrives, for the content area to parse incrementally with Blazor
/// Native's HTML parser (Browser-Requirements WR2); <see cref="LoadAsync"/> reads it whole.
/// </remarks>
public sealed class NetworkPageLoader(WebNetwork network, BrowsingData data = null) : IPageLoader
{
    public WebNetwork Network => network;

    public Task<PageResponse> LoadAsync(PageRequest request, CancellationToken cancellation = default) => FetchAsync(request, stream: false, cancellation);

    public Task<PageResponse> OpenAsync(PageRequest request, CancellationToken cancellation = default) => FetchAsync(request, stream: true, cancellation);

    private async Task<PageResponse> FetchAsync(PageRequest request, bool stream, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(request);
        Uri url = request.Url;
        if (url.Scheme == "about")
            return BuiltIn(url);
        var web = new WebRequest(url)
        {
            Destination = RequestDestination.Document,
            Cache = request.Load switch { PageLoad.Reload => CacheMode.NoCache, PageLoad.History => CacheMode.ForceCache, _ => CacheMode.Default },
            Method = request.Method,
            Body = request.Body,
            Referrer = request.Referrer,
            Initiator = request.Referrer is { } from ? Origin.Of(from) : null,
            TopLevel = url,
        };
        try
        {
            WebResponse response = await network.FetchAsync(web, cancellation).ConfigureAwait(false);
            var page = new PageResponse(response.Url, response.Status, response.MediaType, response.Charset, [])
            {
                Redirects = response.Redirects,
                Cache = response.Cache,
            };
            if (stream && page.IsHtml && page.IsSuccess)
                return page with { Body = null, Content = response.Body };
            using (response)
                return page with { Body = await response.ReadAllAsync(cancellation).ConfigureAwait(false) };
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

    /// <summary>A built-in page: made from the browsing data (<c>about:history</c>, <c>about:downloads</c>, <c>about:settings</c>), else from the assembly's resources (<c>about:blank</c>, <c>about:home</c>, <c>about:browser</c>).</summary>
    private PageResponse BuiltIn(Uri url)
    {
        string name = url.AbsolutePath;
        if (data?.Page(name, url.Query) is { } made)
            return new PageResponse(url, 200, "text/html", "utf-8", System.Text.Encoding.UTF8.GetBytes(made));
        using Stream stream = typeof(NetworkPageLoader).Assembly.GetManifestResourceStream($"BuiltIn/{name}.html")
            ?? throw new PageLoadException($"There is no page {url}.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return new PageResponse(url, 200, "text/html", "utf-8", memory.ToArray());
    }
}
