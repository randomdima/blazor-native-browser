using System.Diagnostics;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;
using BlazorNative.Browser.Web.Dom;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>
/// The window's global object (HTML §7.2, §8): the DOM's bindings (WP2's, generated from Web IDL: the window's
/// prototype chain, <c>document</c> and every interface), and the window's own members written here: <c>window</c>,
/// <c>self</c>, the timers, <c>queueMicrotask</c>, <c>requestAnimationFrame</c>, <c>console</c>,
/// <c>performance.now</c>, <c>reportError</c>, the error and <c>unhandledrejection</c> reports, and a read-only
/// <c>location</c> and <c>navigator</c> until WP3.
/// </summary>
internal sealed class WindowGlobal
{
    private readonly Realm _realm;
    private readonly EventLoop _loop;
    private readonly Action<ConsoleLevel, string> _console;
    private readonly long _origin = Stopwatch.GetTimestamp();
    private readonly List<PromiseObject> _rejected = new List<PromiseObject>();

    /// <param name="page">The page's hooks for its document; null for a window with no document.</param>
    public WindowGlobal(Realm realm, EventLoop loop, Uri url, IDomHost page, Action<ConsoleLevel, string> console, string userAgent)
    {
        (_realm, _loop, _console) = (realm, loop, console);
        JsObject window = realm.GlobalObject;
        Window = window;
        LocationObject = Location(url);
        Dom = DomRealm.Install(realm, page);
        RegExpStandIn.Install(realm);
        foreach (string name in (string[])["window", "self", "top", "parent", "frames"])
            realm.Getter(window, name, (_, _) => window, flags: PropertyFlags.Configurable | PropertyFlags.Enumerable);
        window.FastSet("console", ConsoleBinding.Install(realm, console));
        InstallTimers(window);
        InstallFrames(window);
        JsObject performance = realm.NewObject();
        double originMs = (DateTimeOffset.UtcNow - DateTimeOffset.UnixEpoch).TotalMilliseconds - Stopwatch.GetElapsedTime(_origin).TotalMilliseconds;
        realm.Method(performance, "now", 0, (_, _) => Stopwatch.GetElapsedTime(_origin).TotalMilliseconds);
        performance.FastSet("timeOrigin", originMs);
        window.FastSet("performance", performance);
        realm.Method(window, "reportError", 1, (_, a) =>
        {
            ReportValue(Realm.Arg(a, 0), "");
            return JsValue.Undefined;
        });
        window.FastSet("location", LocationObject);
        window.FastSet("navigator", Navigator(userAgent));
        loop.Realm = realm;
        loop.ReportException = ReportException;
        loop.AfterCheckpoint = NotifyRejections;
        realm.Jobs = loop.Microtasks;
        realm.PromiseRejectionTracker = TrackRejection;
    }

    public JsObject Window { get; }

    /// <summary>The DOM's bindings in this realm.</summary>
    public DomRealm Dom { get; }

    /// <summary>The <c>location</c> object.</summary>
    public JsObject LocationObject { get; }

    /// <summary>The <c>document</c> object; null for a window with no document (the web-platform-tests' shell globals).</summary>
    public JsObject Document => Dom.Document;

    /// <summary>Fires a simple event of <paramref name="type"/> at the document (bubbling to the window when it bubbles) or the window.</summary>
    public void Fire(string type, bool atDocument, bool bubbles = false)
    {
        JsObject target = atDocument ? Document : Window;
        if (target == null)
            return;
        EventTargetImpl.Dispatch(Dom, target, EventImpl.Make(Dom, new EventNative(), InterfaceIds.Event, type, bubbles));
    }

    // ---- timers (HTML §8.6)

    private void InstallTimers(JsObject window)
    {
        NativeCall set(bool repeat) => (_, a) =>
        {
            JsValue handler = Realm.Arg(a, 0);
            int timeout = a.Length > 1 ? Conversions.ToInt32(a[1]) : 0;
            Action callback;
            if (handler.O is JsFunction function)
            {
                JsValue[] arguments = a.Length > 2 ? a[2..].ToArray() : [];
                callback = () => function.Call(Window, arguments);
            }
            else
            {
                // A string is taken now (its toString runs at the call) and compiled when the timer runs.
                string code = Conversions.ToString(handler);
                callback = () => ScriptCompiler.Evaluate(_realm, code, new CompileOptions { SourceName = "timer" });
            }
            return _loop.SetTimer(callback, timeout, repeat);
        };
        NativeCall clear = (_, a) =>
        {
            _loop.ClearTimer(a.Length > 0 ? Conversions.ToInt32(a[0]) : 0);
            return JsValue.Undefined;
        };
        _realm.Method(window, "setTimeout", 1, set(repeat: false));
        _realm.Method(window, "setInterval", 1, set(repeat: true));
        _realm.Method(window, "clearTimeout", 0, clear);
        _realm.Method(window, "clearInterval", 0, clear);
        _realm.Method(window, "queueMicrotask", 1, (_, a) =>
        {
            if (Realm.Arg(a, 0).O is not JsFunction callback)
                throw JsException.TypeError("queueMicrotask: the callback is not a function");
            _loop.Microtasks.Enqueue(_realm, () =>
            {
                try
                {
                    callback.Call0(JsValue.Undefined);
                }
                catch (Exception e)
                {
                    ReportException(e);
                }
            });
            return JsValue.Undefined;
        });
    }

    // ---- animation frames (HTML §8.10.1)

    private void InstallFrames(JsObject window)
    {
        _realm.Method(window, "requestAnimationFrame", 1, (_, a) =>
        {
            if (Realm.Arg(a, 0).O is not JsFunction callback)
                throw JsException.TypeError("requestAnimationFrame: the callback is not a function");
            return _loop.RequestAnimationFrame(now => callback.Call1(Window, now - OriginMs));
        });
        _realm.Method(window, "cancelAnimationFrame", 1, (_, a) =>
        {
            _loop.CancelAnimationFrame(Conversions.ToInt32(Realm.Arg(a, 0)));
            return JsValue.Undefined;
        });
    }

    /// <summary>The time origin on <see cref="Stopwatch"/>'s clock in ms, which frame times are relative to.</summary>
    private double OriginMs => _origin * 1000.0 / Stopwatch.Frequency;

    // ---- errors (HTML §8.1.6.3, §8.1.7.4)

    /// <summary>"Report the exception": an <c>error</c> event at the window, then the console unless a handler cancelled it.</summary>
    public void ReportException(Exception e)
    {
        switch (e)
        {
            case JsException js:
                ReportValue(js.GetValue(_realm), "");
                break;
            case TimeoutException:
                _console(ConsoleLevel.Error, "Uncaught: the script was stopped (" + e.Message + ")");
                break;
            default:
                // A defect of the browser's own code, which the page survives.
                _console(ConsoleLevel.Error, $"Uncaught (browser) {e.GetType().Name}: {e.Message}");
                break;
        }
    }

    /// <summary>"Report the exception" (HTML §8.1.6.3): an <c>ErrorEvent</c> at the window (its <c>onerror</c> called with five arguments), then the console unless canceled.</summary>
    private void ReportValue(JsValue error, string filename)
    {
        string message = error.O is ErrorObject o ? ConsoleBinding.ErrorText(o) : Conversions.ToDisplayString(error);
        bool notCancelled = true;
        try
        {
            ErrorEventNative e = EventImpl.Make(Dom, new ErrorEventNative(), InterfaceIds.ErrorEvent, "error", cancelable: true);
            (e.Message, e.Filename, e.Error) = (message, filename, error);
            notCancelled = EventTargetImpl.Dispatch(Dom, Window, e);
        }
        catch (Exception)
        {
        }
        if (notCancelled)
            _console(ConsoleLevel.Error, "Uncaught " + message);
    }

    private void TrackRejection(JsObject promise, PromiseRejectionOperation operation)
    {
        if (promise is not PromiseObject p)
            return;
        if (operation == PromiseRejectionOperation.Reject)
            _rejected.Add(p);
        else
            _rejected.Remove(p);
    }

    /// <summary>"Notify about rejected promises": a task fires <c>unhandledrejection</c> for each still unhandled.</summary>
    private void NotifyRejections()
    {
        if (_rejected.Count == 0)
            return;
        PromiseObject[] list = [.. _rejected];
        _rejected.Clear();
        _loop.Queue(() =>
        {
            foreach (PromiseObject promise in list)
            {
                if (promise.IsHandled)
                    continue;
                PromiseRejectionEventNative e = EventImpl.Make(Dom, new PromiseRejectionEventNative(), InterfaceIds.PromiseRejectionEvent, "unhandledrejection", cancelable: true);
                (e.Promise, e.Reason) = (promise, promise.Result);
                if (EventTargetImpl.Dispatch(Dom, Window, e))
                    _console(ConsoleLevel.Error, "Uncaught (in promise) " + (promise.Result.O is ErrorObject o ? ConsoleBinding.ErrorText(o) : ConsoleBinding.Display(promise.Result, 1)));
            }
        });
    }

    // ---- location, navigator, document

    private JsObject Location(Uri url)
    {
        JsObject location = _realm.NewObject();
        void Set(string name, string value) => location.CreateDataProperty(name, value);
        Set("href", url.AbsoluteUri);
        Set("protocol", url.Scheme + ":");
        Set("host", url.IsDefaultPort ? url.Host : url.Host + ":" + url.Port);
        Set("hostname", url.Host);
        Set("port", url.IsDefaultPort ? "" : url.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Set("pathname", url.AbsolutePath);
        Set("search", url.Query);
        Set("hash", url.Fragment);
        Set("origin", url.Scheme is "http" or "https" ? url.GetLeftPart(UriPartial.Authority) : "null");
        _realm.Method(location, "toString", 0, (_, _) => url.AbsoluteUri);
        return location;
    }

    private JsObject Navigator(string userAgent)
    {
        JsObject navigator = _realm.NewObject();
        navigator.CreateDataProperty("userAgent", userAgent);
        navigator.CreateDataProperty("language", System.Globalization.CultureInfo.CurrentUICulture.Name is { Length: > 0 } n ? n : "en-US");
        navigator.CreateDataProperty("onLine", true);
        navigator.CreateDataProperty("cookieEnabled", false);
        return navigator;
    }
}
