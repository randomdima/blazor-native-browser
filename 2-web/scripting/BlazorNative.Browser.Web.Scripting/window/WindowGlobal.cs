using System.Diagnostics;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>What the WP1 <c>document</c> binding reads and does; the page's script processing provides it.</summary>
internal interface IScriptDocument
{
    Uri Url { get; }

    /// <summary><c>loading</c>, <c>interactive</c> or <c>complete</c>.</summary>
    string ReadyState { get; }

    /// <summary><c>document.write</c>: false when the text was ignored (no insertion point).</summary>
    bool Write(string text);

    string Title { get; set; }

    /// <summary>The engine's DOM, which the element stand-ins read and change.</summary>
    BlazorNative.Dom.Document Dom { get; }
}

/// <summary>
/// The window's global object for WP1 (HTML §7.2, §8): <c>window</c>, <c>self</c>, the timers, <c>queueMicrotask</c>,
/// <c>requestAnimationFrame</c>, <c>console</c>, <c>performance.now</c>, <c>reportError</c>, the error and
/// <c>unhandledrejection</c> reports, a read-only <c>location</c> and <c>navigator</c>, and, given a document, the
/// small <c>document</c> the script-order tests need: <c>write</c>, <c>title</c>, <c>readyState</c>, and elements found by
/// id or as the body with only <c>id</c>, <c>tagName</c> and <c>textContent</c>. Hand-written and deliberately small: WP2
/// generates the DOM's bindings.
/// </summary>
internal sealed class WindowGlobal
{
    private readonly Realm _realm;
    private readonly EventLoop _loop;
    private readonly IScriptDocument _document;
    private readonly Action<ConsoleLevel, string> _console;
    private readonly EventTargets _events;
    private readonly long _origin = Stopwatch.GetTimestamp();
    private readonly List<PromiseObject> _rejected = new List<PromiseObject>();

    public WindowGlobal(Realm realm, EventLoop loop, Uri url, IScriptDocument document, Action<ConsoleLevel, string> console, string userAgent)
    {
        (_realm, _loop, _document, _console) = (realm, loop, document, console);
        _events = new EventTargets(realm);
        JsObject window = realm.GlobalObject;
        Window = window;
        foreach (string name in (string[])["window", "self", "top", "parent", "frames"])
            realm.Getter(window, name, (_, _) => window, flags: PropertyFlags.Configurable | PropertyFlags.Enumerable);
        _events.Install(window);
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
        window.FastSet("location", Location(url));
        window.FastSet("navigator", Navigator(userAgent));
        if (document != null)
        {
            Document = DocumentObject();
            window.FastSet("document", Document);
        }
        loop.Realm = realm;
        loop.ReportException = ReportException;
        loop.AfterCheckpoint = NotifyRejections;
        realm.Jobs = loop.Microtasks;
        realm.PromiseRejectionTracker = TrackRejection;
    }

    public JsObject Window { get; }

    /// <summary>The <c>document</c> object; null for a window with no document (the web-platform-tests' shell globals).</summary>
    public JsObject Document { get; }

    /// <summary>Fires a simple event of <paramref name="type"/> at the document (bubbling to the window when it bubbles) or the window.</summary>
    public void Fire(string type, bool atDocument, bool bubbles = false)
    {
        JsObject target = atDocument ? Document : Window;
        if (target == null)
            return;
        _events.Dispatch(_events.NewEvent(type, bubbles), target, atDocument && bubbles ? Window : null, ReportException);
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

    private void ReportValue(JsValue error, string filename)
    {
        string message = error.O is ErrorObject o ? ConsoleBinding.ErrorText(o) : Conversions.ToDisplayString(error);
        bool notCancelled = true;
        try
        {
            JsObject e = _events.NewEvent("error", cancelable: true);
            e.CreateDataProperty("message", message);
            e.CreateDataProperty("filename", filename);
            e.CreateDataProperty("lineno", 0.0);
            e.CreateDataProperty("colno", 0.0);
            e.CreateDataProperty("error", error);
            e.Set("target", Window);
            _events.Dispatch(e, Window, null, Swallow, handlers: false);
            // window.onerror, after the listeners as WP1 orders handlers, takes (message, source, lineno, colno, error)
            // and cancels by returning true (§8.1.8.1).
            if (Window.Get("onerror") is { O: JsFunction onerror })
            {
                JsValue[] args = [message, filename, 0.0, 0.0, error];
                if (ReferenceEquals(onerror.Call(Window, args).O, JsValue.True.O))
                    e.Set("defaultPrevented", true);
            }
            notCancelled = !Conversions.ToBoolean(e.Get("defaultPrevented"));
        }
        catch (Exception)
        {
        }
        if (notCancelled)
            _console(ConsoleLevel.Error, "Uncaught " + message);
    }

    private static void Swallow(Exception e)
    {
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
                JsObject e = _events.NewEvent("unhandledrejection", cancelable: true);
                e.CreateDataProperty("promise", promise);
                e.CreateDataProperty("reason", promise.Result);
                if (_events.Dispatch(e, Window, null, ReportException))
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

    private JsObject DocumentObject()
    {
        JsObject document = _realm.NewObject();
        _events.Install(document, Window);
        NativeCall write(bool line) => (_, a) =>
        {
            string text = string.Concat(a.ToArray().Select(Conversions.ToString)) + (line ? "\n" : "");
            if (!_document.Write(text))
                _console(ConsoleLevel.Warn, "document.write outside the parser's insertion point was ignored (no document.open until WP2)");
            return JsValue.Undefined;
        };
        _realm.Method(document, "write", 1, write(line: false));
        _realm.Method(document, "writeln", 1, write(line: true));
        _realm.Getter(document, "readyState", (_, _) => _document.ReadyState);
        _realm.Getter(document, "URL", (_, _) => _document.Url.AbsoluteUri);
        _realm.Getter(document, "documentURI", (_, _) => _document.Url.AbsoluteUri);
        _realm.Getter(document, "defaultView", (_, _) => Window);
        _realm.Getter(document, "title", (_, _) => _document.Title, (_, a) =>
        {
            _document.Title = Conversions.ToString(Realm.Arg(a, 0));
            return JsValue.Undefined;
        });
        _realm.Method(document, "getElementById", 1, (_, a) => ElementObject(_document.Dom.GetElementById(Conversions.ToString(Realm.Arg(a, 0)))));
        _realm.Getter(document, "documentElement", (_, _) => ElementObject(_document.Dom.DocumentElement));
        _realm.Getter(document, "body", (_, _) =>
        {
            for (BlazorNative.Dom.Element e = _document.Dom.DocumentElement?.FirstElementChild; e != null; e = e.NextElementSibling)
            {
                if (e.Tag == BlazorNative.KnownAtoms.Body)
                    return ElementObject(e);
            }
            return JsValue.Null;
        });
        return document;
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<BlazorNative.Dom.Element, JsObject> _elements = new System.Runtime.CompilerServices.ConditionalWeakTable<BlazorNative.Dom.Element, JsObject>();

    /// <summary>An element's stand-in, the same object each time script sees the element (SP3's pair, until WP2's wrappers).</summary>
    private JsValue ElementObject(BlazorNative.Dom.Element element)
    {
        if (element == null)
            return JsValue.Null;
        return _elements.GetValue(element, e =>
        {
            JsObject o = _realm.NewObject();
            _realm.Getter(o, "tagName", (_, _) => e.Document.Atoms.Name(e.Tag).ToUpperInvariant());
            _realm.Getter(o, "id", (_, _) => e.Id < 0 ? "" : e.Document.Atoms.Name(e.Id));
            _realm.Getter(o, "textContent", (_, _) => e.TextContent, (_, a) =>
            {
                e.TextContent = Realm.Arg(a, 0).IsNull ? "" : Conversions.ToString(Realm.Arg(a, 0));
                return JsValue.Undefined;
            });
            return o;
        });
    }
}
