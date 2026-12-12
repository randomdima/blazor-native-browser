using BlazorNative.Browser.App.Model;
using BlazorNative.Browser.Web.Network;
using BlazorNative.Browser.App.Native;

namespace BlazorNative.Browser.Tests.Browser;

/// <summary>Navigation, history and the error page, over the real loader and parser, with a content area that shows nothing.</summary>
public sealed class BrowserTests : IDisposable
{
    private readonly WebNetwork _network = new WebNetwork();
    private readonly IPageLoader _loader;
    private readonly TestServer _server = new TestServer();
    private readonly FakeContentArea _content;
    private readonly App.Model.Browser _browser;

    public BrowserTests()
    {
        _loader = new NetworkPageLoader(_network);
        _content = new FakeContentArea(_network);
        _browser = new App.Model.Browser(_loader, _content, new Uri("about:home"));
        _server.Add("a.html", "text/html", Page("A", "<a href=\"b.html\">b</a>"))
            .Add("b.html", "text/html", Page("B", ""))
            .Add("c.html", "text/html", Page("C", ""))
            .Add("bad.html", "text/html", "<html><head><title>Bad</title></head><body><p>open <b>bold</p></body></html>")
            .Add("gone.html", "text/html", Page("Not here", ""), status: 404)
            .Add("empty.html", "text/html", "", status: 500)
            .Add("data.zip", "application/zip", "PK");
    }

    private static string Page(string title, string body) => $"<!DOCTYPE html><html><head><title>{title}</title></head><body>{body}</body></html>";

    [Fact]
    public async Task NavigatesAndShows()
    {
        await _browser.NavigateAsync(_server["a.html"].AbsoluteUri);
        Assert.Equal(PageState.Shown, _browser.State);
        Assert.Equal("A", _browser.Title);
        Assert.Equal(_server["a.html"], _browser.Url);
        Assert.Equal("frame:1", _browser.FrameSource);
        Assert.False(_browser.CanGoBack);
    }

    [Fact]
    public async Task BackWalksTheHistoryAndReloadKeepsIt()
    {
        await _browser.NavigateAsync(_server["a.html"]);
        await _browser.NavigateAsync(_server["b.html"]);
        await _browser.NavigateAsync(_server["c.html"]);
        Assert.True(_browser.CanGoBack);
        await _browser.BackAsync();
        Assert.Equal("B", _browser.Title);
        await _browser.ReloadAsync();
        Assert.Equal("B", _browser.Title);
        Assert.Equal(3, _server.Requests.Count(path => path == "/b.html"));     // shown, back, reload: nothing is cached
        Assert.Equal([_server["a.html"], _server["b.html"], _server["c.html"]], _browser.History.Entries);
        Assert.Equal(1, _browser.History.Index);
        await _browser.BackAsync();
        Assert.Equal("A", _browser.Title);
        Assert.False(_browser.CanGoBack);
        await _browser.BackAsync();
        Assert.Equal("A", _browser.Title);
    }

    [Fact]
    public async Task ALinkFollowedNavigates()
    {
        await _browser.NavigateAsync(_server["a.html"]);
        _content.Follow(_server["b.html"]);
        await Eventually(() => _browser.Title == "B");
        Assert.True(_browser.CanGoBack);
    }

    [Fact]
    public async Task AMalformedPageIsShownAsBrowsersShowIt()
    {
        await _browser.NavigateAsync(_server["bad.html"]);
        Assert.Equal(PageState.Shown, _browser.State);
        Assert.Equal("Bad", _browser.Title);
        Assert.Equal(_server["bad.html"], _browser.History.Current);
    }

    [Fact]
    public async Task APageIsReadInTheEncodingItDeclares()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        byte[] cyrillic = System.Text.Encoding.GetEncoding(1251).GetBytes("<!DOCTYPE html><meta charset=\"windows-1251\"><title>Привет</title><p>мир");
        _server.Add("cp1251.html", "text/html", cyrillic);
        await _browser.NavigateAsync(_server["cp1251.html"]);
        Assert.Equal(PageState.Shown, _browser.State);
        Assert.Equal("Привет", _browser.Title);
    }

    [Fact]
    public async Task ErrorPagesAreInTheHistory()
    {
        await _browser.NavigateAsync(_server["a.html"]);
        await _browser.NavigateAsync(_server["data.zip"]);
        await _browser.BackAsync();
        Assert.Equal(PageState.Shown, _browser.State);
        Assert.Equal("A", _browser.Title);
    }

    [Fact]
    public async Task AnHttpErrorWithAPageShowsThePage()
    {
        await _browser.NavigateAsync(_server["gone.html"]);
        Assert.Equal(PageState.Shown, _browser.State);
        Assert.Equal("Not here", _browser.Title);
        await _browser.NavigateAsync(_server["empty.html"]);
        Assert.Equal(PageState.Failed, _browser.State);
        Assert.Equal("HTTP 500", _browser.Error.Heading);
    }

    [Fact]
    public async Task LoadFailuresAndOtherTypesShowAnErrorPage()
    {
        await _browser.NavigateAsync("file:///nonexistent/page.html");
        Assert.Equal(PageState.Failed, _browser.State);
        Assert.Contains("No file at", _browser.Error.Message);
        await _browser.NavigateAsync(_server["data.zip"]);
        Assert.Equal("Cannot show this file", _browser.Error.Heading);
        await _browser.NavigateAsync("two words");
        Assert.Equal("Not an address", _browser.Error.Heading);
        Assert.Equal(2, _browser.History.Entries.Count);
    }

    [Fact]
    public async Task ALaterNavigationSupersedesAnEarlierOne()
    {
        var slow = new SlowLoader(_loader);
        var browser = new App.Model.Browser(slow, _content, new Uri("about:home"));
        Task first = browser.NavigateAsync(_server["a.html"]);
        Task second = browser.NavigateAsync(_server["b.html"]);
        slow.Release();
        await Task.WhenAll(first, second);
        Assert.Equal("B", browser.Title);
        Assert.Equal([_server["b.html"]], browser.History.Entries);
    }

    [Fact]
    public async Task ContentAreaFailureIsReported()
    {
        _content.Unavailable = "no window";
        await _browser.HomeAsync();
        Assert.Equal(PageState.Failed, _browser.State);
        Assert.Equal("no window", _browser.Error.Message);
    }

    private static async Task Eventually(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++)
            await Task.Delay(25);
        Assert.True(condition());
    }

    /// <summary>Prepares through the native content area's parser and prefetch, and shows nothing.</summary>
    private sealed class FakeContentArea(WebNetwork network) : IContentArea
    {
        private int _shown;

        public string Unavailable { get; set; }

        public Task Ready => Task.CompletedTask;

        public event Action<Uri> LinkFollowed;

        public Task<PreparedPage> PrepareAsync(Uri url, string markup, CancellationToken cancellation) => NativeContentArea.Prepare(network, url, markup, cancellation);

        public Task<PreparedPage> PrepareAsync(PageResponse response, CancellationToken cancellation) => NativeContentArea.Prepare(network, response, cancellation);

        public string Show(PreparedPage page) => Unavailable != null ? throw new PageLoadException(Unavailable) : "frame:" + ++_shown;

        public void Follow(Uri url) => LinkFollowed?.Invoke(url);
    }

    /// <summary>Holds every load until released, so that two navigations overlap.</summary>
    private sealed class SlowLoader(IPageLoader inner) : IPageLoader
    {
        private readonly TaskCompletionSource _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _gate.SetResult();

        public async Task<PageResponse> LoadAsync(PageRequest request, CancellationToken cancellation = default)
        {
            await _gate.Task;
            return await inner.LoadAsync(request, cancellation);
        }
    }

    public void Dispose()
    {
        _network.Dispose();
        _server.Dispose();
    }
}
