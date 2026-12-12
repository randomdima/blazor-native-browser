using System.Diagnostics;
using BlazorNative.Browser.Web.Network;

namespace BlazorNative.Browser.App.Model;

public enum PageState
{
    /// <summary>Nothing asked for yet.</summary>
    None,
    Loading,
    Shown,

    /// <summary>The error page is shown (<see cref="Browser.Error"/>).</summary>
    Failed,
}

/// <summary>Why a page is not shown: a sentence for the error page, and the parser's diagnostics where it refused the markup.</summary>
public sealed record PageError(string Heading, string Message, IReadOnlyList<string> Diagnostics);

/// <summary>
/// One tab's navigation: the address, the history, loading through <see cref="IPageLoader"/> and showing through
/// <see cref="IContentArea"/>. Its methods run on the UI thread (the components' dispatcher): their awaits come back to it.
/// </summary>
/// <remarks>
/// A navigation started while another loads supersedes it: the older one's result is dropped. The history gains an entry
/// when a navigation ends, shown or failed (a browser keeps its error pages in the history too); Back and Reload move or
/// keep the current entry, its URL replaced by where a redirect led.
/// </remarks>
public sealed class Browser
{
    private readonly IPageLoader _loader;
    private readonly IContentArea _content;
    private CancellationTokenSource _loading;
    private int _generation;

    public Browser(IPageLoader loader, IContentArea content, Uri home)
    {
        (_loader, _content, Home) = (loader ?? throw new ArgumentNullException(nameof(loader)), content ?? throw new ArgumentNullException(nameof(content)), home);
        _content.LinkFollowed += url => Dispatch(() => GoAsync(url, Move.Push, State == PageState.Shown ? Url : null));
    }

    /// <summary>Runs work on the UI thread: the page's <c>InvokeAsync</c>; at once where there is no dispatcher (tests).</summary>
    public Func<Func<Task>, Task> Dispatch { get; set; } = work => work();

    public Uri Home { get; set; }

    public BrowserHistory History { get; } = new BrowserHistory();

    /// <summary>The page shown or being loaded.</summary>
    public Uri Url { get; private set; }

    public string Title { get; private set; }

    public PageState State { get; private set; }

    public PageError Error { get; private set; }

    /// <summary>The content frame's <c>src</c>; null while it shows nothing.</summary>
    public string FrameSource { get; private set; }

    /// <summary>How long the last page took from the request to being ready to show.</summary>
    public TimeSpan LoadTime { get; private set; }

    /// <summary>Where the last page's document came from: the network, or the HTTP cache.</summary>
    public CacheOutcome LoadedFrom { get; private set; }

    public bool CanGoBack => History.CanGoBack;

    /// <summary>The state changed: the page renders again.</summary>
    public event Action Changed;

    /// <summary>A navigation ended, shown or failed: for the log and the tests.</summary>
    public event Action<Browser> Navigated;

    /// <summary>Goes where the address bar's text says; an address naming nothing shows its error page.</summary>
    public Task NavigateAsync(string address)
    {
        if (Address.Parse(address) is { } url)
            return NavigateAsync(url);
        _generation++;
        _loading?.Cancel();
        Fail(new PageError("Not an address", $"'{address?.Trim()}' is not a URL, a path or a host name.", []), url: null, move: Move.None);
        return Task.CompletedTask;
    }

    public Task NavigateAsync(Uri url) => GoAsync(url, Move.Push);

    public Task HomeAsync() => NavigateAsync(Home);

    /// <summary>Loads the current page again, its stored response revalidated with the server first.</summary>
    public Task ReloadAsync() => History.Current is { } current ? GoAsync(current, Move.Reload) : Url is { } url ? NavigateAsync(url) : Task.CompletedTask;

    public Task BackAsync() => History.Peek(-1) is { } previous ? GoAsync(previous, Move.Back) : Task.CompletedTask;

    private enum Move { None, Push, Reload, Back }

    private async Task GoAsync(Uri url, Move move, Uri referrer = null)
    {
        int generation = ++_generation;
        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        (Url, State, Error) = (url, PageState.Loading, null);
        Changed?.Invoke();
        long start = Stopwatch.GetTimestamp();
        PageResponse response;
        PreparedPage page;
        try
        {
            PageLoad load = move switch { Move.Reload => PageLoad.Reload, Move.Back => PageLoad.History, _ => PageLoad.Navigate };
            response = await _loader.OpenAsync(new PageRequest(url, load, referrer), loading.Token);
            if (generation != _generation)
            {
                response.Content?.Dispose();
                return;
            }
            if (response.Content != null)
                page = await _content.PrepareAsync(response, loading.Token);
            else
            {
                if (!response.IsSuccess && response.Body.Length == 0)
                {
                    Fail(new PageError($"HTTP {response.Status}", $"{response.Url} answered {response.Status} with no page.", []), response.Url, move);
                    return;
                }
                if (MediaTypes.MarkupOf(response) is not { } markup)
                {
                    Fail(new PageError("Cannot show this file", $"The browser shows HTML, plain text and PNG or SVG images; {response.Url} is {response.MediaType}.", []), response.Url, move);
                    return;
                }
                page = await _content.PrepareAsync(response.Url, markup, loading.Token);
            }
            await _content.Ready.WaitAsync(loading.Token);
        }
        catch (PageLoadException e)
        {
            if (generation == _generation)
                Fail(new PageError("This page could not be loaded", e.Message, []), url, move);
            return;
        }
        catch (OperationCanceledException) when (generation != _generation)
        {
            return;
        }
        if (generation != _generation)
            return;
        (LoadTime, LoadedFrom) = (Stopwatch.GetElapsedTime(start), response.Cache);
        if (page.Refused)
        {
            Fail(new PageError("This page cannot be shown", "The page's markup could not be read.", page.Diagnostics), response.Url, move, page.Title);
            return;
        }
        try
        {
            FrameSource = _content.Show(page);
        }
        catch (PageLoadException e)
        {
            Fail(new PageError("The content area is not available", e.Message, []), response.Url, move);
            return;
        }
        Record(response.Url, move);
        (Url, Title, State, Error) = (response.Url, page.Title, PageState.Shown, null);
        Changed?.Invoke();
        Navigated?.Invoke(this);
    }

    private void Fail(PageError error, Uri url, Move move, string title = null)
    {
        if (url != null)
            Record(url, move);
        (Url, Title, State, Error, FrameSource) = (url ?? Url, title, PageState.Failed, error, null);
        Changed?.Invoke();
        Navigated?.Invoke(this);
    }

    private void Record(Uri url, Move move)
    {
        switch (move)
        {
            case Move.Push:
                if (History.Current != url)
                    History.Push(url);
                break;
            case Move.Back:
                History.Go(-1);
                History.Replace(url);
                break;
            case Move.Reload:
                History.Replace(url);
                break;
        }
    }
}
