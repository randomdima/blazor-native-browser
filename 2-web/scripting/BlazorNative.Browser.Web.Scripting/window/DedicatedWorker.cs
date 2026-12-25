using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;
using BlazorNative.Browser.Web.Dom;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>
/// A dedicated worker (HTML §10.2; Browser-Plan WP5): a realm of its own whose global is a DedicatedWorkerGlobalScope,
/// its own event loop on its own thread, its script fetched and run, then its end of the port pair enabled so the
/// page's messages arrive as tasks.
/// </summary>
/// <remarks>
/// <c>terminate()</c> interrupts a script running in the worker (the engine's <c>Realm.RequestInterrupt</c>, an
/// uncatchable <c>ScriptTerminatedException</c>), then stops its loop; the request is cleared once the script has stopped,
/// as every realm takes a slow check path while one is outstanding. Module workers (<c>type: "module"</c>) wait for
/// modules in workers (Tech-Debt W21).
/// </remarks>
internal sealed class DedicatedWorker : IWorkerAgent, IDomHost
{
    private readonly WorkerStart _start;
    private readonly ScriptEnvironment _environment;
    private readonly EventLoopThread _thread;
    private readonly CancellationTokenSource _fetches = new CancellationTokenSource();
    private readonly WorkerAgents _workers;
    private EventLoop _loop;
    private volatile Realm _realm;
    private WindowGlobal _global;
    private volatile bool _closing;

    private DedicatedWorker(WorkerStart start, ScriptEnvironment environment)
    {
        (_start, _environment) = (start, environment);
        _workers = new WorkerAgents(environment);
        _thread = new EventLoopThread("worker " + start.Url);
        _thread.Post(Run);
    }

    public static DedicatedWorker Start(WorkerStart start, ScriptEnvironment environment) => new DedicatedWorker(start, environment);

    /// <summary>On the worker's thread: the realm and global made, the script fetched and run, the port enabled.</summary>
    private void Run()
    {
        if (_closing)
            return;
        _loop = new EventLoop(_environment.Time);
        _realm = new Realm();
        ScriptCompiler.Install(_realm);
        _global = new WindowGlobal(_realm, _loop, _start.Url, this, Console, _environment.UserAgent, worker: true)
        {
            Unhandled = (message, file) => _start.ReportError(new WorkerError(message, file, 0, 0)),
        };
        _global.Dom.Worker = new WorkerScope(_start.Name, _start.Inside, Close);
        _realm.Method(_realm.GlobalObject, "importScripts", 0, (_, a) =>
        {
            ImportScripts(a.ToArray());
            return JsValue.Undefined;
        });
        _loop.Attach(_thread);
        if (_start.Type == "module")
        {
            _start.LoadFailed();
            return;
        }
        _ = LoadAsync();
    }

    private void Console(ConsoleLevel level, string text) => _environment.Console(level, "(worker) " + text);

    private async Task LoadAsync()
    {
        string source;
        try
        {
            source = await _environment.LoadScript(new ScriptRequest(_start.Url, _start.Url, null), _fetches.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            _start.LoadFailed();
            return;
        }
        _loop.Queue(() =>
        {
            try
            {
                ScriptCompiler.Compile(_realm, source, new CompileOptions { SourceName = _start.Url.AbsoluteUri }).Run();
            }
            finally
            {
                _start.Inside.Bind(_global.Dom, _global.Window, enabled: true);
            }
        });
    }

    /// <summary>importScripts (§10.3.1): each URL resolved against the worker's, fetched while the worker waits, and run in order; a failure a <c>NetworkError</c>.</summary>
    private void ImportScripts(JsValue[] urls)
    {
        var resolved = new List<Uri>();
        foreach (JsValue v in urls)
        {
            string text = Conversions.ToString(v);
            resolved.Add(BlazorNative.Browser.Web.Url.WebUrl.Parse(text, BlazorNative.Browser.Web.Url.WebUrl.Parse(_start.Url.AbsoluteUri))?.ToUri()
                ?? throw DomError.Syntax(_global.Dom, $"Failed to execute 'importScripts' on 'WorkerGlobalScope': The URL '{text}' is invalid."));
        }
        foreach (Uri url in resolved)
        {
            string source;
            try
            {
                source = Task.Run(() => _environment.LoadScript(new ScriptRequest(url, _start.Url, null), _fetches.Token)).GetAwaiter().GetResult();
            }
            catch (Exception)
            {
                throw DomError.Make(_global.Dom, "NetworkError", $"Failed to execute 'importScripts' on 'WorkerGlobalScope': The script at '{url}' failed to load.");
            }
            ScriptCompiler.Compile(_realm, source, new CompileOptions { SourceName = url.AbsoluteUri }).Run();
        }
    }

    /// <summary>
    /// The worker's <c>close()</c>: nothing more runs once the task running returns. Its port closes then, not at the call,
    /// so what the task posts after <c>close()</c> still reaches its <c>Worker</c>, as in browsers.
    /// </summary>
    private void Close()
    {
        _closing = true;
        _thread.Post(() =>
        {
            _start.Inside.Close();
            Stop();
        });
    }

    public void Terminate()
    {
        _closing = true;
        _realm?.RequestInterrupt();
        _thread.Post(Stop);
    }

    /// <summary>On the worker's thread, after whatever ran there returned (or was interrupted): the loop stopped, the interrupt request cleared.</summary>
    private void Stop()
    {
        _fetches.Cancel();
        _workers.TerminateAll();
        _loop?.Dispose();
        _thread.Stop();
        _global?.Dom.EndTimers();
        _realm?.ClearInterrupt();
        (_realm, _global) = (null, null);
    }

    // ---- the bindings' host: no document

    Document IDomHost.Document => null;
    Uri IDomHost.Url => _start.Url;
    string IDomHost.ReadyState => "complete";
    bool IDomHost.Write(string text) => false;
    Element IDomHost.CurrentScript => null;
    BlazorNative.DocumentView IDomHost.View => null;
    bool IDomHost.Focus(Element element) => false;

    void IDomHost.Blur(Element element)
    {
    }

    Element IDomHost.Focused => null;
    void IDomHost.ReportException(Exception e) => _global?.ReportException(e);

    void IDomHost.QueueTask(Action task)
    {
        if (!_closing && _loop is { IsDisposed: false } loop)
            loop.Queue(task);
    }

    INavigable IDomHost.Navigable => null;

    void IDomHost.RevealFragment(Element target)
    {
    }

    IFetcher IDomHost.Fetcher => _environment.Fetcher;
    void IDomHost.Warn(string message) => Console(ConsoleLevel.Warn, message);
    IWorkerAgent IDomHost.StartWorker(WorkerStart start) => _workers.Start(start);
}

/// <summary>The dedicated workers a page or worker started, terminated with it.</summary>
internal sealed class WorkerAgents(ScriptEnvironment environment)
{
    private readonly List<DedicatedWorker> _running = new List<DedicatedWorker>();

    public IWorkerAgent Start(WorkerStart start)
    {
        DedicatedWorker worker = DedicatedWorker.Start(start, environment);
        lock (_running)
            _running.Add(worker);
        return worker;
    }

    public void TerminateAll()
    {
        DedicatedWorker[] running;
        lock (_running)
        {
            running = [.. _running];
            _running.Clear();
        }
        foreach (DedicatedWorker worker in running)
            worker.Terminate();
    }
}
