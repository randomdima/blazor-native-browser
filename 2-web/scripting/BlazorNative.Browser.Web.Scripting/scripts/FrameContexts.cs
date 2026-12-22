using System.Text;
using Ascii = BlazorNative.Browser.Web.Dom.Ascii;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.Web.Dom;
using BlazorNative.Browser.Web.Url;
using BlazorNative.Dom;
using BlazorNative.Html;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>
/// A page's nested navigables (HTML §7.3.1, §4.8.5; Jsfiddle-Plan JF4): a <see cref="FrameContext"/> per <c>iframe</c>
/// connected in its document, made when the bindings insert one, when the parser's are found (at each script and at the
/// parse's end, as the parser tells nothing of the elements it makes) or when script asks for one; the page's own place in
/// its tab's tree of them; and the window's indexed and named properties for its frames.
/// </summary>
internal sealed class FrameContexts(PageScripting page, FrameContext own) : IFrames
{
    /// <summary>How deep frames nest (Blazor Native's <c>DocumentFrames.MaxDepth</c>): a page that frames itself stops here.</summary>
    private const int MaxDepth = 16;

    private readonly Dictionary<Element, FrameContext> _contexts = new Dictionary<Element, FrameContext>();
    private readonly List<FrameContext> _ordered = new List<FrameContext>();
    private readonly HashSet<string> _named = new HashSet<string>(StringComparer.Ordinal);
    private int _scannedTree = -1, _indexed;
    private bool _disposed;

    /// <summary>The navigable whose active document the page is, when it is a frame's; null for a top-level page.</summary>
    public FrameContext Own { get; } = own;

    private PageScripting TopPage
    {
        get
        {
            PageScripting p = page;
            while (p.Frames.Own is { } c)
                p = c.Parent;
            return p;
        }
    }

    private int Depth
    {
        get
        {
            int depth = 0;
            for (FrameContext c = Own; c != null; c = c.Parent.Frames.Own)
                depth++;
            return depth;
        }
    }

    public DomRealm RealmOf(Element frame) => Ensure(frame)?.Active?.Dom;

    public int Count
    {
        get
        {
            Sync();
            return _ordered.Count;
        }
    }

    public DomRealm At(int index)
    {
        Sync();
        return index >= 0 && index < _ordered.Count ? _ordered[index].Active?.Dom : null;
    }

    public DomRealm Parent => Own?.Parent.Dom;

    public DomRealm Top => TopPage.Dom;

    public Element FrameElement => Own?.Element;

    public DomRealm Choose(string target)
    {
        switch (Ascii.Lower(target))
        {
            case "_parent":
                return Parent ?? page.Dom;
            case "_top":
                return Top;
            case "_blank":
                return null;
        }
        return Find(TopPage, target)?.Active?.Dom;
    }

    /// <summary>"Find a navigable by target name": the tab's frames in tree order, each before its own.</summary>
    private static FrameContext Find(PageScripting page, string name)
    {
        page.Frames.Sync();
        foreach (FrameContext c in page.Frames._ordered)
        {
            if (c.Active is not { } active)
                continue;
            if (active.Dom?.WindowName == name)
                return c;
            if (Find(active, name) is { } nested)
                return nested;
        }
        return null;
    }

    public void Inserted(Element frame) => Ensure(frame, inserted: true);

    public void Removed(Element frame)
    {
        if (!_contexts.Remove(frame, out FrameContext context))
            return;
        _ordered.Remove(context);
        context.Discard();
        _scannedTree = -1;
        UpdateWindowProperties();
    }

    public void AttributeChanged(Element frame, string name)
    {
        if (!_contexts.TryGetValue(frame, out FrameContext context))
        {
            Ensure(frame);
            return;
        }
        if (name == "name")
            context.Rename(frame.GetAttribute(KnownAtoms.Name) ?? "");
        else
            context.ProcessAttributes(initial: false);
    }

    /// <summary>The navigable of <paramref name="frame"/>, made (the initial <c>about:blank</c> document, then its attributes processed) if it is a connected iframe of the page that has none.</summary>
    /// <param name="inserted">Made by the element's insertion steps, where an initial <c>about:blank</c>'s <c>load</c> fires at once; made later (a scan, a read of <c>contentWindow</c>), it is queued, as script may be reading a property.</param>
    private FrameContext Ensure(Element frame, bool inserted = false)
    {
        if (_contexts.TryGetValue(frame, out FrameContext known))
            return known;
        if (_disposed || !frame.IsConnected || frame.Document != page.Document || !Frames.IsFrame(frame) || Depth >= MaxDepth)
            return null;
        Frames.Any = true;
        var context = new FrameContext(page, frame);
        _contexts.Add(frame, context);
        _scannedTree = -1;
        context.Start(inserted);
        return context;
    }

    /// <summary>The page's frames in tree order, the parser's new ones made: looked for only when the document's tree changed since.</summary>
    public void Sync()
    {
        Document document = page.Document;
        if (_disposed || document.TreeVersion == _scannedTree)
            return;
        var ordered = new List<FrameContext>();
        for (Node n = document.FirstChild; n != null; n = Tree.Next(n, document))
        {
            if (n is Element e && Frames.IsFrame(e) && Ensure(e) is { } context)
                ordered.Add(context);
        }
        if (ordered.Count != _contexts.Count)
        {
            foreach (Element gone in _contexts.Keys.Where(e => !e.IsConnected || e.Document != document).ToList())
            {
                _contexts.Remove(gone, out FrameContext context);
                context.Discard();
            }
        }
        _ordered.Clear();
        _ordered.AddRange(ordered);
        _scannedTree = document.TreeVersion;
        UpdateWindowProperties();
    }

    /// <summary>A frame's active document or name changed: the window's named properties follow.</summary>
    public void Changed() => UpdateWindowProperties();

    /// <summary>
    /// The window's indexed properties (HTML §7.2.4's WindowProxy [[GetOwnProperty]], <c>window[0]</c>) and named ones for
    /// its frames' names (§7.2.2.3), as accessors on the global, a name only where no property of that name is reachable
    /// (no named properties object yet, Tech-Debt W22); a page's assignment replaces it with its value.
    /// </summary>
    private void UpdateWindowProperties()
    {
        if (page.Realm is not { } realm || page.Dom is not { } dom)
            return;
        JsObject window = dom.Global;
        for (int i = _indexed; i < _ordered.Count; i++)
        {
            int index = i;
            string key = Conversions.IndexToString((uint)i);
            if (!window.HasOwnProperty(key))
                realm.Getter(window, key, (_, _) => At(index)?.Global is { } w ? new JsValue(w) : JsValue.Undefined, flags: PropertyFlags.Configurable | PropertyFlags.Enumerable);
        }
        for (int i = _ordered.Count; i < _indexed; i++)
            window.Delete(Conversions.IndexToString((uint)i));
        _indexed = _ordered.Count;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (FrameContext c in _ordered)
        {
            if (c.Active?.Dom?.WindowName is { Length: > 0 } name)
                names.Add(name);
        }
        foreach (string stale in _named.Where(n => !names.Contains(n)).ToList())
        {
            _named.Remove(stale);
            window.Delete(stale);
        }
        foreach (string name in names)
        {
            if (_named.Contains(name) || window.HasProperty(name))
                continue;
            _named.Add(name);
            realm.Getter(window, name, (_, _) => Named(name) is { } w ? new JsValue(w) : JsValue.Undefined, (_, a) =>
            {
                _named.Remove(name);
                window.Delete(name);
                window.CreateDataProperty(name, Realm.Arg(a, 0));
                return JsValue.Undefined;
            }, PropertyFlags.Configurable);
        }
    }

    private JsObject Named(string name)
    {
        Sync();
        return _ordered.FirstOrDefault(c => c.Active?.Dom?.WindowName == name)?.Active?.Dom?.Global;
    }

    /// <summary>The page is shown, its loop on its host: frames' documents waiting for it are shown and their navigations begin.</summary>
    public void PageShown()
    {
        Sync();
        foreach (FrameContext context in _contexts.Values.ToList())
            context.PageShown();
    }

    /// <summary>The page is gone: its frames' navigables destroyed with their documents.</summary>
    public void Dispose()
    {
        _disposed = true;
        foreach (FrameContext context in _contexts.Values.ToList())
            context.Discard();
        _contexts.Clear();
        _ordered.Clear();
    }
}

/// <summary>
/// An <c>iframe</c>'s content navigable (HTML §7.3.1, §4.8.5): its active document's scripting, the navigations that
/// replace it (its <c>src</c> or <c>srcdoc</c>, its <c>location</c>, a link's or a form's <c>target</c>), and the
/// element's <c>load</c> event, which delays its page's. A document is fetched through the page's fetcher, then parsed
/// and its scripts run on the page's host thread (<see cref="HostSynchronizationContext"/>), its event loop sharing the
/// page's microtask queue (<see cref="EventLoop"/>).
/// </summary>
/// <remarks>
/// It is its documents' navigable as script sees it: a navigation loads into the frame; the entries a document makes
/// (fragments, <c>pushState</c>) are its own, not the tab's joint session history. Until its page is shown, its
/// navigations and the showing of its document wait, as the page's scripts run off the host's thread then.
/// </remarks>
internal sealed class FrameContext(PageScripting parent, Element element) : INavigable
{
    private LocalNavigable _entries = new LocalNavigable();
    private (NavigationRequest Request, string Srcdoc)? _waiting;
    private CancellationTokenSource _loading;
    private PageScripting _initial;
    private int _generation;
    private bool _delaying, _presentWaits, _discarded;

    public PageScripting Parent { get; } = parent;

    public Element Element { get; } = element;

    /// <summary>The active document's scripting; null once the navigable is destroyed.</summary>
    public PageScripting Active { get; private set; }

    /// <summary>The navigable is made (§4.8.5's insertion steps): its initial <c>about:blank</c> document, then its attributes processed.</summary>
    public void Start(bool inserted)
    {
        var parser = new HtmlDocumentParser("about:blank");
        PageScripting blank = Begin(new Uri("about:blank"), parser);
        blank.Dom.WindowName = Element.GetAttribute(KnownAtoms.Name) ?? "";
        parser.Close();
        // An empty document has no script to wait for: parsed at once.
        blank.ParseAsync(CancellationToken.None).GetAwaiter().GetResult();
        blank.FinishParsingAsync(CancellationToken.None).GetAwaiter().GetResult();
        Active = _initial = blank;
        _entries = new LocalNavigable { Page = blank };
        Present(blank);
        ProcessAttributes(initial: true, inserted);
    }

    /// <summary>
    /// "Process the iframe attributes" (§4.8.5): <c>srcdoc</c>, else <c>src</c> parsed against the page's base URL;
    /// on the element's insertion with none (or <c>about:blank</c>) the initial document stays and the element's
    /// <c>load</c> fires, else an empty or unparsable one navigates to <c>about:blank</c>.
    /// </summary>
    /// <remarks>
    /// That <c>load</c> fires synchronously within the insertion (the iframe load event steps run directly), so a handler
    /// set after <c>appendChild</c>, before a <c>src</c> is given, hears only the navigated document's.
    /// </remarks>
    public void ProcessAttributes(bool initial, bool synchronousLoad = false)
    {
        if (Element.GetAttribute("srcdoc") is { } srcdoc)
        {
            Navigate(new NavigationRequest(new Uri("about:srcdoc")) { Referrer = Parent.Url }, srcdoc);
            return;
        }
        string src = Element.GetAttribute(KnownAtoms.Src);
        Uri url = string.IsNullOrEmpty(src) ? null : WebUrl.Parse(src, Parent.Dom.BaseWebUrl(Parent.Document))?.ToUri();
        if (url == null || url.AbsoluteUri == "about:blank")
        {
            if (initial && synchronousLoad)
                FireLoad();
            else if (initial)
            {
                // Queued only because the frame was found after its insertion, where the load would have fired before any
                // later script: a navigation started since (a srcdoc or src the page's script set) has its own load, and
                // this one, heard by a handler that script set, would run it against the blank document.
                int generation = _generation;
                Parent.Loop.Queue(() =>
                {
                    if (generation == _generation)
                        FireLoad();
                });
            }
            else
                Navigate(new NavigationRequest(new Uri("about:blank")) { Referrer = Parent.Url });
            return;
        }
        Navigate(new NavigationRequest(url) { Referrer = Parent.Url });
    }

    /// <summary>The <c>name</c> attribute changed: the navigable's target name, which is its window's name.</summary>
    public void Rename(string name)
    {
        if (Active?.Dom is { } dom)
            dom.WindowName = name;
        Parent.Frames.Changed();
    }

    // ---- INavigable: what the frame's documents navigate

    public int HistoryLength => _entries.HistoryLength;

    public void SetEntry(Uri url, object state, bool replace) => _entries.SetEntry(url, state, replace);

    public void Navigate(NavigationRequest request) => Navigate(request, srcdoc: null);

    public void Reload()
    {
        if (Active != null)
            Navigate(new NavigationRequest(Active.Url) { Referrer = Parent.Url });
    }

    public void Traverse(int delta) => _entries.Traverse(delta);

    /// <summary>
    /// "Navigate" (§7.4.2.2) the frame: a <c>javascript:</c> URL runs in its document; anything else replaces the
    /// document once the new one is fetched and parsed, a navigation still on its way given up. The page's <c>load</c>
    /// waits for it.
    /// </summary>
    private void Navigate(NavigationRequest request, string srcdoc)
    {
        if (_discarded)
            return;
        if (request.Url.Scheme == "javascript")
        {
            if (Active?.Dom is { } dom)
                Dom.Navigation.Navigate(dom, request.Url);
            return;
        }
        if (!_delaying && Parent.Dom is { } page)
        {
            _delaying = true;
            page.LoadDelays++;
        }
        _loading?.Cancel();
        _loading = null;
        _generation++;
        if (!Parent.Loop.Attached)
        {
            _waiting = (request, srcdoc);
            return;
        }
        Load(request, srcdoc);
    }

    private void Load(NavigationRequest request, string srcdoc)
    {
        var loading = _loading = new CancellationTokenSource();
        int generation = _generation;
        HostSynchronizationContext.Run(Parent.Loop.Host, () => LoadAsync(request, srcdoc, generation, loading.Token), e =>
        {
            // A defect of the browser's own code: reported as one, and the page's load no longer waits for the frame.
            Parent.Environment.Console(ConsoleLevel.Error, $"Uncaught (browser) {e?.GetType().Name} loading a frame's {request.Url}: {e?.Message}");
            Parent.Loop.Queue(() =>
            {
                if (generation == _generation)
                    EndDelay();
            });
        });
    }

    private async Task LoadAsync(NavigationRequest request, string srcdoc, int generation, CancellationToken cancellation)
    {
        Uri url = request.Url;
        byte[] body = [];
        string type = "text/html", charset = null;
        if (srcdoc != null)
            (body, charset) = (Encoding.UTF8.GetBytes(srcdoc), "utf-8");
        else if (url.Scheme != "about")
        {
            var fetch = new FetchRequest(url)
            {
                Method = request.Method,
                Body = request.Body?.Content,
                Headers = request.Body is { } sent ? [new KeyValuePair<string, string>("Content-Type", sent.MediaType)] : [],
                Client = request.Referrer ?? Parent.Url,
                Destination = "iframe",
                Mode = "navigate",
                Credentials = "include",
            };
            try
            {
                FetchResponse response = await DataUrls.Fetch(Parent.Environment.Fetcher, fetch, cancellation);
                (url, body) = (response.Url, response.Body ?? []);
                (type, charset) = ContentType(response.Headers);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                Parent.Environment.Console(ConsoleLevel.Warn, $"a frame's {url} failed to load: {e.Message}");
            }
        }
        if (generation != _generation || _discarded)
            return;
        var parser = new HtmlDocumentParser(NameOf(url)) { TransportCharset = charset };
        PageScripting next = Begin(url, parser);
        next.Dom.WindowName = Active?.Dom?.WindowName ?? Element.GetAttribute(KnownAtoms.Name) ?? "";
        if (IsHtml(type))
            parser.Append(body);
        else
            parser.Append(("<pre>" + System.Net.WebUtility.HtmlEncode(Decode(body, charset)) + "</pre>").AsSpan());
        parser.Close();
        Commit(next);
        try
        {
            await next.ParseAsync(cancellation);
            await next.FinishParsingAsync(cancellation);
        }
        catch (OperationCanceledException)
        {
            // Committed, so it stays active, its parse stopped, until the navigation that canceled it commits or the frame goes.
            return;
        }
        if (generation == _generation && !_discarded)
            Present(next);
    }

    /// <summary>
    /// The new document becomes the active one before its parser runs a script, as a navigation commits before its
    /// document is parsed (HTML's "finalize a cross-document navigation"): its scripts see themselves as the frame's <c>contentWindow</c>, so a message they
    /// post while loading has the <c>source</c> the parent compares with it. The old document is unloaded.
    /// </summary>
    private void Commit(PageScripting next)
    {
        PageScripting old = Active;
        Active = next;
        _entries = new LocalNavigable { Page = next };
        if (old != null)
            Unload(old);
        Parent.Frames.Changed();
    }

    /// <summary>The document shown in the frame (through the browser's <see cref="IFrameHost"/>), its loop on the page's host from then on.</summary>
    private void Present(PageScripting document)
    {
        if (!Parent.Loop.Attached)
        {
            _presentWaits = true;
            return;
        }
        _presentWaits = false;
        EventLoopHost host = Parent.Loop.Host;
        if (Parent.Environment.Frames is { } frames)
        {
            frames.Show(Parent, Element, document, (view, interaction) =>
            {
                if (document == Active && !_discarded)
                    document.Shown(host, view, interaction);
            });
        }
        else
            document.Shown(host);
    }

    /// <summary>The page is shown: what waited for it goes on.</summary>
    public void PageShown()
    {
        if (_presentWaits && Active != null)
            Present(Active);
        if (_waiting is { } waiting && !_discarded)
        {
            _waiting = null;
            Load(waiting.Request, waiting.Srcdoc);
        }
    }

    /// <summary>A document of the frame fired its <c>load</c>: the active one, navigated to, runs the iframe load event steps (§4.8.5) in the page.</summary>
    public void Loaded(PageScripting document)
    {
        if (document == Active && document != _initial && !_discarded)
            Parent.Loop.Queue(FireLoad);
    }

    private void FireLoad()
    {
        if (_discarded || Parent.Dom is not { } dom)
            return;
        try
        {
            EventTargetImpl.Dispatch(dom, Dom.Host.WrapperOf(dom, Element), EventImpl.Make(dom, new EventNative(), InterfaceIds.Event, "load"));
        }
        finally
        {
            EndDelay();
        }
    }

    private void EndDelay()
    {
        if (!_delaying)
            return;
        _delaying = false;
        if (Parent.Dom is { } dom && --dom.LoadDelays == 0)
            dom.LoadDelaysEnded?.Invoke();
    }

    /// <summary>The navigable is destroyed (its element removed, its page gone): its document unloaded, what it loads given up.</summary>
    public void Discard()
    {
        if (_discarded)
            return;
        _discarded = true;
        _loading?.Cancel();
        _generation++;
        EndDelay();
        if (Active is { } active)
        {
            Active = null;
            Unload(active);
        }
    }

    private void Unload(PageScripting document)
    {
        if (Parent.Environment.Frames is { } frames)
            frames.Unloaded(document);
        else
        {
            document.Unload();
            document.Dispose();
        }
    }

    /// <summary>A document's scripting: the page's environment, the frame its navigable, the browser's host making it as it makes a page's.</summary>
    private PageScripting Begin(Uri url, HtmlDocumentParser parser)
    {
        parser.Scripting = true;
        ScriptEnvironment environment = Parent.Environment with { Navigable = this, Referrer = Parent.Url, Frame = this };
        return environment.Frames?.Begin(url, parser, environment) ?? new PageScripting(url, parser, environment);
    }

    private static (string Type, string Charset) ContentType(IReadOnlyList<KeyValuePair<string, string>> headers)
    {
        string value = headers.FirstOrDefault(h => h.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase)).Value;
        if (string.IsNullOrEmpty(value))
            return ("text/html", null);
        string[] parts = value.Split(';');
        string charset = parts.Skip(1).Select(p => p.Trim()).FirstOrDefault(p => p.StartsWith("charset=", StringComparison.OrdinalIgnoreCase))?["charset=".Length..].Trim('"');
        return (Ascii.Lower(parts[0].Trim()), charset);
    }

    private static bool IsHtml(string type) => type is "text/html" or "application/xhtml+xml" or "image/svg+xml" or "application/xml" or "text/xml" || type.Length == 0;

    private static string Decode(byte[] body, string charset)
        => ((charset != null ? HtmlEncodings.FromLabel(charset) : null)?.Encoding ?? Encoding.UTF8).GetString(body);

    private static string NameOf(Uri url) => Path.GetFileName(url.AbsolutePath) is { Length: > 0 } name ? name : url.Host is { Length: > 0 } host ? host : url.AbsoluteUri;
}
