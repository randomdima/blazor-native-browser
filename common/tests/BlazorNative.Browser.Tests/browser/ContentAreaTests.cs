using BlazorNative.Browser.App.Model;
using BlazorNative.Browser.Web.Network;
using BlazorNative.Browser.App.Native;

namespace BlazorNative.Browser.Tests.Browser;

/// <summary>The native content area's preparation: the HTML parser's document, the title, and the resources fetched against the page's URL.</summary>
public sealed class ContentAreaTests : IDisposable
{
    private readonly WebNetwork _network = new WebNetwork();
    private readonly TestServer _server = new TestServer();

    [Fact]
    public async Task FetchesRelativeAndRootRelativeResourcesBeforeShowing()
    {
        _server.Add("site/css/style.css", "text/css", "@import \"more.css\"; body { color: red; }")
            .Add("site/css/more.css", "text/css", "p { color: blue; }")
            .Add("dot.svg", "image/svg+xml", "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1 1\"></svg>");
        const string markup = """
            <!DOCTYPE html>
            <html>
            <head>
                <title>  Spaced
                  title </title>
                <link rel="stylesheet" href="css/style.css" />
                <link rel="icon" href="icon.png" />
            </head>
            <body><img src="/dot.svg" alt="" /><img src="data:image/png;base64,AA==" alt="" /></body>
            </html>
            """;
        PreparedPage page = await NativeContentArea.Prepare(_network, _server["site/page.html"], markup, default);
        Assert.False(page.Refused);
        Assert.Equal("Spaced title", page.Title);
        var resources = ((NativeContentArea.Prepared)page.Content).Resources;
        Assert.Equal(
            new[] { _server["site/css/style.css"], _server["site/css/more.css"], _server["dot.svg"] }.Select(u => u.AbsoluteUri).Order(),
            resources.Locations.Order());
        Assert.Equal(["/dot.svg", "/site/css/more.css", "/site/css/style.css"], _server.Requests.Order());
        // The engine's later loads are served from what was fetched.
        int before = _server.Requests.Count;
        Assert.Equal("p { color: blue; }", System.Text.Encoding.UTF8.GetString(resources.Load("more.css", _server["site/css/style.css"].AbsoluteUri)));
        Assert.Equal(before, _server.Requests.Count);
    }

    /// <summary>Tech-Debt W29: the engine's port and an img element's fetch of one image make one request between them.</summary>
    [Fact]
    public async Task TheEnginesImageAndTheElementsShareOneRequest()
    {
        _server.Add("dot.svg", "image/svg+xml", "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1 1\"></svg>");
        Uri page = _server["page.html"];
        var images = new PageImages(_network, page);
        var resources = new PageResources(_network, page) { Images = images };
        var fetcher = new NetworkFetcher(_network) { Images = images };
        Task<BlazorNative.Browser.Web.Dom.FetchResponse> element = fetcher.FetchAsync(new BlazorNative.Browser.Web.Dom.FetchRequest(_server["dot.svg"]) { Destination = "image" }, default);
        BlazorNative.Images.ResourceResponse engine = await resources.FetchAsync("dot.svg", page.AbsoluteUri, BlazorNative.Images.ResourceDestination.Image, default);
        Assert.Equal(200, (await element).Status);
        Assert.Same((await element).Body, engine.Body);
        Assert.Equal(["/dot.svg"], _server.Requests);
        Assert.Equal(1, images.Requests);
    }

    /// <summary>A page's images past the capacity go, the one asked for longest ago first, and are asked for again.</summary>
    [Fact]
    public async Task APagesImagesStayWithinTheirCapacity()
    {
        foreach (string name in (string[])["a", "b", "c"])
            _server.Add(name + ".png", "image/png", new string('x', 1000));
        var images = new PageImages(_network, _server["page.html"], capacityBytes: 2500);
        await images.FetchAsync(_server["a.png"]);
        await images.FetchAsync(_server["b.png"]);
        await images.FetchAsync(_server["a.png"]);
        await images.FetchAsync(_server["c.png"]);
        Assert.Equal(3, images.Requests);
        Assert.Equal(1000, (await images.FetchAsync(_server["a.png"])).Body.Length);
        Assert.Equal(3, images.Requests);
        Assert.Equal(1000, (await images.FetchAsync(_server["b.png"])).Body.Length);
        Assert.Equal(4, images.Requests);

        var small = new PageImages(_network, _server["page.html"], capacityBytes: 500);     // the last one stays, however large
        await small.FetchAsync(_server["a.png"]);
        await small.FetchAsync(_server["a.png"]);
        Assert.Equal(1, small.Requests);
    }

    [Fact]
    public async Task MalformedMarkupIsRecoveredAsBrowsersDo()
    {
        // example.com's unquoted attribute and danluu.com's second root element, which the strict parser refused.
        PreparedPage page = await NativeContentArea.Prepare(_network, new Uri("https://a.test/dir/x.html"), "<html lang=en><title>X</title><body><div><p>one</div></html><html><p>two", default);
        Assert.False(page.Refused);
        Assert.Equal("X", page.Title);
        BlazorNative.Dom.Document document = ((NativeContentArea.Prepared)page.Content).Document;
        Assert.Equal("en", document.DocumentElement.AttributeValue(0));
        Assert.Equal("Xonetwo", document.DocumentElement.TextContent);
    }

    [Fact]
    public void ResourcesResolveAsBrowsersDo()
    {
        var resources = new PageResources(_network, _server["page.html"]);
        Assert.Equal("https://a.test/dir/b.css", resources.Locate("b.css", "https://a.test/dir/page.html"));
        Assert.Equal("https://a.test/b.css", resources.Locate("/b.css", "https://a.test/dir/page.html"));
        Assert.Equal("https://a.test/b.css", resources.Locate("../b.css", "https://a.test/dir/page.html"));
        Assert.Equal("https://cdn.test/b.css", resources.Locate("//cdn.test/b.css", "https://a.test/dir/page.html"));
        Assert.Equal("http://other.test/c.png", resources.Locate("http://other.test/c.png", "https://a.test/"));
        Assert.Equal("file:///srv/site/img/a.png", resources.Locate("img/a.png", "file:///srv/site/index.html"));
    }

    [Fact]
    public void AMissingResourceIsAnIOException()
    {
        var resources = new PageResources(_network, _server["page.html"]);
        Assert.ThrowsAny<IOException>(() => resources.Load("missing.css", _server["page.html"].AbsoluteUri));
        Assert.ThrowsAny<IOException>(() => resources.Load("ftp://a.test/x", null));
    }

    public void Dispose()
    {
        _network.Dispose();
        _server.Dispose();
    }
}
