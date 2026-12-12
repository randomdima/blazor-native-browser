using System.Diagnostics;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>
/// A global with the window's WP1 bindings and an event loop but no document: what the web-platform-tests' <c>.any.js</c>
/// tests run in while the DOM is WP2's (testharness.js then takes its shell environment), and a start for workers (WP5).
/// </summary>
public sealed class ShellGlobal : IDisposable
{
    public ShellGlobal(Uri url, ScriptEnvironment environment)
    {
        Loop = new EventLoop(environment.Time);
        Realm = new Realm();
        ScriptCompiler.Install(Realm);
        _ = new WindowGlobal(Realm, Loop, url, document: null, environment.Console, environment.UserAgent);
    }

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
        Loop.Dispose();
        Realm = null;
    }
}
