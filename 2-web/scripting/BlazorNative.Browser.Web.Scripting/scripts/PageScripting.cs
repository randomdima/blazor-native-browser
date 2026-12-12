using System.Diagnostics;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;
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
public sealed class PageScripting : IScriptDocument, IDisposable
{
    private readonly HtmlDocumentParser _parser;
    private readonly ScriptEnvironment _environment;
    private readonly WindowGlobal _window;
    private readonly CancellationTokenSource _fetches = new CancellationTokenSource();
    private readonly List<PendingScript> _deferred = new List<PendingScript>();
    private readonly List<ScriptRun> _runs = new List<ScriptRun>();
    private PendingScript _blocking;
    private int _asyncPending;
    private bool _parsed, _loadQueued, _modulesReported;
    private string _readyState = "loading";

    /// <summary>An external script on its way, or arrived.</summary>
    private sealed record PendingScript(Element Element, Uri Url, Task<string> Source);

    public PageScripting(Uri url, HtmlDocumentParser parser, ScriptEnvironment environment)
    {
        Url = url;
        _parser = parser;
        _environment = environment;
        Loop = new EventLoop(environment.Time);
        Realm = new Realm();
        ScriptCompiler.Install(Realm);
        _window = new WindowGlobal(Realm, Loop, url, this, environment.Console, environment.UserAgent);
        parser.Scripting = true;
        parser.ScriptReached = ScriptReached;
    }

    public Uri Url { get; }

    public Document Document => _parser.Document;

    Document IScriptDocument.Dom => _parser.Document;

    public Realm Realm { get; private set; }

    public EventLoop Loop { get; }

    /// <summary>The scripts run so far, in order, with their costs.</summary>
    public IReadOnlyList<ScriptRun> Runs => _runs;

    public string ReadyState => _readyState;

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
                Execute(blocking.Element, blocking.Url.AbsoluteUri, Source(blocking));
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
            Execute(script.Element, script.Url.AbsoluteUri, Source(script));
        }
        _deferred.Clear();
        Loop.Queue(() => _window.Fire("DOMContentLoaded", atDocument: true, bubbles: true));
        Loop.RunReady();
        _parsed = true;
    }

    /// <summary>The document is shown: its event loop runs on <paramref name="host"/>'s thread from now on. On that thread.</summary>
    public void Shown(EventLoopHost host)
    {
        Loop.Attach(host);
        QueueLoadIfDone();
    }

    /// <summary>The <c>load</c> event once parsing ended and no <c>async</c> script is still to run.</summary>
    private void QueueLoadIfDone()
    {
        if (!_parsed || _asyncPending > 0 || _loadQueued || !Loop.Attached)
            return;
        _loadQueued = true;
        Loop.Queue(() =>
        {
            SetReadyState("complete");
            _window.Fire("load", atDocument: false);
        });
    }

    private void SetReadyState(string state)
    {
        _readyState = state;
        Loop.RunScript(() => _window.Fire("readystatechange", atDocument: true));
    }

    // ---- prepare the script element (HTML §4.12.1.1), for the parser's scripts

    /// <summary>The parser's callback at a script's end tag: true when parsing goes on, false to pause at a parser-blocking script.</summary>
    private bool ScriptReached(Element script)
    {
        try
        {
            return Prepare(script);
        }
        catch (Exception e)
        {
            _window.ReportException(e);
            return true;
        }
    }

    private bool Prepare(Element script)
    {
        string src = ScriptElements.Attribute(script, "src");
        string text = src == null ? script.TextContent : null;
        if (src == null && string.IsNullOrEmpty(text))
            return true;
        switch (ScriptElements.Kind(script))
        {
            case ScriptKind.None:
                return true;
            case ScriptKind.Module or ScriptKind.ImportMap:
                if (!_modulesReported)
                {
                    _modulesReported = true;
                    _environment.Console(ConsoleLevel.Info, "module scripts and import maps are skipped until modules (JS4)");
                }
                return true;
        }
        if (src == null)
        {
            Execute(script, "inline", text);
            return true;
        }
        if (src.Length == 0 || !Uri.TryCreate(BaseUrl(), src.Trim(' ', '\t', '\n', '\f', '\r'), out Uri url))
        {
            _environment.Console(ConsoleLevel.Warn, $"a script's src '{src}' is not a URL");
            return true;
        }
        var request = new ScriptRequest(url, Url, ScriptElements.Attribute(script, "charset"));
        var pending = new PendingScript(script, url, _environment.FetchScript(request, _fetches.Token));
        if (ScriptElements.Has(script, "async"))
        {
            _asyncPending++;
            pending.Source.ContinueWith(_ => Loop.Queue(() =>
            {
                _asyncPending--;
                Execute(script, url.AbsoluteUri, Source(pending));
                QueueLoadIfDone();
            }), TaskScheduler.Default);
            return true;
        }
        if (ScriptElements.Has(script, "defer"))
        {
            _deferred.Add(pending);
            return true;
        }
        _blocking = pending;
        return false;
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
        return Url;
    }

    private string Source(PendingScript script)
    {
        if (script.Source.IsCompletedSuccessfully)
            return script.Source.Result;
        string why = script.Source.Exception?.InnerException?.Message ?? "cancelled";
        _environment.Console(ConsoleLevel.Error, $"failed to load the script {script.Url}: {why}");
        return null;
    }

    /// <summary>
    /// "Execute the script element" (HTML §4.12.1.1): compiled and run as a classic script, an exception reported, the
    /// microtasks after.
    /// </summary>
    private void Execute(Element script, string name, string source)
    {
        if (source == null || Loop.IsDisposed || script.Document != Document)
            return;
        double compileMs = 0, runMs = 0;
        bool failed = true;
        Realm previous = Realm.CurrentOrNull;
        Realm.Current = Realm;
        try
        {
            Loop.RunScript(() =>
            {
                long start = Stopwatch.GetTimestamp();
                CompiledScript compiled;
                try
                {
                    compiled = ScriptCompiler.Compile(Realm, source, new CompileOptions { SourceName = name });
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
            _runs.Add(new ScriptRun(name, compileMs, runMs, failed));
        }
    }

    // ---- the document as WP1's binding sees it

    /// <remarks>
    /// Without an insertion point (a script run by a task: <c>async</c>, <c>defer</c>, a timer) HTML calls
    /// <c>document.open</c>, unless the script is external (its ignore-destructive-writes counter); WP1 ignores the write
    /// either way (Tech-Debt W2).
    /// </remarks>
    bool IScriptDocument.Write(string text) => !Loop.IsDisposed && _parser.Write(text);

    string IScriptDocument.Title
    {
        get => TitleElement() is { } title ? string.Join(' ', title.TextContent.Split((char[])[' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries)) : "";
        set
        {
            Element title = TitleElement();
            if (title == null)
            {
                Element head = Document.DocumentElement?.FirstElementChild is { Tag: KnownAtoms.Head } h ? h : null;
                if (head == null)
                    return;
                head.AppendChild(title = Document.CreateElement(KnownAtoms.Title));
            }
            while (title.FirstChild != null)
                title.RemoveChild(title.FirstChild);
            if (value.Length > 0)
                title.AppendChild(Document.CreateText(value));
        }
    }

    private Element TitleElement()
    {
        foreach (Element e in Descendants(Document))
        {
            if (e.Tag == KnownAtoms.Title)
                return e;
        }
        return null;
    }

    private static IEnumerable<Element> Descendants(ParentNode root)
    {
        for (Element child = root.FirstElementChild; child != null; child = child.NextElementSibling)
        {
            yield return child;
            foreach (Element e in Descendants(child))
                yield return e;
        }
    }

    /// <summary>The document is gone: its loop stops, its fetches end, and nothing holds the realm.</summary>
    public void Dispose()
    {
        _parser.ScriptReached = null;
        Loop.Dispose();
        _fetches.Cancel();
        _deferred.Clear();
        _blocking = null;
        Realm = null;
    }
}
