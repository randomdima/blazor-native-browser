using System.Globalization;
using System.Runtime.CompilerServices;
using BlazorNative.Browser.Web.Dom;
using BlazorNative.Browser.Web.Network;
using BlazorNative.Browser.Web.Scripting;
using BlazorNative.Components;
using BlazorNative.Dom;
using BlazorNative.Html;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// The browser's JavaScript (Browser-Plan WP1): a <see cref="PageScripting"/> per document the parser begins, its external
/// scripts fetched through the network layer, its <c>console</c> on stdout; once shown, its event loop on the UI thread
/// through the components' dispatcher and its animation frames through <see cref="UiWindow.RequestAnimationFrame"/>, so
/// they run before the frame is styled and laid out.
/// </summary>
/// <remarks>
/// The documents are held weakly until shown: one parsed but never shown (a navigation superseded while its view was
/// made) goes with its document. It is the frames' host too (<see cref="IFrameHost"/>, Jsfiddle-Plan JF4): a frame's
/// document is begun as a page's is, and shown in its <c>iframe</c> once the engine's view of it is made.
/// </remarks>
public sealed class PageScripts : IPageScripts, IFrameHost
{
    private readonly ConditionalWeakTable<Document, PageScripting> _pages = new ConditionalWeakTable<Document, PageScripting>();
    private readonly WebNetwork _network;
    private readonly Func<EventLoopHost> _host;
    private readonly Action<ConsoleLevel, string> _console;
    private readonly UiWindow _window;
    private readonly ConditionalWeakTable<Document, PageResources> _frameResources = new ConditionalWeakTable<Document, PageResources>();

    public PageScripts(WebNetwork network, UiWindow window)
        : this(network, () => EventLoopHost.Of(SynchronizationContext.Current ?? throw new InvalidOperationException("a page is shown on the UI thread, under its dispatcher"),
            callback => window.RequestAnimationFrame(callback), callback => AfterUpdates(window, callback)), (level, text) => Console.WriteLine($"browser: console.{level.ToString().ToLowerInvariant()}: {text}"))
        => _window = window;

    /// <summary>
    /// <paramref name="callback"/> after each update of the window's page, which brings the tabs' frames up to date too
    /// (<see cref="BlazorNative.App.UiPage.AfterUpdate"/>), until disposed; null shown as a view, where the host lays the page out.
    /// </summary>
    private static IDisposable AfterUpdates(UiWindow window, Action callback)
    {
        if (window.Page is not { } page)
            return null;
        page.AfterUpdate += callback;
        return new Unsubscribe(() => page.AfterUpdate -= callback);
    }

    private sealed class Unsubscribe(Action remove) : IDisposable
    {
        public void Dispose() => remove();
    }

    /// <summary>For tests: the host a shown page's loop runs on, asked for on its thread, and where the console goes.</summary>
    internal PageScripts(WebNetwork network, Func<EventLoopHost> host, Action<ConsoleLevel, string> console)
        => (_network, _host, _console) = (network, host, console);

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Document, PageImages> _images = new System.Runtime.CompilerServices.ConditionalWeakTable<Document, PageImages>();

    public bool RunsScripts => true;

    public INavigable Navigable { get; set; }

    public PageScripting Begin(Uri url, HtmlDocumentParser parser) => Begin(url, parser, Navigable);

    private PageScripting Begin(Uri url, HtmlDocumentParser parser, INavigable navigable)
        => Begin(url, parser, new ScriptEnvironment { FetchScript = FetchAsync, Console = _console, Navigable = navigable, Frames = this });

    /// <summary>A page's or a frame's document begun: its scripting over <paramref name="environment"/> with a fetcher of its own, which shares its images with the engine's port.</summary>
    private PageScripting Begin(Uri url, HtmlDocumentParser parser, ScriptEnvironment environment)
    {
        var images = new PageImages(_network, url);
        var fetcher = new NetworkFetcher(_network) { Images = images };
        var scripting = new PageScripting(url, parser, environment with { Fetcher = fetcher });
        _pages.AddOrUpdate(parser.Document, scripting);
        _images.AddOrUpdate(parser.Document, images);
        if (Environment.GetEnvironmentVariable("BNB_PAGE_PROBE") is { Length: > 0 } probe)
            Probe(scripting, probe);
        lock (_realms)
        {
            _realms.RemoveAll(r => !r.TryGetTarget(out _));
            _realms.Add(new WeakReference<BlazorNative.Browser.JavaScript.Realm>(scripting.Realm));
        }
        return scripting;
    }

    /// <summary>
    /// <c>BNB_PAGE_PROBE=FILE.js[@SECONDS]</c> (Engineering-Notes, "Debugging"): the file's script run in every page, as a
    /// timer's string handler after SECONDS (10 by default), so what a page's own code swallows can be logged to the console.
    /// </summary>
    private static void Probe(PageScripting scripting, string probe)
    {
        int at = probe.LastIndexOf('@');
        double seconds = at > 0 && double.TryParse(probe[(at + 1)..], CultureInfo.InvariantCulture, out double s) ? s : 10;
        string source = File.ReadAllText(at > 0 ? probe[..at] : probe);
        scripting.Loop.Queue(() =>
        {
            if (scripting.Realm?.GlobalObject.Get("setTimeout").O is BlazorNative.Browser.JavaScript.JsFunction setTimeout)
                setTimeout.Call(BlazorNative.Browser.JavaScript.JsValue.Undefined, [new BlazorNative.Browser.JavaScript.JsValue(source), new BlazorNative.Browser.JavaScript.JsValue(seconds * 1000)]);
        });
    }

    private readonly List<WeakReference<BlazorNative.Browser.JavaScript.Realm>> _realms = new List<WeakReference<BlazorNative.Browser.JavaScript.Realm>>();

    /// <summary>The realms of the documents begun that are still alive (BR2's gate: closed tabs' realms must go).</summary>
    public int LiveRealms
    {
        get
        {
            lock (_realms)
                return _realms.Count(r => r.TryGetTarget(out _));
        }
    }

    /// <summary>The realms still alive of documents unloaded: what a page left keeps after a collection.</summary>
    internal int LeftRealmsAlive
    {
        get
        {
            var current = new HashSet<BlazorNative.Browser.JavaScript.Realm>();
            foreach (KeyValuePair<Document, PageScripting> page in _pages)
            {
                if (page.Value.Realm is { } realm)
                    current.Add(realm);
            }
            lock (_realms)
                return _realms.Count(r => r.TryGetTarget(out var realm) && !current.Contains(realm));
        }
    }

    /// <summary>
    /// Whether a page or frame shown and not unloaded has not reached its <c>load</c> event yet, or animates by script
    /// (an animation frame callback waits); one parsed and never shown (superseded) does not count.
    /// </summary>
    internal bool AnyBusy
    {
        get
        {
            foreach (KeyValuePair<Document, PageScripting> page in _pages)
            {
                if (page.Value.Loop.Attached && (page.Value.ReadyState != "complete" || page.Value.Loop.Animating))
                    return true;
            }
            return false;
        }
    }

    /// <summary>When the person last pressed or typed in any page, in <see cref="System.Diagnostics.Stopwatch"/> ticks.</summary>
    internal long LastActivation
    {
        get
        {
            long last = long.MinValue;
            foreach (KeyValuePair<Document, PageScripting> page in _pages)
                last = Math.Max(last, page.Value.LastActivation);
            return last;
        }
    }

    /// <summary>When the person last gave any page any input, a pointer's move and the wheel too, as <see cref="LastActivation"/>.</summary>
    internal long LastInput
    {
        get
        {
            long last = long.MinValue;
            foreach (KeyValuePair<Document, PageScripting> page in _pages)
                last = Math.Max(last, page.Value.LastInput);
            return last;
        }
    }

    public IPageScripts ForTab() => new TabScripts(this);

    /// <summary>One tab's view of the scripts: its navigable, the rest the shared <see cref="PageScripts"/>'.</summary>
    private sealed class TabScripts(PageScripts shared) : IPageScripts
    {
        public bool RunsScripts => true;
        public INavigable Navigable { get; set; }
        public PageScripting Begin(Uri url, HtmlDocumentParser parser) => shared.Begin(url, parser, Navigable);
        public void DocumentLoaded(PageDocument page) => shared.DocumentLoaded(page);
        public void DocumentUnloaded(PageDocument page) => shared.DocumentUnloaded(page);
        internal PageScripting Of(Document document) => shared.Of(document);
        internal PageImages ImagesOf(Document document) => PageScripts.ImagesOf(shared, document);
    }

    /// <summary>The image requests of <paramref name="document"/>'s page, which its engine's port shares; null for a document begun without scripts.</summary>
    internal static PageImages ImagesOf(IPageScripts scripts, Document document) => scripts switch
    {
        PageScripts shared => shared._images.TryGetValue(document, out PageImages images) ? images : null,
        TabScripts tab => tab.ImagesOf(document),
        _ => null,
    };

    /// <summary>The scripts of <paramref name="document"/> through a tab's view or the shared one.</summary>
    internal static PageScripting Of(IPageScripts scripts, Document document) => scripts switch
    {
        PageScripts shared => shared.Of(document),
        TabScripts tab => tab.Of(document),
        _ => null,
    };

    public void DocumentLoaded(PageDocument page)
    {
        if (!_pages.TryGetValue(page.Document, out PageScripting scripting))
            return;
        scripting.Shown(_host(), page.View, page.Interaction);
        if (scripting.Runs.Count > 0)
            Console.WriteLine(Describe(page.Url, scripting.Runs));
    }

    /// <summary>The scripts of a document the parser began and not yet unloaded.</summary>
    internal PageScripting Of(Document document) => _pages.TryGetValue(document, out PageScripting scripting) ? scripting : null;

    public void DocumentUnloaded(PageDocument page) => Unload(page.Document);

    private void Unload(Document document)
    {
        if (_frameResources.TryGetValue(document, out PageResources resources))
        {
            _frameResources.Remove(document);
            resources.Cancel();
        }
        if (_pages.TryGetValue(document, out PageScripting scripting))
        {
            _pages.Remove(document);
            _images.Remove(document);
            // The page's compiled scripts saved now, not after the cache's idle delay that a page left early never reaches (B9).
            if (scripting.Realm is { } realm)
                BlazorNative.Browser.JavaScript.Compiler.ScriptCompiler.PersistCodeCache(realm);
            scripting.Unload();
            scripting.Dispose();
        }
    }

    PageScripting IFrameHost.Begin(Uri url, HtmlDocumentParser parser, ScriptEnvironment environment) => Begin(url, parser, environment);

    void IFrameHost.Show(PageScripting parent, Element frame, PageScripting child, Action<BlazorNative.DocumentView, Func<BlazorNative.Interaction>> shown)
        => _ = ShowAsync(parent, frame, child, shown);

    void IFrameHost.Unloaded(PageScripting child)
    {
        if (_pages.TryGetValue(child.Document, out PageScripting known) && known == child)
            Unload(child.Document);
        else
        {
            child.Unload();
            child.Dispose();
        }
    }

    /// <summary>
    /// A frame's document shown (Tech-Debt B4 closed): its sheets and fonts fetched, the engine's view of it made on the UI
    /// thread, then given to its <c>iframe</c> in the parent's view (<see cref="PageFrames"/>). A page with no view of its
    /// own (as an os.net desktop tab, its document mirrored) runs its frames' scripts but draws none.
    /// </summary>
    private async Task ShowAsync(PageScripting parent, Element frame, PageScripting child, Action<BlazorNative.DocumentView, Func<BlazorNative.Interaction>> shown)
    {
        if (_window?.Page is not { } windowPage || parent.View is not { } host)
        {
            shown(null, null);
            return;
        }
        var resources = new PageResources(_network, child.Url) { Images = ImagesOf(this, child.Document) };
        _frameResources.AddOrUpdate(child.Document, resources);
        BlazorNative.DocumentView view;
        try
        {
            await NativeContentArea.PrefetchAsync(child.Document, child.Url.AbsoluteUri, resources);
            view = await BlazorNative.DocumentLoader.LoadAsync(child.Url.AbsoluteUri, child.Document, windowPage.Text, resources, new BlazorNative.Diagnostics());
        }
        catch (Exception e) when (e is OperationCanceledException or IOException)
        {
            return;
        }
        if (child.IsUnloaded || view == null)
        {
            resources.Cancel();
            return;
        }
        PageFrames.Show(host, frame, view, _window);
        shown(view, () => host.Frames.InteractionOf(frame));
    }

    /// <summary>One line for a page's scripts so far: how many, their time, and the first's compile and run.</summary>
    internal static string Describe(Uri url, IReadOnlyList<ScriptRun> runs)
    {
        ScriptRun first = runs[0];
        double total = runs.Sum(r => r.CompileMs + r.RunMs);
        int failed = runs.Count(r => r.Failed);
        return string.Create(CultureInfo.InvariantCulture,
            $"browser: scripts {url}: {runs.Count} run in {total:F1} ms{(failed > 0 ? $", {failed} failed" : "")}; the first compiled in {first.CompileMs:F2} ms and ran in {first.RunMs:F2} ms");
    }

    /// <summary>An external script through the network layer as the page's request, decoded (a BOM, the response's charset, the element's, else UTF-8).</summary>
    private async Task<string> FetchAsync(ScriptRequest script, CancellationToken cancellation)
    {
        var request = new WebRequest(script.Url)
        {
            Destination = RequestDestination.Script,
            Initiator = Origin.Of(script.Document),
            Referrer = script.Document,
            TopLevel = script.Document,
        };
        using WebResponse response = await _network.FetchAsync(request, cancellation).ConfigureAwait(false);
        if (!response.IsSuccess)
            throw new IOException($"HTTP {response.Status}");
        byte[] body = await response.ReadAllAsync(cancellation).ConfigureAwait(false);
        return Decode(body, response.Charset, script.Charset);
    }

    internal static string Decode(byte[] body, string transport, string element)
    {
        ReadOnlySpan<byte> bytes = body;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            return System.Text.Encoding.UTF8.GetString(bytes[3..]);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
            return System.Text.Encoding.Unicode.GetString(bytes[2..]);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
            return System.Text.Encoding.BigEndianUnicode.GetString(bytes[2..]);
        System.Text.Encoding encoding = (transport != null ? HtmlEncodings.FromLabel(transport) : null)?.Encoding
            ?? (element != null ? HtmlEncodings.FromLabel(element) : null)?.Encoding
            ?? System.Text.Encoding.UTF8;
        return encoding.GetString(bytes);
    }
}
