using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>What the bindings need from the page that holds them (the browser's scripting, or a test's).</summary>
public interface IDomHost
{
    /// <summary>The page's own document; the bindings' other documents (DOMParser's, createHTMLDocument's) have no page.</summary>
    Document Document { get; }

    Uri Url { get; }

    /// <summary><c>loading</c>, <c>interactive</c> or <c>complete</c>.</summary>
    string ReadyState { get; }

    /// <summary><c>document.write</c> at the parser's insertion point: false when there is none.</summary>
    bool Write(string text);

    /// <summary>The <c>script</c> element running, or null.</summary>
    Element CurrentScript { get; }

    /// <summary>The page's view once it is shown, which layout and geometry come from; null before, and for a page never shown.</summary>
    BlazorNative.DocumentView View { get; }

    /// <summary>Moves the focus through the page's interaction; false when the page has none (not shown).</summary>
    bool Focus(Element element);

    void Blur(Element element);

    /// <summary>The focused element of the page's interaction, or null.</summary>
    Element Focused { get; }

    /// <summary>"Report the exception" (HTML §8.1.6.3): a listener's or handler's exception, after which dispatch goes on.</summary>
    void ReportException(Exception e);

    /// <summary>Queues a task on the page's event loop (HTML §8.1.7.1, a global task).</summary>
    void QueueTask(Action task);

    /// <summary>
    /// Queues <paramref name="task"/> once the page's next frame was rendered, behind the tasks waiting then: where an idle
    /// period may start (Cooperative Scheduling of Background Tasks §5.4). At once for a host with no frames.
    /// </summary>
    void QueueTaskAfterFrame(Action task) => QueueTask(task);

    /// <summary>The navigable the page is shown in; null for none.</summary>
    INavigable Navigable { get; }

    /// <summary>Scrolls <paramref name="target"/> to the top of the view and makes it the <c>:target</c>, or scrolls the view to its top for null.</summary>
    void RevealFragment(Element target);

    /// <summary>What fetches for the page's <c>fetch</c> and <c>XMLHttpRequest</c>; null for none (they fail as network errors).</summary>
    IFetcher Fetcher => null;

    /// <summary>Starts a dedicated worker (HTML §10.2.6's "run a worker") on a thread of its own; null when the page has no scripting to run one.</summary>
    IWorkerAgent StartWorker(WorkerStart start) => null;

    /// <summary>
    /// A rendering update is wanted (an observation began): the page's loop asks for a frame and runs the rendering steps
    /// (<see cref="RenderingObservers.Update"/>) after each update of its view; nothing for a page with no loop.
    /// </summary>
    void RequestRendering()
    {
    }

    /// <summary>"Report the exception" for an error the platform raises with a message only (the resize observers' loop limit): an <c>ErrorEvent</c> at the window, then the console unless canceled.</summary>
    void ReportError(string message)
    {
    }

    /// <summary>A warning for the page's console (a control that failed validation).</summary>
    void Warn(string message)
    {
    }

    /// <summary>The URL of the document the page was navigated from (<c>document.referrer</c>); null for none.</summary>
    Uri Referrer => null;

    /// <summary>Whose <c>localStorage</c> the page uses beside its origin (a profile, a test's isolation); null for the browser's one.</summary>
    object StoragePartition => null;

    /// <summary>The page's nested navigables and its own place among a tab's frames; null for a page with none.</summary>
    IFrames Frames => null;

    /// <summary>
    /// "Prepare the script element" (HTML §4.12.1.1) for a script element of the page's document that the bindings
    /// connected, gave children or a <c>src</c> (<see cref="HTMLScriptElementImpl"/>); nothing for a page that runs no script.
    /// </summary>
    void PrepareScript(Element script)
    {
    }

    /// <summary>
    /// The page's origin when its URL does not give it (an <c>about:blank</c> or <c>about:srcdoc</c> frame's is its
    /// creator's, HTML §7.1.4); null to take it from the URL.
    /// </summary>
    string Origin => null;
}

/// <summary>Per document: what the DOM keeps beside the engine's document (DOM §4.5).</summary>
public sealed class DocumentState
{
    public Uri Url = new Uri("about:blank");
    public string ContentType = "text/html";

    /// <summary>A document of the page; the others (DOMParser's, createHTMLDocument's) have no browsing context.</summary>
    public bool HasBrowsingContext;

    /// <summary>An HTML document (DOM §4.5's type): names are matched and made lower case; <c>new Document()</c> makes an XML one.</summary>
    public bool IsHtml = true;

    /// <summary><c>history.state</c>: the current entry's state, deserialized in this realm (HTML §7.4.3).</summary>
    public JsValue HistoryState = JsValue.Null;

    /// <summary><c>history.scrollRestoration</c>, kept per document rather than per entry.</summary>
    public string ScrollRestoration = "auto";
}

/// <summary>
/// The bindings in one realm (Browser-Plan §3.7): the interfaces' prototypes and interface objects, the window's event
/// target, each document's state, and the page's hooks. Made by the page's scripting with its realm.
/// </summary>
public sealed class DomRealm
{
    private readonly ConditionalWeakTable<Document, DocumentState> _documents = new ConditionalWeakTable<Document, DocumentState>();
    private readonly int[] _knownTags = new int[KnownAtoms.Count];
    private readonly ConditionalWeakTable<AtomTable, Dictionary<int, int>> _tags = new ConditionalWeakTable<AtomTable, Dictionary<int, int>>();

    private DomRealm(Realm realm, IDomHost host, bool worker)
    {
        IsWorker = worker;
        Realm = realm;
        Host = host;
        Global = realm.GlobalObject;
        Array.Fill(_knownTags, -1);
    }

    public Realm Realm { get; }
    public JsObject Global { get; }
    public IDomHost Host { get; }

    /// <summary>A dedicated worker's realm (HTML §10.2): its global a DedicatedWorkerGlobalScope, only what is exposed to workers installed.</summary>
    public bool IsWorker { get; }

    /// <summary>Its document is no longer fully active (unloaded: navigated away from, or its frame removed); set once.</summary>
    public bool Discarded
    {
        get => _discarded;
        set
        {
            _discarded = value;
            AnyDiscarded |= value;
        }
    }

    private bool _discarded;

    /// <summary>Whether any realm of the process was discarded: until then no callback's realm is looked for.</summary>
    private static volatile bool AnyDiscarded;

    /// <summary>
    /// Whether <paramref name="callback"/> may be called: DOM's "inner invoke" and HTML's event handler processing skip a
    /// callback whose realm's global is a window whose document is not fully active. A function's realm is its own; a
    /// callback object's is the realm whose %Object.prototype% ends its prototype chain, found without reading a property
    /// (a read of <c>handleEvent</c> here would be observable).
    /// </summary>
    public static bool MayCall(JsObject callback)
    {
        if (!AnyDiscarded)
            return true;
        if (callback is JsFunction f)
            return Of(f.Realm) is not { Discarded: true };
        JsObject root = callback;
        for (int depth = 0; depth < 64 && root is not ProxyObject && root.Shape.Proto is JsObject proto; depth++)
            root = proto;
        foreach (KeyValuePair<Realm, DomRealm> known in ByRealm)
        {
            if (known.Value.Discarded && known.Key.ObjectPrototype == root)
                return false;
        }
        return true;
    }

    /// <summary>A worker realm's own: its name, its end of the worker's port, how it closes; null in a window.</summary>
    public WorkerScope Worker;
    public InterfaceInfo[] Interfaces { get; } = new InterfaceInfo[InterfaceIds.Count];

    /// <summary>The window's listeners and handlers.</summary>
    public EventTargetData WindowEvents { get; } = new EventTargetData();

    /// <summary>The window's URL when it has no document (a worker-like shell global): what <c>location</c> reads there.</summary>
    public Uri WindowUrl;

    /// <summary><c>window.name</c>.</summary>
    public string WindowName = "";

    /// <summary><c>window.event</c>: the event being dispatched, or undefined.</summary>
    public JsValue CurrentEvent = JsValue.Undefined;

    /// <summary>The element focused by script when the page has no interaction (not shown, a test's page).</summary>
    internal Element ScriptFocus;

    /// <summary>When the person last gave the page an activation-triggering input (HTML §6.4.1: a key, a press), in <see cref="System.Diagnostics.Stopwatch"/> ticks.</summary>
    internal long ActivatedAt = long.MinValue;

    /// <summary>When the person last moved or pressed the pointer over the page, turned the wheel or used a key, in <see cref="System.Diagnostics.Stopwatch"/> ticks.</summary>
    internal long InputAt = long.MinValue;

    /// <summary>HTML's transient activation: an activation within the last 5 s, Chromium's duration; what <c>execCommand</c>'s copy and cut ask for.</summary>
    internal bool HasTransientActivation => ActivatedAt != long.MinValue && System.Diagnostics.Stopwatch.GetElapsedTime(ActivatedAt).TotalSeconds < 5;

    /// <summary>Elements whose click() is running (HTML's click in progress flag).</summary>
    internal readonly HashSet<Element> ClickInProgress = new HashSet<Element>();

    /// <summary>Checkboxes made indeterminate by script (§4.10.5.4); held weakly.</summary>
    internal readonly WeakSet<Element> Indeterminate = new WeakSet<Element>();

    /// <summary>Compiled <c>pattern</c> attributes by their text (null for one that does not compile).</summary>
    internal readonly Dictionary<string, JsObject> Patterns = new Dictionary<string, JsObject>(StringComparer.Ordinal);

    /// <summary>Wrappers made, for the measurements (Browser-Plan WP2's results).</summary>
    public long WrappersMade;

    /// <summary>The window's <c>localStorage</c> and <c>sessionStorage</c>, made on first use.</summary>
    internal StorageNative LocalStorage, SessionStorage;

    /// <summary>The window's <c>customElements</c>, made on first use.</summary>
    internal CustomElementRegistryNative CustomElements;

    /// <summary>The document's tree version and the definitions' count at the last scan for upgrades.</summary>
    internal (int Tree, int Definitions) UpgradedAt = (-1, -1);

    /// <summary>Selectors script asked for (querySelector, matches, closest), parsed once by their text; at most <see cref="SelectorCacheSize"/>.</summary>
    internal readonly Dictionary<string, BlazorNative.Css.Selector[]> Selectors = new Dictionary<string, BlazorNative.Css.Selector[]>(StringComparer.Ordinal);
    internal const int SelectorCacheSize = 256;

    /// <summary>The document's <c>fonts</c>, made on first use.</summary>
    internal FontFaceSetNative Fonts;

    /// <summary>The document's <c>adoptedStyleSheets</c>.</summary>
    internal CssStyleSheetNative[] AdoptedDocumentSheets = [];

    /// <summary>A worker's <c>location</c>, made on first use.</summary>
    internal WorkerLocationNative WorkerLocation;

    /// <summary>The window's idle request callbacks, made on first use.</summary>
    internal IdleCallbacks Idle;

    /// <summary>The window's resize and intersection observers, made at the first one.</summary>
    internal RenderingObservers Observers;

    /// <summary>The time origin (HR Time §4), on <see cref="System.Diagnostics.Stopwatch"/>'s clock: the window's sets it to its <c>performance</c>'s.</summary>
    public long TimeOrigin = System.Diagnostics.Stopwatch.GetTimestamp();

    /// <summary>The current high resolution time, <c>performance.now()</c>, in ms.</summary>
    public double Now() => System.Diagnostics.Stopwatch.GetElapsedTime(TimeOrigin).TotalMilliseconds;

    /// <summary>The mutation observers with records to deliver, and whether their microtask is queued (DOM §4.3.2).</summary>
    internal readonly HashSet<MutationObserverNative> PendingObservers = new HashSet<MutationObserverNative>();
    internal bool MutationMicrotaskQueued;

    /// <summary>What delays the page document's <c>load</c> event beside its scripts (HTML §8.4.1): its images still being fetched.</summary>
    internal int LoadDelays;

    /// <summary>Called on the page's loop when <see cref="LoadDelays"/> falls to 0: the page's scripting checks whether <c>load</c> is due.</summary>
    internal Action LoadDelaysEnded;

    /// <summary>The window's <c>location</c> and <c>history</c>, made on first use.</summary>
    internal LocationNative Location;
    internal ScreenNative Screen;
    internal HistoryNative History;

    /// <summary>The page's document's wrapper.</summary>
    public PlatformObject Document { get; private set; }

    /// <summary>Installs every interface on <paramref name="realm"/>'s global object, the window's prototype chain with them.</summary>
    public static DomRealm Install(Realm realm, IDomHost host, bool worker = false)
    {
        var dom = new DomRealm(realm, host, worker);
        ByRealm.AddOrUpdate(realm, dom);
        Bindings.InstallAll(dom);
        DOMExceptionImpl.Install(dom);
        WindowImpl.Install(dom);
        CSSStylePropertiesImpl.Install(dom);
        HTMLFormElementImpl.Install(dom);
        CssNamespace.Install(dom);
        HitTesting.Install(dom);
        if (host?.Document is { } document)
        {
            dom.StateOf(document).HasBrowsingContext = true;
            dom.StateOf(document).Url = host.Url;
            dom.Document = (PlatformObject)BlazorNative.Browser.Web.Dom.Host.Wrap(dom, document).O;
            StorageAreas.Register(dom);
        }
        return dom;
    }

    private static readonly ConditionalWeakTable<Realm, DomRealm> ByRealm = new ConditionalWeakTable<Realm, DomRealm>();

    /// <summary>
    /// The bindings of <paramref name="realm"/>; null for a realm with none. With <see cref="Realm.CurrentOrNull"/>, the
    /// incumbent's (HTML §8.1.3.5 approximated: the realm whose script runs, as calls into another realm's functions keep it).
    /// </summary>
    public static DomRealm Of(Realm realm) => realm != null && ByRealm.TryGetValue(realm, out DomRealm dom) ? dom : null;

    /// <summary>The document new nodes of the window's constructors (<c>new Text()</c>) belong to: the page's, else one of the realm's own.</summary>
    public Document CurrentDocument => Host?.Document ?? (_own ??= new Document(new AtomTable()));

    private Document _own;

    /// <summary>The atom table the realm's other documents share with the page's, so nodes move between them without their names interned again.</summary>
    public AtomTable Atoms => CurrentDocument.Atoms;

    private readonly WrappedNodes _wrapped = new WrappedNodes();

    internal void Wrapped(Node node) => _wrapped.Add(node);

    /// <summary>
    /// The page is gone: nothing of the engine's DOM may reach the realm any more (Memory-Plan ME6), so a node something
    /// still holds (the browser's history, Blazor Native's image store, a test) does not keep the page alive. Every tree
    /// that holds the document or a node the realm wrapped (removed subtrees, other documents' nodes), with its shadow trees
    /// and template contents, lets go of its wrappers and of the bindings' state kept beside its nodes (a mutation
    /// observer's transient registration is on nodes script never touched); the documents' states let go of
    /// <c>history.state</c>, the only script value they hold.
    /// </summary>
    /// <remarks>
    /// A node whose document is another live page's (adopted there) keeps its wrapper and state, whatever realm made them:
    /// that page still uses them, and a realm whose node it adopted lives as long as it holds that node. Any other node lets
    /// go of every wrapper, another realm's too, so the listeners another realm added on a node adopted into this document
    /// run no more (its node document is not fully active). The documents' states stay, so a document kept still has its
    /// URL; clearing their table would not even let them go at once, as a cleared
    /// <see cref="ConditionalWeakTable{TKey, TValue}"/> keeps its values alive through their dependent handles until its
    /// old container is finalized.
    /// </remarks>
    public void Detach()
    {
        Discarded = true;
        EndTimers();
        var live = new HashSet<Document>();
        foreach (KeyValuePair<Realm, DomRealm> known in ByRealm)
        {
            if (known.Value != this && !known.Value.Discarded && known.Value.Host?.Document is { } page)
                live.Add(page);
        }
        var roots = new HashSet<Node>();
        if (Host?.Document is { } document)
            roots.Add(document);
        foreach (Node node in _wrapped.TakeAll())
            roots.Add(RootOf(node));
        var walked = new HashSet<Node>();
        foreach (Node root in roots)
            DetachTree(root, live, walked);
        foreach (KeyValuePair<Document, DocumentState> known in _documents)
            known.Value.HistoryState = JsValue.Null;
    }

    private readonly HashSet<Timer> _timers = new HashSet<Timer>();
    private bool _timersEnded;

    /// <summary>Queues <paramref name="task"/> after <paramref name="milliseconds"/>, unless the realm's page or worker has gone by then.</summary>
    internal void QueueTaskAfter(long milliseconds, Action task)
    {
        lock (_timers)
        {
            if (_timersEnded)
                return;
            Timer timer = null;
            timer = new Timer(_ =>
            {
                lock (_timers)
                {
                    if (!_timers.Remove(timer))
                        return;
                }
                timer.Dispose();
                Host?.QueueTask(task);
            }, null, Timeout.Infinite, Timeout.Infinite);
            _timers.Add(timer);
            timer.Change(milliseconds, Timeout.Infinite);
        }
    }

    /// <summary>The page or worker has gone: its timers end, each of which would keep the realm until it fell due.</summary>
    public void EndTimers()
    {
        lock (_timers)
        {
            _timersEnded = true;
            foreach (Timer timer in _timers)
                timer.Dispose();
            _timers.Clear();
        }
        Realm.ForgetWaits();
    }

    /// <summary>The root of <paramref name="node"/>'s tree, through shadow hosts (a template's contents are a root of their own).</summary>
    private static Node RootOf(Node node)
    {
        while (true)
        {
            while (node.Parent != null)
                node = node.Parent;
            if (node is not ShadowRoot { Host: { } host })
                return node;
            node = host;
        }
    }

    private void DetachTree(Node root, HashSet<Document> live, HashSet<Node> walked)
    {
        if (!walked.Add(root))
            return;
        for (Node n = root; n != null; n = Tree.Next(n, root))
        {
            if (live.Contains(n as Document ?? n.Document))
                continue;
            n.HostData = null;
            ForgetState(n);
            if (n is Element e)
            {
                if (e.ShadowRoot is { } shadow)
                    DetachTree(shadow, live, walked);
                if (e.TemplateContent is { } content)
                    DetachTree(content, live, walked);
            }
        }
    }

    /// <summary>Drops what the bindings keep beside <paramref name="node"/> that can hold a realm: wrappers, callbacks, promises.</summary>
    private static void ForgetState(Node node)
    {
        Mutations.Forget(node);
        switch (node)
        {
            case Element e:
                BlazorNative.Browser.Web.Dom.CustomElements.Forget(e);
                AttrNative.Forget(e);
                HTMLImageElementImpl.Forget(e);
                HTMLCanvasElementImpl.Forget(e);
                FormSubmission.Forget(e);
                break;
            case ShadowRoot root:
                Shadows.Forget(root);
                break;
            case Document d:
                SelectionNative.Forget(d);
                break;
        }
    }

    public DocumentState StateOf(Document document) => _documents.GetValue(document, static _ => new DocumentState());

    /// <summary>
    /// The document's base URL (HTML §2.4.1): its first <c>base</c> with an <c>href</c>, parsed against the document's URL
    /// by the URL Standard's parser (its frozen base URL), else the document's URL.
    /// </summary>
    public BlazorNative.Browser.Web.Url.WebUrl BaseWebUrl(Document document)
    {
        var url = BlazorNative.Browser.Web.Url.WebUrl.Parse(StateOf(document).Url.AbsoluteUri);
        for (Element e = SelectorQuery.Next(document, document); e != null; e = SelectorQuery.Next(e, document))
        {
            if (e.Tag == KnownAtoms.Base && e.Namespace == ElementNamespace.Html && e.GetAttribute(KnownAtoms.Href) is { } href)
                return BlazorNative.Browser.Web.Url.WebUrl.Parse(href, url) is { } based && based.Scheme is not ("data" or "javascript") ? based : url;
        }
        // An about:blank or about:srcdoc frame document's fallback base URL is its parent's (§2.4.1).
        if (url?.Scheme == "about" && Host?.Document == document && Host.Frames?.Parent is { Host.Document: { } parent } container)
            return container.BaseWebUrl(parent);
        return url;
    }

    /// <summary>The base URL as .NET's <see cref="Uri"/>, for what the network and navigation take; the document's URL when .NET cannot represent it.</summary>
    public Uri BaseUrl(Document document) => BaseWebUrl(document)?.ToUri() ?? StateOf(document).Url;

    public void ReportException(Exception e)
    {
        if (Host != null)
            Host.ReportException(e);
    }

    /// <summary>The interface a node's wrapper implements: by its kind, and for an HTML element by its tag (webref's element table).</summary>
    public InterfaceInfo InterfaceOf(Node node) => Interfaces[node switch
    {
        Element e => ElementInterface(e),
        TextNode => InterfaceIds.Text,
        Comment => InterfaceIds.Comment,
        BlazorNative.Dom.Document => InterfaceIds.Document,
        ShadowRoot => InterfaceIds.ShadowRoot,
        DocumentFragment => InterfaceIds.DocumentFragment,
        DocumentType => InterfaceIds.DocumentType,
        _ => InterfaceIds.Node,
    }];

    private int ElementInterface(Element e)
    {
        if (e.Namespace == ElementNamespace.Svg)
            return Bindings.SvgElements.TryGetValue(e.Document.Atoms.Name(e.Tag), out int svg) ? svg : InterfaceIds.SVGElement;
        if (e.Namespace != ElementNamespace.Html)
            return InterfaceIds.Element;
        int tag = e.Tag;
        if (tag < _knownTags.Length)
        {
            int known = _knownTags[tag];
            if (known < 0)
                _knownTags[tag] = known = ByName(e.Document.Atoms.Name(tag));
            return known;
        }
        Dictionary<int, int> table = _tags.GetValue(e.Document.Atoms, static _ => new Dictionary<int, int>());
        if (!table.TryGetValue(tag, out int id))
            table[tag] = id = ByName(e.Document.Atoms.Name(tag));
        return id;
    }

    private static int ByName(string name)
    {
        if (Bindings.HtmlElements.TryGetValue(name, out int id))
            return id;
        // A valid custom element name is an HTMLElement (HTML §4.13.2); anything else unknown.
        return name.Contains('-') && name[0] is >= 'a' and <= 'z' ? InterfaceIds.HTMLElement : InterfaceIds.HTMLUnknownElement;
    }
}

/// <summary>Weak handles to nodes, kept with amortized pruning of the dead; the handles are freed with it.</summary>
internal sealed class WrappedNodes
{
    private WeakGCHandle<Node>[] _handles = new WeakGCHandle<Node>[64];
    private int _count;

    public void Add(Node node)
    {
        if (_count == _handles.Length)
            Prune();
        _handles[_count++] = new WeakGCHandle<Node>(node);
    }

    /// <summary>The nodes still alive; the handles are freed.</summary>
    public List<Node> TakeAll()
    {
        var nodes = new List<Node>();
        for (int i = 0; i < _count; i++)
        {
            if (_handles[i].TryGetTarget(out Node node))
                nodes.Add(node);
            _handles[i].Dispose();
        }
        _count = 0;
        return nodes;
    }

    /// <summary>Frees the dead nodes' handles, and grows when more than half are alive, so an add costs O(1) amortized.</summary>
    private void Prune()
    {
        int alive = 0;
        for (int i = 0; i < _count; i++)
        {
            if (_handles[i].TryGetTarget(out _))
                _handles[alive++] = _handles[i];
            else
                _handles[i].Dispose();
        }
        Array.Clear(_handles, alive, _count - alive);
        _count = alive;
        if (alive > _handles.Length / 2)
            Array.Resize(ref _handles, _handles.Length * 2);
    }

    ~WrappedNodes()
    {
        for (int i = 0; i < _count; i++)
            _handles[i].Dispose();
    }
}

/// <summary>A set that does not keep its members alive.</summary>
public sealed class WeakSet<T> where T : class
{
    private readonly ConditionalWeakTable<T, object> _table = new ConditionalWeakTable<T, object>();

    public bool Contains(T item) => _table.TryGetValue(item, out _);
    public void Add(T item) => _table.AddOrUpdate(item, null);
    public void Remove(T item) => _table.Remove(item);
}
