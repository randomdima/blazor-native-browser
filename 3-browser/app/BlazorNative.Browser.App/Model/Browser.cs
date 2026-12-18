using System.Diagnostics;
using BlazorNative.Browser.Web.Dom;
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
/// One tab's navigation: the address, the session history, loading through <see cref="IPageLoader"/> and showing through
/// <see cref="IContentArea"/>. It is the navigable the pages' scripts see (<see cref="INavigable"/>: HTML §7.3's
/// traversable, one tab), so the toolbar and script share one session history. Its methods run on the UI thread (the
/// components' dispatcher); what script asks from elsewhere (a page's script while it is parsed) is dispatched there.
/// </summary>
/// <remarks>
/// A navigation started while another loads supersedes it: the older one's result is dropped. The history gains an entry
/// when a navigation ends, shown or failed (a browser keeps its error pages in the history too). A traversal to an entry
/// of the document shown stays in it (<see cref="IContentArea.Restore"/>: <c>popstate</c>); one to another document loads
/// it again (from the HTTP cache however stale, a form's POST resent) and restores the entry's state and scroll position.
/// </remarks>
public sealed class Browser : INavigable
{
    private readonly IPageLoader _loader;
    private readonly IContentArea _content;
    private CancellationTokenSource _loading;
    private int _generation;
    private object _shown;

    public Browser(IPageLoader loader, IContentArea content, Uri home)
    {
        (_loader, _content, Home) = (loader ?? throw new ArgumentNullException(nameof(loader)), content ?? throw new ArgumentNullException(nameof(content)), home);
        _content.LinkFollowed += url => Dispatch(() => GoAsync(new PageRequest(url, Referrer: State == PageState.Shown ? Url : null), Move.Push));
        _content.Navigable = this;
    }

    /// <summary>Runs work on the UI thread: the page's <c>InvokeAsync</c>; at once where there is no dispatcher (tests).</summary>
    public Func<Func<Task>, Task> Dispatch { get; set; } = work => work();

    public Uri Home { get; set; }

    /// <summary>Where a file the browser does not show is saved, and the history page's data; null to report such a file as an error.</summary>
    public BrowsingData Data { get; init; }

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

    public bool CanGoForward => History.CanGoForward;

    /// <summary>The state changed: the page renders again.</summary>
    public event Action Changed;

    /// <summary>A navigation ended, shown or failed, or a traversal moved within the document: for the log and the tests.</summary>
    public event Action<Browser> Navigated;

    /// <summary>Goes where the address bar's text says; an address naming nothing shows its error page.</summary>
    public Task NavigateAsync(string address)
    {
        if (Address.Parse(address) is { } url)
            return NavigateAsync(url);
        _generation++;
        _loading?.Cancel();
        Fail(new PageError("Not an address", $"'{address?.Trim()}' is not a URL, a path or a host name.", []), request: null, move: Move.None);
        return Task.CompletedTask;
    }

    /// <summary>Goes to <paramref name="url"/>; a fragment of the document shown is scrolled to within it, by its scripting.</summary>
    public Task NavigateAsync(Uri url)
    {
        if (State == PageState.Shown && url.OriginalString.Contains('#') && Url != null && Navigation.SameButFragment(url, Url) && _content.NavigateInDocument(url))
            return Task.CompletedTask;
        return GoAsync(new PageRequest(url), Move.Push);
    }

    public Task HomeAsync() => NavigateAsync(Home);

    /// <summary>Loads the current page again, its stored response revalidated with the server first (a POST sent again).</summary>
    public Task ReloadAsync() => History.Current is { Request: { } request } ? GoAsync(request with { Load = PageLoad.Reload }, Move.Reload) : Url is { } url ? NavigateAsync(url) : Task.CompletedTask;

    public Task BackAsync() => TraverseAsync(-1);

    /// <summary>The tab is closed: a load on its way ends and its result is dropped.</summary>
    public void Close()
    {
        _generation++;
        _loading?.Cancel();
        _shown = null;
        // What still holds the tab (a render's stale handler) must not hold its documents through the history.
        ForgetDocumentsNotShown();
        FrameSource = null;
    }

    public Task ForwardAsync() => TraverseAsync(1);

    /// <summary>
    /// Traverses the history by <paramref name="delta"/> (HTML §7.4.6.2): within the shown document when the entry is
    /// its, with <c>popstate</c>; else its document loaded again.
    /// </summary>
    public Task TraverseAsync(int delta)
    {
        if (History.Peek(delta) is not { } target)
            return Task.CompletedTask;
        if (State == PageState.Shown && target.Document != null && target.Document == _shown)
        {
            History.Current.Scroll = _content.ScrollPosition;
            History.Go(delta);
            Url = target.Url;
            _content.Restore(target.Url, target.State, fire: true);
            if (target.Scroll != default)
                _content.ScrollPosition = target.Scroll;
            Changed?.Invoke();
            Navigated?.Invoke(this);
            return Task.CompletedTask;
        }
        return GoAsync((target.Request ?? new PageRequest(target.Url)) with { Load = PageLoad.History }, Move.Traverse, delta);
    }

    // ---- INavigable: what the shown page's script asks

    int INavigable.HistoryLength => History.Entries.Count;

    void INavigable.SetEntry(Uri url, object state, bool replace)
    {
        if (replace && History.Current is { } current)
            (current.Url, current.State) = (url, state);
        else
        {
            if (History.Current is { } leaving)
                leaving.Scroll = _content.ScrollPosition;
            History.Push(new SessionEntry(url, new PageRequest(url)) { Document = _shown, State = state, Title = Title });
        }
        Url = url;
        Changed?.Invoke();
    }

    void INavigable.Navigate(NavigationRequest request)
        => Dispatch(() => GoAsync(new PageRequest(request.Url, Referrer: request.Referrer) { Method = request.Method, Body = request.Body }, request.Replace ? Move.Replace : Move.Push));

    void INavigable.Reload() => Dispatch(ReloadAsync);

    void INavigable.Traverse(int delta) => Dispatch(() => TraverseAsync(delta));

    // ---- loading

    private enum Move { None, Push, Replace, Reload, Traverse }

    private async Task GoAsync(PageRequest request, Move move, int delta = 0)
    {
        int generation = ++_generation;
        _loading?.Cancel();
        var loading = _loading = new CancellationTokenSource();
        if (State == PageState.Shown)
        {
            if (History.Current is { } leaving)
                leaving.Scroll = _content.ScrollPosition;
            // There is no dialog to ask the person whether to leave (HTML's "prompt to unload"): the navigation goes on.
            if (_content.BeforeUnload())
                Console.WriteLine($"browser: {Url} asked to stay (beforeunload); there is no prompt, so it is left");
        }
        Uri url = request.Url;
        (Url, State, Error) = (url, PageState.Loading, null);
        Changed?.Invoke();
        long start = Stopwatch.GetTimestamp();
        PageResponse response;
        PreparedPage page;
        try
        {
            response = await _loader.OpenAsync(request, loading.Token);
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
                    Fail(new PageError($"HTTP {response.Status}", $"{response.Url} answered {response.Status} with no page.", []), request with { Url = response.Url }, move, delta);
                    return;
                }
                string markup = MediaTypes.MarkupOf(response);
                if (markup == null && response.IsSuccess && Data != null)
                {
                    // A file the browser does not show is downloaded, and the downloads page shown (a browser's download shelf).
                    Data.Download(response);
                    await GoAsync(new PageRequest(new Uri("about:downloads")), Move.Push);
                    return;
                }
                if (markup == null)
                {
                    Fail(new PageError("Cannot show this file", $"The browser shows HTML, plain text and PNG or SVG images; {response.Url} is {response.MediaType}.", []), request with { Url = response.Url }, move, delta);
                    return;
                }
                page = await _content.PrepareAsync(response.Url, markup, loading.Token);
            }
            await _content.Ready.WaitAsync(loading.Token);
        }
        catch (PageLoadException e)
        {
            if (generation == _generation)
                Fail(new PageError("This page could not be loaded", e.Message, []), request, move, delta);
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
            Fail(new PageError("This page cannot be shown", "The page's markup could not be read.", page.Diagnostics), request with { Url = response.Url }, move, delta, page.Title);
            return;
        }
        try
        {
            FrameSource = _content.Show(page);
        }
        catch (PageLoadException e)
        {
            Fail(new PageError("The content area is not available", e.Message, []), request with { Url = response.Url }, move, delta);
            return;
        }
        _shown = page;
        // A redirect's target is loaded again by GET.
        PageRequest again = response.Url != url || response.Redirects.Count > 0 ? new PageRequest(response.Url, Referrer: request.Referrer) : request;
        SessionEntry entry = Record(again with { Load = PageLoad.Navigate }, move, delta, page);
        ForgetDocumentsNotShown();
        entry.Title = page.Title;
        (Url, Title, State, Error) = (response.Url, page.Title, PageState.Shown, null);
        if (move == Move.Traverse)
        {
            // The entry's own document state (HTML §7.4.6.2: restored without popstate, the document being new).
            if (entry.State != null)
                _content.Restore(entry.Url, entry.State, fire: false);
            if (entry.Scroll != default)
                _content.ScrollPosition = entry.Scroll;
        }
        Changed?.Invoke();
        Navigated?.Invoke(this);
    }

    private void Fail(PageError error, PageRequest request, Move move, int delta = 0, string title = null)
    {
        if (request != null)
            Record(request with { Load = PageLoad.Navigate }, move, delta, document: null);
        _shown = null;
        ForgetDocumentsNotShown();
        (Url, Title, State, Error, FrameSource) = (request?.Url ?? Url, title, PageState.Failed, error, null);
        Changed?.Invoke();
        Navigated?.Invoke(this);
    }

    /// <summary>
    /// Drops the documents of entries whose document is no longer the one shown (<see cref="SessionEntry.Document"/>):
    /// with no back-forward cache they are loaded again, and a kept one held its page whole, realm and compiled code
    /// included, for the tab's life (Tech-Debt J38).
    /// </summary>
    private void ForgetDocumentsNotShown()
    {
        foreach (SessionEntry entry in History.Entries)
        {
            if (entry.Document != _shown)
                entry.Document = null;
        }
    }

    /// <summary>The session history after a navigation ended: an entry pushed, the current one replaced or reloaded, or the one traversed to updated.</summary>
    private SessionEntry Record(PageRequest request, Move move, int delta, object document)
    {
        Uri url = request.Url;
        switch (move)
        {
            case Move.Traverse when History.Peek(delta) is { } target:
                History.Go(delta);
                (target.Url, target.Document) = (url, document);
                target.Request = request.Method == "GET" ? target.Request with { Url = url } : target.Request;
                return target;
            case Move.Reload when History.Current is { } current:
                (current.Url, current.Document) = (url, document);
                return current;
            case Move.Push when History.Current is not { } current || current.Url != url || request.Method != "GET":
                var pushed = new SessionEntry(url, request) { Document = document };
                History.Push(pushed);
                return pushed;
            case Move.None:
                return new SessionEntry(url, request);
            default:
                // A replace, and a push to the URL already current (HTML: navigating to the same URL replaces).
                var replaced = new SessionEntry(url, request) { Document = document };
                History.Replace(replaced);
                return replaced;
        }
    }
}
