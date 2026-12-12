using System.Text;
using BlazorNative.Browser.App.Model;
using BlazorNative.Components;
using BlazorNative.Css;
using BlazorNative.Dom;
using BlazorNative.Parsing;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// <see cref="IContentArea"/> on Blazor Native: the browser page's <c>iframe</c> shows documents this resolves its
/// <c>src</c> to (the engine's <see cref="FrameResolver"/>, Mirror-Plan N1), each loaded by the engine's
/// <see cref="DocumentLoader"/> through the page's <see cref="PageResources"/>.
/// </summary>
/// <remarks>
/// <para>
/// A shown document's <c>src</c> is <c>browser-page:N</c>, a new N each time, so the frame resolves it anew. Any other
/// source the resolver is asked for is a link followed in the shown document (the engine's frame navigation, which hands
/// the resolver the link's absolute URL): the frame keeps its document and the browser is told; a link to a fragment of
/// the same document scrolls there, as the engine does on load.
/// </para>
/// <para>
/// The frame needs the page's own view, which a window has. An app run as a view of another app's page (os.net's desktop
/// tab) is rendered headless into a mirrored document that the host resolves frames for, and so cannot show one: Browser-Plan
/// §4.2 asks Blazor Native for a guest's content frames.
/// </para>
/// </remarks>
public sealed class NativeContentArea : IContentArea, IDisposable
{
    public const string SourcePrefix = "browser-page:";

    private readonly UiWindow _window;
    private readonly IPageLoader _loader;
    private readonly IPageScripts _scripts;
    private readonly bool _asView;
    private readonly Dictionary<string, PageDocument> _pending = new Dictionary<string, PageDocument>(StringComparer.Ordinal);
    private PageDocument _shown;
    private DocumentFrames _frames;
    private FrameResolver _before;
    private int _next;
    private readonly TaskCompletionSource _ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public NativeContentArea(UiWindow window, IPageLoader loader, IPageScripts scripts)
    {
        (_window, _loader, _scripts) = (window, loader, scripts);
        _asView = UiViewConnection.Current != null;
        if (_asView)
            _ready.SetResult();
        // A page rendered as a whole document is made after its first render, which makes this.
        if (window.Page != null)
            Attach();
        else if (!_asView)
            window.RequestAnimationFrame(_ => Attach());
    }

    public event Action<Uri> LinkFollowed;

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

    public Task<PreparedPage> PrepareAsync(Uri url, string markup, CancellationToken cancellation) => Prepare(_loader, url, markup, cancellation);

    /// <summary><see cref="PrepareAsync"/>, which needs no window.</summary>
    internal static Task<PreparedPage> Prepare(IPageLoader loader, Uri url, string markup, CancellationToken cancellation) => Task.Run(async () =>
    {
        var diagnostics = new Diagnostics();
        Document document = MarkupParser.Parse(markup, NameOf(url), new AtomTable(), diagnostics);
        var errors = new List<string>();
        foreach (Diagnostic diagnostic in diagnostics)
        {
            if (diagnostic.Severity == DiagnosticSeverity.Error)
                errors.Add(diagnostic.ToString());
        }
        if (document == null)
            return new PreparedPage(url, null, Refused: true, errors, null);
        var resources = new PageResources(loader);
        await Prefetch(document, url.AbsoluteUri, resources).WaitAsync(cancellation);
        return new PreparedPage(url, TitleOf(document), Refused: false, errors, new Prepared(markup, resources));
    }, cancellation);

    /// <summary>What <see cref="Show"/> loads: the markup, and its resources fetched.</summary>
    internal sealed record Prepared(string Markup, PageResources Resources);

    public string Show(PreparedPage page)
    {
        if (_asView)
            throw new PageLoadException("The browser runs as a view of another app's page (a desktop tab), whose frames that app resolves: Blazor Native does not yet let a view show documents of its own in a frame (Browser-Plan §4.2).");
        Attach();
        if (_frames == null)
            throw new PageLoadException("The browser's window has no page yet.");
        var prepared = (Prepared)page.Content;
        var diagnostics = new Diagnostics();
        string location = page.Url.AbsoluteUri;
        DocumentView view = DocumentLoader.Load(location, prepared.Markup, _window.Page.Text, prepared.Resources, diagnostics)
            ?? throw new PageLoadException($"{location}: the parser refused the document it had accepted.");
        var shown = new PageDocument(page.Url, view.Document, ScriptsOf(view.Document), view);
        _scripts.DocumentLoaded(shown);
        string source = SourcePrefix + ++_next;
        foreach (PageDocument stale in _pending.Values)
            _scripts.DocumentUnloaded(stale);
        _pending.Clear();
        _pending[source] = shown;
        return source;
    }

    private DocumentView Resolve(Element frame, string source)
    {
        if (_pending.Remove(source, out PageDocument next))
        {
            if (_shown != null)
                _scripts.DocumentUnloaded(_shown);
            _shown = next;
            return next.View;
        }
        if (source.StartsWith(SourcePrefix, StringComparison.Ordinal))
            return _shown?.View;
        if (_shown == null)
            return _before?.Invoke(frame, source);
        if (Uri.TryCreate(source, UriKind.Absolute, out Uri url))
        {
            if (url.Fragment.Length > 0 && SameDocument(url, _shown.Url))
                return _shown.View;
            LinkFollowed?.Invoke(url);
        }
        return _shown.View;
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

    public void Dispose()
    {
        if (_shown != null)
            _scripts.DocumentUnloaded(_shown);
        foreach (PageDocument pending in _pending.Values)
            _scripts.DocumentUnloaded(pending);
        _pending.Clear();
        _shown = null;
        if (_frames != null)
            _frames.Resolver = _before;
    }
}
