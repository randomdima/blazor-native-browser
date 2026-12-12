using BlazorNative.Browser.App.Model;

namespace BlazorNative.Browser.Tests.Browser;

public class HistoryTests
{
    private static readonly Uri A = new("https://a.test/"), B = new("https://b.test/"), C = new("https://c.test/"), D = new("https://d.test/");

    private static SessionEntry E(Uri url) => new SessionEntry(url, new PageRequest(url));

    [Fact]
    public void StartsEmpty()
    {
        var history = new BrowserHistory();
        Assert.Equal(-1, history.Index);
        Assert.Null(history.Current);
        Assert.False(history.CanGoBack);
        Assert.Null(history.Peek(-1));
    }

    [Fact]
    public void PushAfterBackDropsTheForwardEntries()
    {
        var history = new BrowserHistory();
        history.Push(E(A));
        history.Push(E(B));
        history.Push(E(C));
        Assert.Equal(B, history.Go(-1).Url);
        Assert.True(history.CanGoForward);
        history.Push(E(D));
        Assert.Equal([A, B, D], history.Urls);
        Assert.False(history.CanGoForward);
        Assert.Equal(D, history.Current.Url);
    }

    [Fact]
    public void GoPastEitherEndThrows()
    {
        var history = new BrowserHistory();
        history.Push(E(A));
        Assert.Throws<ArgumentOutOfRangeException>(() => history.Go(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => history.Go(1));
    }

    [Fact]
    public void ReplaceKeepsThePosition()
    {
        var history = new BrowserHistory();
        history.Replace(E(A));
        history.Push(E(B));
        history.Replace(E(C));
        Assert.Equal([A, C], history.Urls);
        Assert.Equal(1, history.Index);
    }
}
