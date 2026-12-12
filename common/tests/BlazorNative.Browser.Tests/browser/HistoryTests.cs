using BlazorNative.Browser.App.Model;

namespace BlazorNative.Browser.Tests.Browser;

public class HistoryTests
{
    private static readonly Uri A = new("https://a.test/"), B = new("https://b.test/"), C = new("https://c.test/"), D = new("https://d.test/");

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
        history.Push(A);
        history.Push(B);
        history.Push(C);
        Assert.Equal(B, history.Go(-1));
        Assert.True(history.CanGoForward);
        history.Push(D);
        Assert.Equal([A, B, D], history.Entries);
        Assert.False(history.CanGoForward);
        Assert.Equal(D, history.Current);
    }

    [Fact]
    public void GoPastEitherEndThrows()
    {
        var history = new BrowserHistory();
        history.Push(A);
        Assert.Throws<ArgumentOutOfRangeException>(() => history.Go(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => history.Go(1));
    }

    [Fact]
    public void ReplaceKeepsThePosition()
    {
        var history = new BrowserHistory();
        history.Replace(A);
        history.Push(B);
        history.Replace(C);
        Assert.Equal([A, C], history.Entries);
        Assert.Equal(1, history.Index);
    }
}
