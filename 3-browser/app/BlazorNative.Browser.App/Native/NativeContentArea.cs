using System.Text;
using BlazorNative.Browser.App.Model;
using BlazorNative.Browser.Web.Dom;
using BlazorNative.Browser.Web.Network;
using BlazorNative.Browser.Web.Scripting;
using BlazorNative.Components;
using BlazorNative.Css;
using BlazorNative.Dom;
using BlazorNative.Mirror;
using BlazorNative.Html;
using BlazorNative.Images;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// <see cref="IContentArea"/> on Blazor Native: the browser page's <c>iframe</c> shows documents this resolves its
/// <c>src</c> to, parsed by Blazor Native's HTML parser as their bytes arrive (<see cref="PageParser"/>), their resources
/// fetched through the page's <see cref="PageResources"/>. In a window it is the engine's
/// <see cref="FrameResolver"/> (Mirror-Plan N1), each document loaded by the engine's <see cref="DocumentLoader.LoadAsync"/>
/// over the asynchronous port (Web-Pages-Plan WE1): shown once its sheets and fonts arrived, its images as they come; run as
/// a view of another app's page (os.net's desktop tab), the browser's document is mirrored into that page, and its frame's
/// documents are supplied through the view's mirror (<see cref="MirrorGuest.FrameResolver"/>, Mirror-Plan N10), which
/// mirrors each into the host, where it is laid out; there the page's sheets and images are fetched before it shows, as
/// the mirror's guest side reads synchronously (Blazor Native's Tech-Debt S131).
/// </summary>
/// <remarks>
/// A shown document's <c>src</c> is <c>browser-page:N</c>, a new N each time, so the frame resolves it anew. Any other
/// source the resolver is asked for is a link followed in the shown document (the engine's frame navigation, which hands
/// the resolver the link's absolute URL): the frame keeps its document and the browser is told; a link to a fragment of
/// the same document scrolls there, as the engine does on load.
/// </remarks>
public sealed class NativeContentArea : IContentArea, IDisposable
{
    public const string SourcePrefix = "browser-page:";

    private readonly UiWindow _window;
    private readonly WebNetwork _network;
    private readonly IPageScripts _scripts;
    private readonly MirrorGuest _mirror;
    private readonly Dictionary<string, Entry> _pending = new Dictionary<string, Entry>(StringComparer.Ordinal);
    private Entry _shown;

    /// <summary>The document <see cref="Show"/> gave last: the one the browser's session history speaks of, shown or about to be.</summary>
    private Entry _latest;
    private DocumentFrames _frames;
    private FrameResolver _before;
    private Element _frameElement;
    private int _next;
    private readonly TaskCompletionSource _ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>A document shown or to be shown, with the port its resources come through; as a view, what its frame's mirror is given.</summary>
    private sealed class Entry(PageDocument page, PageResources resources)
    {
        public PageDocument Page { get; } = page;
        public PageResources Resources { get; } = resources;
        public MirrorFrameDocument Frame { get; set; }
    }

    public NativeContentArea(UiWindow window, WebNetwork network, IPageScripts scripts)
    {
        (_window, _network, _scripts) = (window, network, scripts);
        _mirror = window.Mirror;
        if (_mirror != null)
        {
            _mirror.FrameResolver = ResolveAsView;
            _ready.SetResult();
        }
        // A page rendered as a whole document is made after its first render, which makes this.
        else if (window.Page != null)
            Attach();
        else
            window.RequestAnimationFrame(_ => Attach());
    }

    public event Action<Uri> LinkFollowed;

    public INavigable Navigable
    {
        get => _scripts.Navigable;
        set => _scripts.Navigable = value;
    }

    private PageScripting LatestScripting => _latest != null && _scripts is PageScripts scripts ? scripts.Of(_latest.Page.Document) : null;

    public void Restore(Uri url, object state, bool fire) => LatestScripting?.Restore(url, state, fire);

    public bool NavigateInDocument(Uri url)
    {
        if (LatestScripting is not { } scripting)
            return false;
        scripting.Navigate(url);
        return true;
    }

    public bool BeforeUnload() => LatestScripting?.BeforeUnload() ?? false;

    /// <summary>The viewport's scroll position of the document shown last, in CSS px (its root's scroll offset).</summary>
    public (double X, double Y) ScrollPosition
    {
        get => _latest?.Page.View is { } view && view.Document.DocumentElement is { } root ? Css(view, view.Scroll.Offset(root)) : default;
        set
        {
            if (_latest?.Page.View is { } view && view.Document.DocumentElement is { } root)
            {
                view.EnsureLayout();
                view.Scroll.ScrollTo(root, (int)Math.Round(value.X * view.DeviceScale), (int)Math.Round(value.Y * view.DeviceScale));
            }
        }
    }

    private static (double, double) Css(DocumentView view, (int X, int Y) offset) => (offset.X / view.DeviceScale, offset.Y / view.DeviceScale);

    public Task Ready => _ready.Task;

    private void Attach()
    {
        if (_frames != null || _window.Page == null)
            return;
        _frames = _window.Page.Interaction.View.Frames;
        _before = _frames.Resolver;
        _frames.Resolver = Resolve;
        _ready.TrySetResult();
    }

    public Task<PreparedPage> PrepareAsync(Uri url, string markup, CancellationToken cancellation)
        => Prepare(url, c => PageParser.ParseAsync(url, markup, NameOf(url), _scripts, c), cancellation);

    public Task<PreparedPage> PrepareAsync(PageResponse response, CancellationToken cancellation)
        => Prepare(response.Url, c => PageParser.ParseAsync(response, NameOf(response.Url), _scripts, c), cancellation);

    private Task<PreparedPage> Prepare(Uri url, Func<CancellationToken, Task<Document>> parse, CancellationToken cancellation)
        => _mirror != null ? Prepare(_network, url, parse, cancellation) : PrepareView(url, parse, cancellation);

    /// <summary>
    /// In a window: the page parsed off the UI thread as it arrives, then the engine's view of it made once what blocks its
    /// rendering arrived.
    /// </summary>
    private async Task<PreparedPage> PrepareView(Uri url, Func<CancellationToken, Task<Document>> parse, CancellationToken cancellation)
    {
        await _ready.Task.WaitAsync(cancellation);
        BlazorNative.Text.TextPort text = _window.Page.Text;
        var resources = new PageResources(_network, url);
        var diagnostics = new Diagnostics();
        DocumentView view;
        try
        {
            view = await Task.Run(async () =>
            {
                Document document = await parse(cancellation);
                return await DocumentLoader.LoadAsync(url.AbsoluteUri, document, text, resources, diagnostics, cancellation);
            }, cancellation);
        }
        catch (OperationCanceledException)
        {
            resources.Cancel();
            throw;
        }
        // The page's own iframes: resolved synchronously by the engine, so through the port's blocking reads, as before
        // NET1 (over the asynchronous port they would show nothing; Blazor Native's Tech-Debt S131, Tech-Debt B4).
        view.Frames.Resolver = FrameResolver(url.AbsoluteUri, text, resources, diagnostics);
        return new PreparedPage(url, TitleOf(view.Document), Refused: false, Errors(diagnostics, NameOf(url)), new Prepared(view.Document, resources, view));
    }

    /// <summary>A page's own frames: each source read through the port, parsed by the HTML parser, loaded whole.</summary>
    private static FrameResolver FrameResolver(string location, BlazorNative.Text.TextPort text, IResourcePort resources, Diagnostics diagnostics)
        => (frame, source) =>
        {
            int end = source.AsSpan().IndexOfAny('#', '?');
            string url = end >= 0 ? source[..end] : source;
            if (url.Length == 0)
                return null;
            byte[] bytes;
            try
            {
                bytes = resources.Load(url, location);
            }
            catch (IOException)
            {
                return null;
            }
            string at = resources.Locate(url, location);
            Document document = HtmlParser.Parse(bytes, source: Path.GetFileName(new Uri(at).AbsolutePath));
            return DocumentLoader.Load(at, document, text, resources, diagnostics);
        };

    /// <summary>The errors, located; one the engine named by a URL's last segment, empty for a directory, is named <paramref name="name"/>.</summary>
    private static List<string> Errors(Diagnostics diagnostics, string name = null)
    {
        var errors = new List<string>();
        foreach (Diagnostic diagnostic in diagnostics)
        {
            if (diagnostic.Severity == DiagnosticSeverity.Error)
                errors.Add(name != null && diagnostic.Location.Source.Length == 0 ? (diagnostic with { Location = diagnostic.Location with { Source = name } }).ToString() : diagnostic.ToString());
        }
        return errors;
    }

    /// <summary>
    /// As a view (and in tests, with no window): the page parsed off the UI thread, and its sheets (with their imports and
    /// fonts) and images fetched for the mirror's synchronous reads.
    /// </summary>
    internal static Task<PreparedPage> Prepare(WebNetwork network, Uri url, string markup, CancellationToken cancellation)
        => Prepare(network, url, c => PageParser.ParseAsync(url, markup, NameOf(url), scripts: null, c), cancellation);

    /// <summary>As <see cref="Prepare(WebNetwork, Uri, string, CancellationToken)"/>, the page an HTML response's body as it arrives.</summary>
    internal static Task<PreparedPage> Prepare(WebNetwork network, PageResponse response, CancellationToken cancellation)
        => Prepare(network, response.Url, c => PageParser.ParseAsync(response, NameOf(response.Url), scripts: null, c), cancellation);

    private static Task<PreparedPage> Prepare(WebNetwork network, Uri url, Func<CancellationToken, Task<Document>> parse, CancellationToken cancellation) => Task.Run(async () =>
    {
        Document document = await parse(cancellation);
        var resources = new PageResources(network, url);
        await Prefetch(document, url.AbsoluteUri, resources).WaitAsync(cancellation);
        return new PreparedPage(url, TitleOf(document), Refused: false, [], new Prepared(document, resources, null));
    }, cancellation);

    /// <summary>What <see cref="Show"/> shows: the parsed document and the page's port; in a window the engine's view of it, made.</summary>
    internal sealed record Prepared(Document Document, PageResources Resources, DocumentView View);

    public string Show(PreparedPage page)
    {
        if (_mirror == null)
            Attach();
        if (_mirror == null && _frames == null)
            throw new PageLoadException("The browser's window has no page yet.");
        var prepared = (Prepared)page.Content;
        var diagnostics = new Diagnostics();
        string location = page.Url.AbsoluteUri;
        PageDocument shown;
        if (_mirror != null)
        {
            // As a view the host styles and lays the document out: only the document is made here.
            shown = new PageDocument(page.Url, prepared.Document, ScriptsOf(prepared.Document), null);
        }
        else
        {
            DocumentView view = prepared.View ?? throw new PageLoadException($"{location}: the page was prepared for a view, not a window.");
            shown = new PageDocument(page.Url, view.Document, ScriptsOf(view.Document), view)
            {
                Interaction = () => _frameElement is { } frame ? _frames?.InteractionOf(frame) : null,
            };
        }
        _scripts.DocumentLoaded(shown);
        string source = SourcePrefix + ++_next;
        foreach (Entry stale in _pending.Values)
            Unload(stale);
        _pending.Clear();
        _pending[source] = _latest = new Entry(shown, prepared.Resources);
        return source;
    }

    private DocumentView Resolve(Element frame, string source)
    {
        if (Pick(source) is { } entry)
        {
            _frameElement = frame;
            return entry.Page.View;
        }
        return _shown == null && !source.StartsWith(SourcePrefix, StringComparison.Ordinal) ? _before?.Invoke(frame, source) : null;
    }

    /// <summary>As a view: the document the frame shows, which the view's mirror mirrors into the host's page.</summary>
    private MirrorFrameDocument ResolveAsView(Element frame, string source)
        => Pick(source) is { } entry ? entry.Frame ??= new MirrorFrameDocument(entry.Page.Document, entry.Page.Url.AbsoluteUri, entry.Resources) : null;

    /// <summary>
    /// The document the frame shows for <paramref name="source"/>: a new one <see cref="Show"/> named, else the one shown,
    /// for its own source or a link followed in it (a link to another document is told to the browser); null before any.
    /// </summary>
    private Entry Pick(string source)
    {
        if (_pending.Remove(source, out Entry next))
        {
            if (_shown != null)
                Unload(_shown);
            _shown = next;
            return next;
        }
        if (_shown == null || source.StartsWith(SourcePrefix, StringComparison.Ordinal))
            return _shown;
        if (Uri.TryCreate(source, UriKind.Absolute, out Uri url) && !(url.Fragment.Length > 0 && SameDocument(url, _shown.Page.Url)))
            LinkFollowed?.Invoke(url);
        return _shown;
    }

    private static bool SameDocument(Uri a, Uri b) => string.Equals(a.GetLeftPart(UriPartial.Query), b.GetLeftPart(UriPartial.Query), StringComparison.Ordinal);

    /// <summary>The stylesheets the document links (with their imports and fonts) and its images, fetched at once.</summary>
    private static async Task Prefetch(Document document, string location, PageResources resources)
    {
        var fetches = new List<Task>();
        foreach (Element element in Elements(document))
        {
            if (element.Tag == KnownAtoms.Link && element.GetAttribute(KnownAtoms.Href) is { Length: > 0 } href && IsStylesheet(element))
                fetches.Add(PrefetchSheet(href, location, resources, depth: 0));
            else if (element.Tag == KnownAtoms.Img && element.GetAttribute(KnownAtoms.Src) is { Length: > 0 } src && !src.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                fetches.Add(resources.PrefetchAsync(src, location));
        }
        await Task.WhenAll(fetches);
    }

    private static async Task PrefetchSheet(string href, string location, PageResources resources, int depth)
    {
        await resources.PrefetchAsync(href, location);
        string at = resources.Locate(href, location);
        byte[] bytes;
        try
        {
            bytes = resources.Load(href, location);
        }
        catch (IOException)
        {
            return;
        }
        CssStyleSheet sheet = CssStyleSheet.Parse(Encoding.UTF8.GetString(bytes), NameOf(new Uri(at)), CssOrigin.Author, new AtomTable(), new Diagnostics(), at);
        var fetches = new List<Task>();
        if (depth < 4)
        {
            foreach (string import in sheet.Imports)
                fetches.Add(PrefetchSheet(import, at, resources, depth + 1));
        }
        foreach (CssFontFace face in sheet.FontFaces)
        {
            foreach (CssFontSource font in face.Sources)
            {
                if (!font.IsLocal)
                    fetches.Add(resources.PrefetchAsync(font.Url, at));
            }
        }
        await Task.WhenAll(fetches);
    }

    private static bool IsStylesheet(Element link)
        => link.GetAttribute(KnownAtoms.Rel) is { } rel && rel.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("stylesheet", StringComparer.OrdinalIgnoreCase);

    private static string TitleOf(Document document)
    {
        foreach (Element element in Elements(document))
        {
            if (element.Tag == KnownAtoms.Title)
                return string.Join(' ', element.TextContent.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)) is { Length: > 0 } title ? title : null;
        }
        return null;
    }

    private static List<Element> ScriptsOf(Document document) => Elements(document).Where(element => element.Tag == KnownAtoms.Script).ToList();

    /// <summary>The document's elements in tree order.</summary>
    private static IEnumerable<Element> Elements(ParentNode root)
    {
        for (Element child = root.FirstElementChild; child != null; child = child.NextElementSibling)
        {
            yield return child;
            foreach (Element descendant in Elements(child))
                yield return descendant;
        }
    }

    private static string NameOf(Uri url) => Path.GetFileName(url.AbsolutePath) is { Length: > 0 } name ? name : url.Host;

    /// <summary>A document no longer shown: its scripts told, its loads still on their way ended.</summary>
    private void Unload(Entry entry)
    {
        _scripts.DocumentUnloaded(entry.Page);
        entry.Resources.Cancel();
        if (entry.Page.View?.Sheets?.Resources is FetchedResources fetched)
            fetched.Cancel();
    }

    public void Dispose()
    {
        if (_shown != null)
            Unload(_shown);
        foreach (Entry pending in _pending.Values)
            Unload(pending);
        _pending.Clear();
        _shown = null;
        if (_frames != null)
            _frames.Resolver = _before;
        if (_mirror != null && _mirror.FrameResolver == ResolveAsView)
            _mirror.FrameResolver = null;
    }
}
