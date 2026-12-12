using System.Net;
using System.Net.Http.Headers;

namespace BlazorNative.Browser.App.Model;

/// <summary>
/// BR0's loader: <c>file:</c> from disk, <c>http:</c> and <c>https:</c> through one <see cref="HttpClient"/> with no
/// cookies and no cache, <c>about:</c> from the browser's built-in pages. Temporary until NET1 (Tech-Debt N1).
/// </summary>
public sealed class SimplePageLoader : IPageLoader, IDisposable
{
    private readonly HttpClient _http;

    public SimplePageLoader(TimeSpan? timeout = null)
    {
        // gzip and deflate only: os.net has no Brotli yet (Browser-Plan §4.3, item 4).
        var handler = new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };
        _http = new HttpClient(handler) { Timeout = timeout ?? TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("BlazorNativeBrowser", "0.1"));
        _http.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,*/*;q=0.8");
    }

    public Task<PageResponse> LoadAsync(Uri url, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.Scheme switch
        {
            "file" => LoadFileAsync(url, cancellation),
            "http" or "https" => LoadHttpAsync(url, cancellation),
            "about" => Task.FromResult(BuiltIn(url)),
            _ => throw new PageLoadException($"The scheme '{url.Scheme}:' is not supported."),
        };
    }

    private static async Task<PageResponse> LoadFileAsync(Uri url, CancellationToken cancellation)
    {
        string path = url.LocalPath;
        try
        {
            byte[] body = await File.ReadAllBytesAsync(path, cancellation);
            return new PageResponse(url, 200, MediaTypes.OfFile(path), null, body);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new PageLoadException(e is FileNotFoundException or DirectoryNotFoundException ? $"No file at {path}." : $"{path}: {e.Message}", e);
        }
    }

    private async Task<PageResponse> LoadHttpAsync(Uri url, CancellationToken cancellation)
    {
        try
        {
            using HttpResponseMessage response = await _http.GetAsync(url, cancellation);
            byte[] body = await response.Content.ReadAsByteArrayAsync(cancellation);
            MediaTypeHeaderValue type = response.Content.Headers.ContentType;
            return new PageResponse(response.RequestMessage?.RequestUri ?? url, (int)response.StatusCode, type?.MediaType, type?.CharSet, body);
        }
        catch (HttpRequestException e)
        {
            throw new PageLoadException($"{url.Host}: {e.Message}", e);
        }
        catch (TaskCanceledException e) when (!cancellation.IsCancellationRequested)
        {
            throw new PageLoadException($"{url.Host} did not answer in {_http.Timeout.TotalSeconds:F0} s.", e);
        }
    }

    /// <summary>A built-in page (<c>about:blank</c>, <c>about:home</c>, <c>about:browser</c>), from the assembly's resources.</summary>
    private static PageResponse BuiltIn(Uri url)
    {
        string name = url.AbsolutePath;
        using Stream stream = typeof(SimplePageLoader).Assembly.GetManifestResourceStream($"BuiltIn/{name}.html")
            ?? throw new PageLoadException($"There is no page {url}.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return new PageResponse(url, 200, "text/html", "utf-8", memory.ToArray());
    }

    public void Dispose() => _http.Dispose();
}
