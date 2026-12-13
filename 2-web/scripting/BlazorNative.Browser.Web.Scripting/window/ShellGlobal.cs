using System.Diagnostics;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;
using BlazorNative.Browser.Web.Dom;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>
/// A global with the window's bindings and an event loop but no document: what the web-platform-tests' <c>.any.js</c>
/// tests run in (testharness.js then takes its shell environment), and a start for workers (WP5).
/// </summary>
public sealed class ShellGlobal : IDisposable
{
    public ShellGlobal(Uri url, ScriptEnvironment environment)
    {
        Loop = new EventLoop(environment.Time);
        Realm = new Realm();
        ScriptCompiler.Install(Realm);
        var host = _host = new ShellHost(url, Loop, environment);
        host.Window = new WindowGlobal(Realm, Loop, url, host, environment.Console, environment.UserAgent);
    }

    /// <summary>The bindings' host of a global with no document: its loop's tasks, and the environment's fetcher.</summary>
    private sealed class ShellHost(Uri url, EventLoop loop, ScriptEnvironment environment) : IDomHost
    {
        public WindowGlobal Window;

        public Document Document => null;
        public Uri Url => url;
        public string ReadyState => "complete";
        public bool Write(string text) => false;
        public Element CurrentScript => null;
        public BlazorNative.DocumentView View => null;
        public bool Focus(Element element) => false;

        public void Blur(Element element)
        {
        }

        public Element Focused => null;
        public void ReportException(Exception e) => Window?.ReportException(e);

        public void QueueTask(Action task)
        {
            if (!loop.IsDisposed)
                loop.Queue(task);
        }

        public INavigable Navigable => null;

        public void RevealFragment(Element target)
        {
        }

        public IFetcher Fetcher => environment.Fetcher;

        public object StoragePartition => environment.StoragePartition;

        public readonly WorkerAgents Workers = new WorkerAgents(environment);

        public IWorkerAgent StartWorker(WorkerStart start) => loop.IsDisposed ? null : Workers.Start(start);
    }

    private readonly ShellHost _host;

    public Realm Realm { get; private set; }

    public EventLoop Loop { get; }

    /// <summary>The loop runs on <paramref name="host"/>'s thread from now on; called there.</summary>
    public void Attach(EventLoopHost host) => Loop.Attach(host);

    /// <summary>Compiles and runs <paramref name="source"/> as a classic script on the loop's thread, reporting what it throws; the compile and run time in ms.</summary>
    public double RunScript(string source, string name)
    {
        long start = Stopwatch.GetTimestamp();
        Realm previous = Realm.CurrentOrNull;
        Realm.Current = Realm;
        try
        {
            Loop.RunScript(() => ScriptCompiler.Compile(Realm, source, new CompileOptions { SourceName = name }).Run());
        }
        finally
        {
            Realm.Current = previous;
        }
        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    public void Dispose()
    {
        _host.Workers.TerminateAll();
        Loop.Dispose();
        Realm = null;
    }
}
