using System.Text;
using BlazorNative.Browser.App.Model;
using BlazorNative.Browser.Web.Network;

namespace BlazorNative.Browser.Tests.Browser;

public sealed class LoaderTests : IDisposable
{
    private readonly WebNetwork _network = new WebNetwork();
    private readonly IPageLoader _loader;

    public LoaderTests() => _loader = new NetworkPageLoader(_network);
    private readonly TestServer _server = new TestServer();
    private readonly string _folder = Directory.CreateTempSubdirectory("browser-loader-").FullName;

    [Fact]
    public async Task LoadsHttpWithTypeAndCharset()
    {
        _server.Add("page.html", "text/html; charset=utf-8", "<p>héllo</p>");
        PageResponse response = await _loader.LoadAsync(_server["page.html"]);
        Assert.Equal(200, response.Status);
        Assert.Equal("text/html", response.MediaType);
        Assert.Equal("utf-8", response.Charset);
        Assert.Equal("<p>héllo</p>", MediaTypes.Decode(response));
    }

    [Fact]
    public async Task FollowsRedirectsAndReportsWhereItLanded()
    {
        _server.Add("target.html", "text/html", "<p>here</p>");
        PageResponse response = await _loader.LoadAsync(_server["redirect/target.html"]);
        Assert.Equal(_server["target.html"], response.Url);
        Assert.True(response.IsSuccess);
    }

    [Fact]
    public async Task AnHttpErrorIsAResponse()
    {
        PageResponse response = await _loader.LoadAsync(_server["missing.html"]);
        Assert.Equal(404, response.Status);
        Assert.False(response.IsSuccess);
    }

    [Fact]
    public async Task NoServerIsALoadFailure()
    {
        using var gone = new TestServer();
        Uri url = gone["x.html"];
        gone.Dispose();
        await Assert.ThrowsAsync<PageLoadException>(() => _loader.LoadAsync(url));
    }

    [Fact]
    public async Task LoadsFilesByExtension()
    {
        string path = Path.Combine(_folder, "a b.html");
        await File.WriteAllTextAsync(path, "<p>file</p>");
        PageResponse response = await _loader.LoadAsync(new Uri(path));
        Assert.Equal("text/html", response.MediaType);
        Assert.Equal("<p>file</p>", Encoding.UTF8.GetString(response.Body));
    }

    [Fact]
    public async Task AMissingFileIsALoadFailure()
    {
        var e = await Assert.ThrowsAsync<PageLoadException>(() => _loader.LoadAsync(new Uri(Path.Combine(_folder, "none.html"))));
        Assert.Contains("No file at", e.Message);
    }

    [Theory]
    [InlineData("about:blank")]
    [InlineData("about:home")]
    [InlineData("about:browser")]
    public async Task BuiltInPages(string url)
    {
        PageResponse response = await _loader.LoadAsync(new Uri(url));
        Assert.Equal("text/html", response.MediaType);
        Assert.StartsWith("<!DOCTYPE html>", MediaTypes.Decode(response));
    }

    [Fact]
    public async Task UnknownSchemesAndPagesFail()
    {
        await Assert.ThrowsAsync<PageLoadException>(() => _loader.LoadAsync(new Uri("about:nothing")));
        await Assert.ThrowsAsync<PageLoadException>(() => _loader.LoadAsync(new Uri("ftp://example.com/")));
    }

    [Fact]
    public void MarkupOfOtherTypes()
    {
        var text = new PageResponse(new Uri("file:///tmp/notes.txt"), 200, "text/plain", null, Encoding.UTF8.GetBytes("a < b"));
        Assert.Contains("<pre>a &lt; b</pre>", MediaTypes.MarkupOf(text));
        var image = new PageResponse(new Uri("https://a.test/x.png"), 200, "image/png", null, []);
        Assert.Contains("<img src=\"https://a.test/x.png\"", MediaTypes.MarkupOf(image));
        Assert.Null(MediaTypes.MarkupOf(image with { MediaType = "application/zip" }));
    }

    [Fact]
    public void DecodesByBomThenCharset()
    {
        byte[] latin1 = Encoding.Latin1.GetBytes("café");
        Assert.Equal("café", MediaTypes.Decode(new PageResponse(new Uri("https://a.test/"), 200, "text/html", "iso-8859-1", latin1)));
        byte[] bom = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("é")];
        Assert.Equal("é", MediaTypes.Decode(new PageResponse(new Uri("https://a.test/"), 200, "text/html", "iso-8859-1", bom)));
    }

    public void Dispose()
    {
        _network.Dispose();
        _server.Dispose();
        Directory.Delete(_folder, recursive: true);
    }
}
