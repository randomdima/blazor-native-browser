using System.Diagnostics;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;
using BlazorNative.Browser.Web.Dom;
using BlazorNative.Dom;
using BlazorNative.Html;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>
/// One document's scripts (Browser-Plan WP1): a realm with the window's bindings, the document's event loop, and the
/// HTML standard's script processing over Blazor Native's parser (HTML §4.12.1.1 "prepare the script element", §13.2.6.4.8
/// and §13.2.7 "the end"): inline scripts run where the parser reaches them; external ones block the parser, wait for
/// its end (<c>defer</c>), or run when they arrive (<c>async</c>); <c>document.write</c> is parsed at the insertion point.
/// </summary>
/// <remarks>
/// <para>
/// The parser's flow drives it while the page is parsed, off the UI thread and before the page is shown:
/// <see cref="ParseAsync"/> runs the parser and, while it waits for a script or for the network
/// (<see cref="WhileWaitingAsync{T}"/>), the event loop's tasks; <see cref="FinishParsingAsync"/> runs the deferred
/// scripts and fires <c>DOMContentLoaded</c>. <see cref="Shown"/> then hands the loop to the UI thread, where it fires
/// <c>load</c> once the <c>async</c> scripts ran. <see cref="Dispose"/> lets the realm go with the document.
/// </para>
/// <para>
/// Module scripts and import maps wait for JS4's modules and are skipped; a classic script with <c>nomodule</c> runs, as in
/// a browser without modules. Script-blocking style sheets do not hold inline scripts (Tech-Debt W1).
/// </para>
/// </remarks>
public sealed class PageScripting : IDomHost, IDisposable
{
    private readonly HtmlDocumentParser _parser;
    private readonly ScriptEnvironment _environment;
    private readonly WindowGlobal _window;
    private readonly CancellationTokenSource _fetches = new CancellationTokenSource();
    private readonly List<PendingScript> _deferred = new List<PendingScript>();
    private readonly List<PendingScript> _inOrder = new List<PendingScript>();
    private readonly List<ScriptRun> _runs = new List<ScriptRun>();
    private PendingScript _blocking;
    private Element _currentScript;
    private BlazorNative.DocumentView _view;
    private Func<BlazorNative.Interaction> _interaction;
    private int _asyncPending;
    private bool _parsed, _loadQueued, _unloaded;
    private readonly ModuleScripts _modules;
    private readonly Uri _url;
    private readonly PendingNavigable _navigable;
    private string _readyState = "loading";

    /// <summary>An external script on its way, or arrived.</summary>
    /// <param name="Module">A module script: its graph run by <see cref="ModuleScripts"/>, <paramref name="Inline"/> its text when it has no <c>src</c>.</param>
    /// <param name="Parsed">The parser's script, not one the bindings inserted.</param>
    private sealed record PendingScript(Element Element, Uri Url, Task<string> Source, bool Module = false, string Inline = null, bool Parsed = false)
    {
        /// <summary>An external classic script's compile options and its source prepared off the page's thread once it
        /// arrived (<see cref="ScriptCompiler.Prepare"/>), null for a short one.</summary>
        public CompileOptions Options { get; init; }
        public Task<PreparedScript> Prepared { get; init; }
    }

    /// <summary>Sources from this long are parsed and analysed off the page's thread as soon as they arrive.</summary>
    private const int PrepareFromChars = 16 * 1024;

    /// <summary>A classic script's source prepared once it arrives, on the thread pool.</summary>
    private Task<PreparedScript> PrepareWhenLoaded(Task<string> source, CompileOptions options) => source.ContinueWith(
        loaded => loaded.IsCompletedSuccessfully && loaded.Result is { Length: >= PrepareFromChars } text && !Loop.IsDisposed
            ? ScriptCompiler.Prepare(Realm, text, options) : null,
        CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

    public PageScripting(Uri url, HtmlDocumentParser parser, ScriptEnvironment environment)
    {
        _url = url;
        INavigable navigable = environment.Navigable;
        if (navigable == null)
            navigable = new LocalNavigable { Page = this };
        _navigable = new PendingNavigable(navigable);
        _parser = parser;
        _environment = environment;
        Frames = new FrameContexts(this, environment.Frame);
        Loop = new EventLoop(environment.Time, environment.Frame?.Parent.Loop);
        Realm = new Realm();
        ScriptCompiler.Install(Realm);
        _window = new WindowGlobal(Realm, Loop, url, this, environment.Console, environment.UserAgent);
        DomRealm dom = _window.Dom;
        Action<Action> runScript = Loop.RunScript;     // one delegate, not one per update
        Action fireResize = () => _window.Fire("resize", atDocument: false);
        Loop.RenderingSteps = () => ResizeSteps(runScript, fireResize) | RenderingObservers.Update(dom, runScript);
        _window.Dom.LoadDelaysEnded = QueueLoadIfDone;
        _modules = new ModuleScripts(Realm, Loop, environment, BaseUrl, _fetches.Token);
        Realm.ModuleLoader = _modules;
        parser.Scripting = true;
        parser.ScriptReached = ScriptReached;
    }

    /// <summary>The bindings of the page's realm, for the tests.</summary>
    internal DomRealm Dom => _window.Dom;

    /// <summary>The URL the document was loaded from.</summary>
    public Uri InitialUrl => _url;

    /// <summary>The document's URL now: where it was loaded from, then where fragment navigations and <c>pushState</c> moved it.</summary>
    public Uri Url => _window == null ? _url : _window.Dom.StateOf(Document).Url;

    public Document Document => _parser.Document;

    public Realm Realm { get; private set; }

    public EventLoop Loop { get; }

    /// <summary>The page's frames' navigables, and its own when it is a frame's document.</summary>
    internal FrameContexts Frames { get; }

    internal ScriptEnvironment Environment => _environment;

    /// <summary>The page whose frame holds this document; null for a top-level page.</summary>
    public PageScripting ParentPage => Frames.Own?.Parent;

    /// <summary>The <c>iframe</c> that holds this document in its parent page; null for a top-level page.</summary>
    public Element FrameElement => Frames.Own?.Element;

    /// <summary>The engine's view of the document once shown; null before, and for a page never drawn.</summary>
    public BlazorNative.DocumentView View => _view;

    /// <summary>Whether the document is unloaded (navigated away from, its frame removed, its tab closed).</summary>
    public bool IsUnloaded => _unloaded;

    /// <summary>The scripts run so far, in order, with their costs.</summary>
    public IReadOnlyList<ScriptRun> Runs => _runs;

    public string ReadyState => _readyState;

    /// <summary>When the person last pressed or typed in the page, in <see cref="Stopwatch"/> ticks; <see cref="long.MinValue"/> for never.</summary>
    public long LastActivation => _window?.Dom.ActivatedAt ?? long.MinValue;

    /// <summary>When the person last gave the page any input, a pointer's move and the wheel too, as <see cref="LastActivation"/>.</summary>
    public long LastInput => _window?.Dom.InputAt ?? long.MinValue;

    // ---- the parser's flow

    /// <summary>
    /// Parses what has arrived, running the event loop's ready tasks first and each parser-blocking script once fetched
    /// (the loop spinning meanwhile): until the parser needs more input or is done.
    /// </summary>
    public async Task<HtmlParseStatus> ParseAsync(CancellationToken cancellation)
    {
        while (true)
        {
            Loop.RunReady();
            HtmlParseStatus status = _parser.Run();
            if (status != HtmlParseStatus.Script)
                return status;
            PendingScript blocking = _blocking;
            _blocking = null;
            if (blocking == null || blocking.Element != _parser.PendingScript)
            {
                _parser.BeginScript();
                _parser.EndScript();
                continue;
            }
            await SpinUntilAsync(blocking.Source, cancellation);
            _parser.BeginScript();
            try
            {
                ExecuteExternal(blocking);
            }
            finally
            {
                _parser.EndScript();
            }
        }
    }

    /// <summary><paramref name="task"/>'s result, the event loop's tasks run as they become ready meanwhile (HTML's "spin the event loop").</summary>
    public async Task<T> WhileWaitingAsync<T>(Task<T> task, CancellationToken cancellation)
    {
        await SpinUntilAsync(task, cancellation);
        return await task;
    }

    private async Task SpinUntilAsync(Task task, CancellationToken cancellation)
    {
        while (!task.IsCompleted)
        {
            // A disposed loop's work signal stays set, so this would spin for a task its loop can no longer settle (a frame's
            // module graph when its page went mid-parse): the parse ends with the document.
            if (Loop.IsDisposed)
                throw new OperationCanceledException("The document was unloaded while it was parsed.");
            await Task.WhenAny(task, Loop.WorkAvailable).WaitAsync(cancellation);
            if (!Loop.IsDisposed)
                Loop.RunReady();
        }
    }

    /// <summary>
    /// "The end" (HTML §13.2.7) up to the document's being shown: the readiness <c>interactive</c>, the deferred scripts in
    /// order as they arrive, then <c>DOMContentLoaded</c>.
    /// </summary>
    public async Task FinishParsingAsync(CancellationToken cancellation)
    {
        SetReadyState("interactive");
        foreach (PendingScript script in _deferred)
        {
            await SpinUntilAsync(script.Source, cancellation);
            if (script.Module)
                await SpinUntilAsync(RunModuleAsync(script), cancellation);
            else
                ExecuteExternal(script);
        }
        _deferred.Clear();
        UpgradeParsed();
        Frames.Sync();
        HTMLImageElementImpl.DocumentParsed(_window.Dom, Document);
        LinkLoads.DocumentParsed(_window.Dom, Document);
        Loop.Queue(() => _window.Fire("DOMContentLoaded", atDocument: true, bubbles: true));
        Loop.RunReady();
        _parsed = true;
    }

    /// <summary>
    /// The document is shown: its event loop runs on <paramref name="host"/>'s thread from now on, its geometry comes from
    /// <paramref name="view"/>, its focus moves through <paramref name="interaction"/>'s, and the engine's input reaches
    /// its listeners as the DOM's events. On that thread.
    /// </summary>
    public void Shown(EventLoopHost host, BlazorNative.DocumentView view = null, Func<BlazorNative.Interaction> interaction = null)
    {
        (_view, _interaction) = (view, interaction);
        Loop.Attach(host);
        Document.EventHost = new UiEvents(_window.Dom) { RunScript = RunAsScript };
        // What script focused while the page was parsed is the engine's focus from now on (its events fired then).
        if (_window.Dom.ScriptFocus is { } focused)
            interaction?.Invoke()?.RequestFocus(focused, preventScroll: true);
        // The entries script made while the page loaded, given to the session history once the page has its own entry.
        Loop.Queue(_navigable.Flush);
        Frames.PageShown();
        QueueLoadIfDone();
        // The resize steps follow every update from now on: the first sees the viewport change from the 0 × 0 that
        // script read while the page had no view.
        if (view != null)
            Loop.RequestRendering();
    }

    private (int Width, int Height) _resizedFor;

    /// <summary>
    /// "Run the resize steps" (CSSOM View §13.1): a <c>resize</c> at the window when the viewport's size changed since they
    /// last ran; true when it fired. Allocates nothing while the size stays.
    /// </summary>
    private bool ResizeSteps(Action<Action> runScript, Action fireResize)
    {
        if (_view == null)
            return false;
        (int Width, int Height) size = (WindowImpl.get_innerWidth(_window.Dom, _window.Dom.Global), WindowImpl.get_innerHeight(_window.Dom, _window.Dom.Global));
        if (size == _resizedFor)
            return false;
        _resizedFor = size;
        runScript(fireResize);
        return true;
    }

    /// <summary>The engine's input dispatched as script: the realm current, the microtask checkpoint after.</summary>
    private void RunAsScript(Action dispatch)
    {
        if (Loop.IsDisposed)
            return;
        Realm previous = Realm.CurrentOrNull;
        Realm.Current = Realm;
        try
        {
            Loop.RunScript(dispatch);
        }
        finally
        {
            Realm.Current = previous;
        }
    }

    /// <summary>The <c>load</c> event once parsing ended and no <c>async</c> script or image is still to load.</summary>
    private void QueueLoadIfDone()
    {
        if (!_parsed || _asyncPending > 0 || _window.Dom.LoadDelays > 0 || _loadQueued || !Loop.Attached)
            return;
        _loadQueued = true;
        Loop.Queue(() =>
        {
            SetReadyState("complete");
            _window.Fire("load", atDocument: false);
            PageEvents.PageTransition(_window.Dom, "pageshow");
            Frames.Own?.Loaded(this);
        });
    }

    private void SetReadyState(string state)
    {
        _readyState = state;
        Loop.RunScript(() => _window.Fire("readystatechange", atDocument: true));
    }

    // ---- prepare the script element (HTML §4.12.1.1)

    /// <summary>The parser's callback at a script's end tag: true when parsing goes on, false to pause at a parser-blocking script.</summary>
    private bool ScriptReached(Element script)
    {
        try
        {
            return Prepare(script, parser: true);
        }
        catch (Exception e)
        {
            _window.ReportException(e);
            return true;
        }
    }

    void IDomHost.PrepareScript(Element script)
    {
        if (!Loop.IsDisposed)
            Prepare(script, parser: false);
    }

    /// <summary>
    /// "Prepare the script element" for a script the parser met (<paramref name="parser"/>) or the bindings connected:
    /// false when the parser must pause at it. An inline classic script runs now; an external or module one by its kind:
    /// parser-blocking, deferred, as soon as it is in (<c>async</c>, and every script that script inserted unless it
    /// cleared <c>async</c>), or in insertion order with the other inserted ones that cleared it.
    /// </summary>
    private bool Prepare(Element script, bool parser)
    {
        HTMLScriptElementImpl.ScriptFlags flags = HTMLScriptElementImpl.Track(script, forceAsync: !parser);
        if (flags.AlreadyStarted)
            return true;
        bool hasAsync = ScriptElements.Has(script, "async");
        // Steps 3–4: a parser script that bails out below is the bindings' from now on, forced async as theirs are.
        if (parser && !hasAsync)
            flags.ForceAsync = true;
        string src = ScriptElements.Attribute(script, "src");
        string text = src == null ? HTMLScriptElementImpl.ChildText(script) : null;
        if (src == null && text.Length == 0 || !script.IsConnected)
            return true;
        ScriptKind kind = ScriptElements.Kind(script);
        if (kind == ScriptKind.None)
            return true;
        if (parser)
            flags.ForceAsync = false;
        flags.AlreadyStarted = true;
        if (script.Document != Document || ScriptsSandboxed || ScriptElements.Skipped(script, kind))
            return true;
        Uri url = null;
        if (src != null)
        {
            if (kind == ScriptKind.ImportMap || src.Length == 0 || !Uri.TryCreate(BaseUrl(), src.Trim(' ', '\t', '\n', '\f', '\r'), out url))
            {
                // An external import map is not allowed (step 31.1); an empty or unparsable src fails (31.3, 31.5).
                _environment.Console(ConsoleLevel.Warn, kind == ScriptKind.ImportMap ? "an import map cannot have a src" : $"a script's src '{src}' is not a URL");
                QueueScriptEvent(script, "error");
                return true;
            }
        }
        if (kind == ScriptKind.ImportMap)
        {
            _modules.AddImportMap(text, BaseUrl(), message => _environment.Console(ConsoleLevel.Warn, message));
            return true;
        }
        PendingScript pending;
        if (kind == ScriptKind.Module)
            pending = new PendingScript(script, url ?? Url, url != null ? _modules.Prefetch(url) : Task.FromResult(text), Module: true, Inline: url == null ? text : null, Parsed: parser);
        else if (url == null)
        {
            Execute(script, "inline", text, parsed: parser, new CompileOptions { SourceName = "inline", SourceShared = true });
            return true;
        }
        else
        {
            Task<string> source = _environment.LoadScript(new ScriptRequest(url, Url, ScriptElements.Attribute(script, "charset")), _fetches.Token);
            var options = new CompileOptions { SourceName = url.AbsoluteUri };
            pending = new PendingScript(script, url, source, Parsed: parser) { Options = options, Prepared = PrepareWhenLoaded(source, options) };
        }
        // Step 32: an external classic script or a module script.
        if (hasAsync || flags.ForceAsync)
        {
            _asyncPending++;
            pending.Source.ContinueWith(_ => Loop.Queue(() =>
            {
                if (pending.Module)
                    _ = RunModuleAsync(pending).ContinueWith(_ => Loop.Queue(AsyncDone), TaskScheduler.Default);
                else
                {
                    ExecuteExternal(pending);
                    AsyncDone();
                }
            }), TaskScheduler.Default);
            return true;
        }
        if (!parser)
        {
            _asyncPending++;
            _inOrder.Add(pending);
            pending.Source.ContinueWith(_ => Loop.Queue(RunInOrder), TaskScheduler.Default);
            return true;
        }
        if (pending.Module || ScriptElements.Has(script, "defer"))
        {
            _deferred.Add(pending);
            return true;
        }
        _blocking = pending;
        return false;
    }

    /// <summary>
    /// Step 17's "scripting is disabled": the document is in a frame sandboxed without <c>allow-scripts</c> (HTML §7.5.3),
    /// read from the <c>iframe</c> now rather than when it navigated; nothing else of <c>sandbox</c> is (Tech-Debt W33).
    /// </summary>
    private bool ScriptsSandboxed
        => FrameElement is { } frame && ScriptElements.Attribute(frame, "sandbox") is { } sandbox
            && !sandbox.Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries).Contains("allow-scripts", StringComparer.OrdinalIgnoreCase);

    private void AsyncDone()
    {
        _asyncPending--;
        QueueLoadIfDone();
    }

    /// <summary>The list of scripts that will execute in order as soon as possible: those at its head that are in, run in turn.</summary>
    private void RunInOrder()
    {
        while (_inOrder.Count > 0 && _inOrder[0].Source.IsCompleted && !Loop.IsDisposed)
        {
            PendingScript next = _inOrder[0];
            _inOrder.RemoveAt(0);
            if (next.Module)
            {
                _ = RunModuleAsync(next).ContinueWith(_ => Loop.Queue(AsyncDone), TaskScheduler.Default);
                continue;
            }
            ExecuteExternal(next);
            AsyncDone();
        }
    }

    private void QueueScriptEvent(Element script, string type) => Loop.Queue(() => FireScriptEvent(script, type));

    private void FireScriptEvent(Element script, string type)
    {
        if (!Loop.IsDisposed)
            RunAsScript(() => HTMLScriptElementImpl.Fire(_window.Dom, script, type));
    }

    /// <summary>
    /// The elements the engine's parser made since the last script point, upgraded where a custom element is defined for
    /// them (HTML §13.2.6.1 constructs them as their tags are read; here at the next script and at the parse's end, W26).
    /// </summary>
    private void UpgradeParsed()
    {
        Realm previous = Realm.CurrentOrNull;
        Realm.Current = Realm;
        try
        {
            Loop.RunScript(() => CustomElements.UpgradeTree(_window.Dom, Document));
        }
        finally
        {
            Realm.Current = previous;
        }
    }

    /// <summary>
    /// Runs a module script's graph with the realm current (its element's <c>currentScript</c> is null); the task settles
    /// when its evaluation does, after <c>load</c> at an external one's element, or <c>error</c> when its graph could not
    /// be fetched.
    /// </summary>
    private Task RunModuleAsync(PendingScript script)
    {
        if (Loop.IsDisposed || script.Element.Document != Document)
            return Task.CompletedTask;
        if (script.Inline == null && !script.Source.IsCompletedSuccessfully)
        {
            Source(script);
            FireScriptEvent(script.Element, "error");
            return Task.CompletedTask;
        }
        Realm previous = Realm.CurrentOrNull;
        Realm.Current = Realm;
        try
        {
            Task<bool> done = Task.FromResult(true);
            Loop.RunScript(() => done = _modules.RunAsync(script.Inline == null ? script.Url : null, script.Inline, _window.ReportException));
            return done.ContinueWith(run =>
            {
                bool loaded = run.IsCompletedSuccessfully && run.Result;
                if (script.Inline == null || !loaded)
                    Loop.Queue(() => FireScriptEvent(script.Element, loaded ? "load" : "error"));
            }, TaskScheduler.Default);
        }
        finally
        {
            Realm.Current = previous;
        }
    }

    /// <summary>The document's base URL: its first <c>base</c> with an <c>href</c> in the head, else its URL.</summary>
    private Uri BaseUrl()
    {
        Element head = Document.DocumentElement?.FirstElementChild;
        for (Element e = head?.Tag == KnownAtoms.Head ? head.FirstElementChild : null; e != null; e = e.NextElementSibling)
        {
            if (e.Tag == KnownAtoms.Base && ScriptElements.Attribute(e, "href") is { } href && Uri.TryCreate(Url, href, out Uri baseUrl))
                return baseUrl;
        }
        // An about:blank or about:srcdoc frame document's fallback base URL is its parent's (HTML §2.4.1).
        return Url.Scheme == "about" && ParentPage is { } parent ? parent.BaseUrl() : Url;
    }

    private string Source(PendingScript script)
    {
        if (script.Source.IsCompletedSuccessfully)
            return script.Source.Result;
        string why = script.Source.Exception?.InnerException?.Message ?? "cancelled";
        _environment.Console(ConsoleLevel.Error, $"failed to load the script {script.Url}: {why}");
        return null;
    }

    /// <summary>"Execute the script element" for an external classic script: <c>error</c> at its element when it did not arrive, else run, then <c>load</c>.</summary>
    private void ExecuteExternal(PendingScript script)
    {
        if (Loop.IsDisposed || script.Element.Document != Document)
            return;
        if (Source(script) is not { } source)
        {
            FireScriptEvent(script.Element, "error");
            return;
        }
        Execute(script.Element, script.Url.AbsoluteUri, source, script.Parsed, script.Options, script.Prepared);
        FireScriptEvent(script.Element, "load");
    }

    /// <summary>
    /// "Execute the script element" (HTML §4.12.1.1): compiled and run as a classic script, an exception reported, the
    /// microtasks after when no script is running. <paramref name="parsed"/>: the parser's, after which the elements it
    /// made since its last script are upgraded and its frames found first.
    /// </summary>
    /// <param name="options">The options <paramref name="prepared"/> was made with.</param>
    /// <param name="prepared">The source prepared off the page's thread: waited for if it is still being prepared, as it is
    /// the work its compile would do.</param>
    private void Execute(Element script, string name, string source, bool parsed = true, CompileOptions options = null, Task<PreparedScript> prepared = null)
    {
        if (source == null || Loop.IsDisposed || script.Document != Document)
            return;
        if (parsed)
        {
            UpgradeParsed();
            Frames.Sync();
        }
        double compileMs = 0, runMs = 0;
        bool failed = true;
        CompiledScript compiledScript = null;
        Realm previous = Realm.CurrentOrNull;
        Realm.Current = Realm;
        Element previousScript = _currentScript;
        // A script in a shadow tree is not document.currentScript.
        _currentScript = Tree.Root(script) is ShadowRoot ? null : script;
        try
        {
            Loop.RunScript(() =>
            {
                long start = Stopwatch.GetTimestamp();
                CompiledScript compiled;
                try
                {
                    compiled = prepared is null
                        ? ScriptCompiler.Compile(Realm, source, options ?? new CompileOptions { SourceName = name })
                        : ScriptCompiler.Compile(Realm, source, options, prepared.GetAwaiter().GetResult());
                    compiledScript = compiled;
                }
                finally
                {
                    compileMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                }
                long ran = Stopwatch.GetTimestamp();
                try
                {
                    compiled.Run();
                    failed = false;
                }
                finally
                {
                    runMs = Stopwatch.GetElapsedTime(ran).TotalMilliseconds;
                }
            });
        }
        finally
        {
            Realm.Current = previous;
            _currentScript = previousScript;
            _runs.Add(new ScriptRun(name, compileMs, runMs, failed));
            if (LogScripts)
                Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"script: {name} {source.Length} chars{(compiledScript?.FromCache == true ? " (cached)" : "")}, compiled {compileMs:F1} ms, ran {runMs:F1} ms{Describe(compiledScript?.Statistics)}, ended {(DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds:F0} ms after the process started"));
        }
    }

    private static string Describe(CompilerStatistics s) => s is null ? "" : string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $" (pre-parse {s.PreParseMs:F0}, parse {s.ParseMs:F0}, analysis {s.AnalyzeMs:F0}, emission {s.EmitMs:F0} ms; {s.FunctionsCompiled} functions in {s.Batches} batches, {s.IlBytes / 1024} KiB of IL, largest {s.LargestMethodIl / 1024} KiB)");

    /// <summary><c>BNB_PAGE_SCRIPTS=1</c>: each classic script's compile and run logged as it ends, for measuring a load.</summary>
    private static readonly bool LogScripts = System.Environment.GetEnvironmentVariable("BNB_PAGE_SCRIPTS") == "1";

    // ---- the document as the DOM's bindings see it (IDomHost)

    /// <remarks>
    /// Without an insertion point (a script run by a task: <c>async</c>, <c>defer</c>, a timer) HTML calls
    /// <c>document.open</c>, unless the script is external (its ignore-destructive-writes counter); it is ignored either
    /// way for now (Tech-Debt W2), with a warning.
    /// </remarks>
    bool IDomHost.Write(string text)
    {
        if (!Loop.IsDisposed && _parser.Write(text))
            return true;
        _environment.Console(ConsoleLevel.Warn, "document.write outside the parser's insertion point was ignored (no document.open yet)");
        return false;
    }

    Element IDomHost.CurrentScript => _currentScript;

    BlazorNative.DocumentView IDomHost.View => _view;

    bool IDomHost.Focus(Element element) => _interaction?.Invoke() is { } interaction && interaction.RequestFocus(element);

    void IDomHost.Blur(Element element) => _interaction?.Invoke()?.Blur(element);

    Element IDomHost.Focused => _interaction?.Invoke()?.Focused;

    void IDomHost.ReportException(Exception e) => _window.ReportException(e);

    void IDomHost.ReportError(string message) => _window.ReportError(message);

    void IDomHost.RequestRendering() => Loop.RequestRendering();

    void IDomHost.QueueTask(Action task)
    {
        if (!Loop.IsDisposed)
            Loop.Queue(task);
    }

    void IDomHost.QueueTaskAfterFrame(Action task)
    {
        if (!Loop.IsDisposed)
            Loop.RequestAnimationFrame(_ => Loop.Queue(task));
    }

    INavigable IDomHost.Navigable => _unloaded ? null : _navigable;

    Uri IDomHost.Referrer => _environment.Referrer;

    IFetcher IDomHost.Fetcher => _environment.Fetcher;

    object IDomHost.StoragePartition => _environment.StoragePartition;

    void IDomHost.Warn(string message) => _environment.Console(ConsoleLevel.Warn, message);

    IFrames IDomHost.Frames => Frames;

    /// <summary>An <c>about:blank</c> or <c>about:srcdoc</c> frame document's origin is its parent page's (HTML §7.1.4, simplified: the creator is the parent).</summary>
    string IDomHost.Origin => Url.Scheme == "about" && Frames.Own?.Parent.Dom is { } parent ? MessagePortImpl.OriginOf(parent) : null;

    IWorkerAgent IDomHost.StartWorker(WorkerStart start) => _unloaded ? null : (_workers ??= new WorkerAgents(_environment)).Start(start);

    private WorkerAgents _workers;

    /// <summary>The fragment's target scrolled to the top of the view and made the <c>:target</c> through the page's interaction; nothing before it is shown.</summary>
    void IDomHost.RevealFragment(Element target)
    {
        if (_interaction?.Invoke() is not { } interaction)
            return;
        if (target == null)
        {
            interaction.SetTarget(null);
            if (Document.DocumentElement is { } root)
                Geometry.ScrollTo(_window.Dom, root, 0, 0);
        }
        else if (ScriptElements.Attribute(target, "id") is { } id && Document.GetElementById(id) == target)
            interaction.SetTarget(id);
        else
            interaction.ScrollIntoView(target, start: true);
    }

    // ---- session history and unloading (HTML §7.4.6, §7.6)

    /// <summary>
    /// A traversal the navigable made to another entry of this document: its URL and state restored, <c>popstate</c>
    /// fired (with <paramref name="fire"/>: the document was shown before) and <c>hashchange</c> when the fragment changed.
    /// A task on the page's loop.
    /// </summary>
    public void Restore(Uri url, object state, bool fire)
    {
        if (!Loop.IsDisposed)
            Loop.Queue(() => Navigation.Restore(_window.Dom, url, state, fire));
    }

    /// <summary>A navigation the browser asks of the page (a fragment typed in the address bar), as script would make it: a task.</summary>
    public void Navigate(Uri url)
    {
        if (!Loop.IsDisposed)
            Loop.Queue(() => Navigation.Navigate(_window.Dom, url));
    }

    /// <summary>A navigation to another document begins: <c>beforeunload</c>; whether the page asked to stay (there is no prompt to ask the person).</summary>
    public bool BeforeUnload()
    {
        bool stay = false;
        if (!Loop.IsDisposed && !_unloaded)
            RunAsScript(() => stay = PageEvents.BeforeUnload(_window.Dom));
        return stay;
    }

    /// <summary>The document is unloaded (§7.6 "unload a document"): <c>pagehide</c>, then <c>unload</c>; it navigates nowhere from then on.</summary>
    public void Unload()
    {
        if (Loop.IsDisposed || _unloaded)
            return;
        RunAsScript(() => PageEvents.Unload(_window.Dom));
        _unloaded = true;
    }

    /// <summary>
    /// The page's navigable as script sees it: until the page is shown the entries script makes are kept (the session
    /// history has no entry of the page's yet), and given to the browser's navigable once it has.
    /// </summary>
    private sealed class PendingNavigable(INavigable inner) : INavigable
    {
        private List<(Uri Url, object State, bool Replace)> _pending = new List<(Uri, object, bool)>();

        public int HistoryLength => inner.HistoryLength + (_pending?.Count(e => !e.Replace) ?? 0);

        public void SetEntry(Uri url, object state, bool replace)
        {
            if (_pending != null)
                _pending.Add((url, state, replace));
            else
                inner.SetEntry(url, state, replace);
        }

        private List<int> _traversals = new List<int>();

        public void Flush()
        {
            (List<(Uri Url, object State, bool Replace)> pending, List<int> traversals) = (_pending, _traversals);
            (_pending, _traversals) = (null, null);
            foreach ((Uri url, object state, bool replace) in pending ?? [])
                inner.SetEntry(url, state, replace);
            foreach (int delta in traversals ?? [])
                inner.Traverse(delta);
        }

        public void Navigate(NavigationRequest request) => inner.Navigate(request);
        public void Reload() => inner.Reload();

        /// <summary>A traversal script asks for while the page loads waits for its entries, as traversals are asynchronous anyway.</summary>
        public void Traverse(int delta)
        {
            if (_traversals != null)
                _traversals.Add(delta);
            else
                inner.Traverse(delta);
        }
    }

    /// <summary>The document is gone: its loop stops, its fetches end, and nothing holds the realm.</summary>
    public void Dispose()
    {
        _unloaded = true;
        Frames.Dispose();
        _parser.ScriptReached = null;
        if (Document.EventHost is UiEvents)
            Document.EventHost = null;
        Dom?.Detach();
        _workers?.TerminateAll();
        Loop.Dispose();
        _fetches.Cancel();
        _deferred.Clear();
        _inOrder.Clear();
        _blocking = null;
        Realm = null;
    }
}
