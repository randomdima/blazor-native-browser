using System.Net;
using System.Text;

namespace BlazorNative.Browser.App.Model;

/// <summary>A tab (Browser-Plan BR2): its navigation and session history, and the content area its documents show in.</summary>
public sealed class Tab(int id, Browser browser, IContentArea content)
{
    public int Id { get; } = id;
    public Browser Browser { get; } = browser;
    public IContentArea Content { get; } = content;
}

/// <summary>
/// The browser's tabs: opened, activated and closed, at least one always open. A closed tab's loads end and its content
/// area lets its documents go (their realms, event loops and workers); every tab's navigations feed the history page.
/// </summary>
public sealed class Tabs
{
    private readonly IPageLoader _loader;
    private readonly IContentAreas _areas;
    private readonly BrowsingData _data;
    private readonly List<Tab> _tabs = new List<Tab>();
    private int _nextId;

    public Tabs(IPageLoader loader, IContentAreas areas, BrowsingData data, Uri home)
        => (_loader, _areas, _data, Home) = (loader, areas, data, home);

    public Uri Home { get; }

    /// <summary>Runs work on the UI thread, given to each tab's <see cref="Browser.Dispatch"/>.</summary>
    public Func<Func<Task>, Task> Dispatch { get; set; } = work => work();

    public IReadOnlyList<Tab> All => _tabs;

    public Tab Active { get; private set; }

    /// <summary>Whether a tab is loading a page.</summary>
    public bool Loading => _tabs.Exists(tab => tab.Browser.State == PageState.Loading);

    /// <summary>A tab opened, activated, closed or changed what it shows: the page renders again.</summary>
    public event Action Changed;

    /// <summary>A tab's navigation ended: for the log.</summary>
    public event Action<Browser> Navigated;


    /// <summary>Opens a tab at <paramref name="url"/> (the home page for null) and makes it the active one.</summary>
    public Tab Open(Uri url = null)
    {
        IContentArea area = _areas.Open();
        var browser = new Browser(_loader, area, Home) { Dispatch = Dispatch, Data = _data };
        var tab = new Tab(++_nextId, browser, area);
        browser.Changed += OnChanged;
        browser.Navigated += OnNavigated;
        _tabs.Add(tab);
        Active = tab;
        Changed?.Invoke();
        _ = browser.NavigateAsync(url ?? Home);
        return tab;
    }

    public void Activate(Tab tab)
    {
        if (!_tabs.Contains(tab) || Active == tab)
            return;
        Active = tab;
        Changed?.Invoke();
    }

    /// <summary>Closes <paramref name="tab"/>: its neighbour becomes active; the last one closed leaves a new tab at home.</summary>
    public void Close(Tab tab)
    {
        int at = _tabs.IndexOf(tab);
        if (at < 0)
            return;
        _tabs.RemoveAt(at);
        tab.Browser.Changed -= OnChanged;
        tab.Browser.Navigated -= OnNavigated;
        tab.Browser.Close();
        _areas.Close(tab.Content);
        if (Active == tab)
            Active = _tabs.Count > 0 ? _tabs[Math.Min(at, _tabs.Count - 1)] : null;
        if (Active == null)
            Open();
        else
            Changed?.Invoke();
    }

    private void OnChanged() => Changed?.Invoke();

    private void OnNavigated(Browser browser)
    {
        if (browser.State == PageState.Shown && browser.Url.Scheme != "about")
            _data.Visited(browser.Url, browser.Title);
        Navigated?.Invoke(browser);
    }
}

/// <summary>
/// What the browser keeps of its use for its built-in pages: the pages visited (<c>about:history</c>) and the files
/// downloaded (<c>about:downloads</c>), for the browser's life (Tech-Debt N3 persists them with the rest).
/// </summary>
public sealed class BrowsingData(BrowserSettings settings)
{
    private readonly List<(Uri Url, string Title, DateTimeOffset At)> _visits = new List<(Uri, string, DateTimeOffset)>();
    private readonly List<(Uri Url, string Path, long Bytes, DateTimeOffset At)> _downloads = new List<(Uri, string, long, DateTimeOffset)>();

    public BrowserSettings Settings => settings;

    /// <summary>Asked of the settings page: forget what sites stored (cookies, the cache, Web Storage) and the history.</summary>
    public event Action Cleared;

    public void Visited(Uri url, string title)
    {
        lock (_visits)
            _visits.Add((url, title, DateTimeOffset.Now));
    }

    /// <summary>Saves a response the browser does not show into the downloads folder, under a name not taken yet; its path.</summary>
    public string Download(PageResponse response)
    {
        string folder = settings.Downloads;
        Directory.CreateDirectory(folder);
        string name = Path.GetFileName(Uri.UnescapeDataString(response.Url.AbsolutePath));
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            name = "download";
        string path = Path.Combine(folder, name);
        for (int n = 1; File.Exists(path); n++)
            path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");
        File.WriteAllBytes(path, response.Body);
        lock (_downloads)
            _downloads.Add((response.Url, path, response.Body.LongLength, DateTimeOffset.Now));
        return path;
    }

    public void Clear()
    {
        lock (_visits)
            _visits.Clear();
        Cleared?.Invoke();
    }

    /// <summary>A built-in page made from this data (<c>about:history</c>, <c>about:downloads</c>, <c>about:settings</c>); null for another.</summary>
    public string Page(string name, string query)
    {
        switch (name)
        {
            case "history":
                lock (_visits)
                    return Document("History", _visits.Count == 0 ? "<p>No page visited yet.</p>"
                        : "<ul>" + string.Concat(Enumerable.Reverse(_visits).Select(v => $"<li><a href=\"{Encode(v.Url.AbsoluteUri)}\">{Encode(v.Title ?? v.Url.AbsoluteUri)}</a> <span class=\"at\">{v.At:HH:mm}</span></li>")) + "</ul>");
            case "downloads":
                lock (_downloads)
                    return Document("Downloads", _downloads.Count == 0 ? $"<p>No file downloaded yet. Files go to {Encode(settings.Downloads)}.</p>"
                        : "<ul>" + string.Concat(Enumerable.Reverse(_downloads).Select(d => $"<li>{Encode(Path.GetFileName(d.Path))}, {d.Bytes:N0} bytes, from {Encode(d.Url.AbsoluteUri)} <span class=\"at\">{d.At:HH:mm}</span></li>")) + "</ul>");
            case "settings":
                if (query == "?clear")
                    Clear();
                return Document("Settings", $"""
                    <dl>
                    <dt>Home page</dt><dd>{Encode(settings.Home.AbsoluteUri)}</dd>
                    <dt>Downloads folder</dt><dd>{Encode(settings.Downloads)}</dd>
                    </dl>
                    <p><a href="about:settings?clear">Clear browsing data</a>: cookies, the cache, compiled scripts, sites' storage and the history.</p>
                    {(query == "?clear" ? "<p>Browsing data cleared.</p>" : "")}
                    """);
            default:
                return null;
        }
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);

    private static string Document(string title, string body) => new StringBuilder()
        .Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>").Append(title)
        .Append("</title><style>body { font-family: sans-serif; margin: 32px; } .at { color: #666; } dt { font-weight: bold; margin-top: 12px; }</style></head><body><h1>")
        .Append(title).Append("</h1>").Append(body).Append("</body></html>").ToString();
}
