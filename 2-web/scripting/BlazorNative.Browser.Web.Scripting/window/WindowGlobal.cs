using System.Diagnostics;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;
using BlazorNative.Browser.Web.Dom;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>
/// The window's global object (HTML §7.2, §8): the DOM's bindings (WP2's, generated from Web IDL: the window's
/// prototype chain, <c>document</c> and every interface), and the window's own members written here: <c>window</c>,
/// <c>self</c>, the timers, <c>queueMicrotask</c>, <c>requestAnimationFrame</c>, <c>console</c>,
/// <c>performance.now</c>, <c>reportError</c>, the error and <c>unhandledrejection</c> reports, and <c>navigator</c>.
/// </summary>
internal sealed class WindowGlobal
{
    private readonly Realm _realm;
    private readonly EventLoop _loop;
    private readonly Action<ConsoleLevel, string> _console;
    private readonly long _origin = Stopwatch.GetTimestamp();
    private readonly List<PromiseObject> _rejected = new List<PromiseObject>();
    private bool _reporting;

    /// <param name="page">The page's hooks for its document; null for a window with no document.</param>
    /// <param name="worker">A dedicated worker's global instead (HTML §10.2.1): only what workers see, and no <c>window</c>.</param>
    public WindowGlobal(Realm realm, EventLoop loop, Uri url, IDomHost page, Action<ConsoleLevel, string> console, string userAgent, bool worker = false)
    {
        (_realm, _loop, _console) = (realm, loop, console);
        JsObject window = realm.GlobalObject;
        Window = window;
        Dom = DomRealm.Install(realm, page, worker);
        Dom.WindowUrl = url;
        Dom.TimeOrigin = _origin;
        if (!worker)
        {
            foreach (string name in (string[])["window", "self", "frames"])
                realm.Getter(window, name, (_, _) => window, flags: PropertyFlags.Configurable | PropertyFlags.Enumerable);
            // A frame's document's parent and top are its parent's and its tab's windows (HTML §7.2.2.1); a top-level page's are its own.
            realm.Getter(window, "parent", (_, _) => Dom.Host?.Frames?.Parent?.Global ?? window, flags: PropertyFlags.Configurable | PropertyFlags.Enumerable);
            realm.Getter(window, "top", (_, _) => Dom.Host?.Frames?.Top?.Global ?? window, flags: PropertyFlags.Configurable | PropertyFlags.Enumerable);
        }
        window.FastSet("console", ConsoleBinding.Install(realm, console));
        InstallTimers(window);
        InstallFrames(window);
        JsObject performance = realm.NewObject();
        double originMs = (DateTimeOffset.UtcNow - DateTimeOffset.UnixEpoch).TotalMilliseconds - Stopwatch.GetElapsedTime(_origin).TotalMilliseconds;
        realm.Method(performance, "now", 0, (_, _) => Stopwatch.GetElapsedTime(_origin).TotalMilliseconds);
        performance.FastSet("timeOrigin", originMs);
        InstallUserTiming(performance);
        // Navigation Timing's legacy `performance.timing`, which pages still read: every point at the time origin.
        JsObject timing = realm.NewObject();
        foreach (string point in (string[])["navigationStart", "fetchStart", "requestStart", "responseStart", "responseEnd", "domLoading", "domInteractive", "domContentLoadedEventStart", "domContentLoadedEventEnd", "domComplete", "loadEventStart", "loadEventEnd"])
            timing.CreateDataProperty(point, Math.Floor(originMs));
        performance.FastSet("timing", timing);
        window.FastSet("crypto", Crypto());
        window.FastSet("performance", performance);
        realm.Method(window, "reportError", 1, (_, a) =>
        {
            ReportValue(Realm.Arg(a, 0), "");
            return JsValue.Undefined;
        });
        window.FastSet("navigator", Navigator(userAgent));
        loop.Realm = realm;
        loop.ReportException = ReportException;
        loop.AfterCheckpoint = NotifyRejections;
        realm.Jobs = loop.Microtasks;
        // Jobs from other threads (FinalizationRegistry cleanups, Atomics.waitAsync timeouts) become tasks, which wake the loop.
        realm.HostEnqueueTask = (_, job) => loop.Queue(job);
        realm.PromiseRejectionTracker = TrackRejection;
    }

    public JsObject Window { get; }

    /// <summary>
    /// An error no handler canceled: to the console by default; a worker's goes to its <c>Worker</c> object instead
    /// (HTML §10.2.5), with the message, file, line and column.
    /// </summary>
    public Action<string, string> Unhandled { get; set; }

    /// <summary>The DOM's bindings in this realm.</summary>
    public DomRealm Dom { get; }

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

    // ---- the async clipboard (Clipboard API §6): text written is kept for this realm; reading is refused, as without permission

    private JsObject Clipboard()
    {
        JsObject clipboard = _realm.NewObject();
        string text = "";
        JsValue Settled(Action<PromiseCapability> settle)
        {
            PromiseCapability capability = Promises.NewPromiseCapability(_realm);
            settle(capability);
            return new JsValue(capability.Promise);
        }
        _realm.Method(clipboard, "writeText", 1, (_, a) =>
        {
            text = Conversions.ToString(Realm.Arg(a, 0));
            return Settled(c => c.Resolve(JsValue.Undefined));
        });
        _realm.Method(clipboard, "readText", 0, (_, _) => Settled(c => c.Reject(DomError.Make(Dom, "NotAllowedError", "Reading the clipboard is not allowed.").GetValue(_realm))));
        _realm.Method(clipboard, "write", 1, (_, _) => Settled(c => c.Resolve(JsValue.Undefined)));
        _realm.Method(clipboard, "read", 0, (_, _) => Settled(c => c.Reject(DomError.Make(Dom, "NotAllowedError", "Reading the clipboard is not allowed.").GetValue(_realm))));
        return clipboard;
    }

    // ---- Web Crypto's random numbers (§10.1): getRandomValues and randomUUID; no SubtleCrypto (Tech-Debt W25)

    private JsObject Crypto()
    {
        JsObject crypto = _realm.NewObject();
        _realm.Method(crypto, "getRandomValues", 1, (_, a) =>
        {
            JsValue array = Realm.Arg(a, 0);
            if (array.O is not TypedArrayObject typed || typed.Kind is TypedArrayKind.Float16 or TypedArrayKind.Float32 or TypedArrayKind.Float64)
                throw JsException.TypeError("Failed to execute 'getRandomValues' on 'Crypto': parameter 1 is not an integer typed array.");
            if (typed.ByteLength > 65536)
                throw DomError.Make(Dom, "QuotaExceededError", $"Failed to execute 'getRandomValues' on 'Crypto': The ArrayBufferView's byte length ({typed.ByteLength}) exceeds 65536.");
            System.Security.Cryptography.RandomNumberGenerator.Fill(typed.Bytes);
            return array;
        });
        _realm.Method(crypto, "randomUUID", 0, (_, _) => Guid.NewGuid().ToString("D"));
        return crypto;
    }

    // ---- User Timing: marks and measures kept as plain entries, enough for pages that time themselves (BR1's targets)

    private static readonly HashSet<string> TimingPoints = ["navigationStart", "unloadEventStart", "unloadEventEnd", "redirectStart", "redirectEnd", "fetchStart", "domainLookupStart", "domainLookupEnd", "connectStart", "connectEnd", "secureConnectionStart", "requestStart", "responseStart", "responseEnd", "domLoading", "domInteractive", "domContentLoadedEventStart", "domContentLoadedEventEnd", "domComplete", "loadEventStart", "loadEventEnd"];

    private void InstallUserTiming(JsObject performance)
    {
        var entries = new List<JsObject>();
        var observers = new PerformanceObservers(_realm, _loop, ReportException);
        Window.FastSet("PerformanceObserver", observers.Install(() => entries), PropertyFlags.Hidden);
        JsObject Entry(string name, string type, double start, double duration)
        {
            JsObject entry = _realm.NewObject();
            entry.CreateDataProperty("name", name);
            entry.CreateDataProperty("entryType", type);
            entry.CreateDataProperty("startTime", start);
            entry.CreateDataProperty("duration", duration);
            entry.CreateDataProperty("detail", JsValue.Null);
            entries.Add(entry);
            observers.Deliver(entry, type);
            return entry;
        }
        double Time(JsValue mark, double fallback)
        {
            if (mark.IsUndefined)
                return fallback;
            if (mark.O is string name)
            {
                if (entries.LastOrDefault(e => e.Get("name").O as string == name && e.Get("entryType").O as string == "mark") is { } found)
                    return Conversions.ToNumber(found.Get("startTime"));
                // A PerformanceTiming attribute's name (User Timing §4.3, "convert a name to a timestamp"): every point is at the time origin here.
                if (TimingPoints.Contains(name))
                    return 0;
                throw JsException.SyntaxError($"The mark '{name}' does not exist.");
            }
            return Conversions.ToNumber(mark);
        }
        JsValue List(Func<JsObject, bool> keep)
        {
            JsArray list = _realm.NewArray();
            foreach (JsObject e in entries.Where(keep))
                list.Push(new JsValue(e));
            return new JsValue(list);
        }
        double Now() => Stopwatch.GetElapsedTime(_origin).TotalMilliseconds;
        _realm.Method(performance, "mark", 1, (_, a) => new JsValue(Entry(Conversions.ToString(Realm.Arg(a, 0)), "mark", Realm.Arg(a, 1).O is JsObject o && o.Get("startTime") is { IsUndefined: false } t ? Conversions.ToNumber(t) : Now(), 0)));
        _realm.Method(performance, "measure", 1, (_, a) =>
        {
            JsValue startOrOptions = Realm.Arg(a, 1);
            double start = startOrOptions.O is JsObject options ? Time(options.Get("start"), 0) : Time(startOrOptions, 0);
            double end = startOrOptions.O is JsObject options2 ? Time(options2.Get("end"), Now()) : Time(Realm.Arg(a, 2), Now());
            return new JsValue(Entry(Conversions.ToString(Realm.Arg(a, 0)), "measure", start, end - start));
        });
        _realm.Method(performance, "getEntries", 0, (_, _) => List(_ => true));
        _realm.Method(performance, "getEntriesByType", 1, (_, a) =>
        {
            string type = Conversions.ToString(Realm.Arg(a, 0));
            return List(e => e.Get("entryType").O as string == type);
        });
        _realm.Method(performance, "getEntriesByName", 1, (_, a) =>
        {
            string name = Conversions.ToString(Realm.Arg(a, 0));
            return List(e => e.Get("name").O as string == name);
        });
        NativeCall clear(string type) => (_, a) =>
        {
            string name = Realm.Arg(a, 0).IsUndefined ? null : Conversions.ToString(Realm.Arg(a, 0));
            entries.RemoveAll(e => e.Get("entryType").O as string == type && (name == null || e.Get("name").O as string == name));
            return JsValue.Undefined;
        };
        _realm.Method(performance, "clearMarks", 0, clear("mark"));
        _realm.Method(performance, "clearMeasures", 0, clear("measure"));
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
            case ScriptTerminatedException:
                break;                                  // a worker terminated: its script stops, nothing to report
            case TimeoutException:
                _console(ConsoleLevel.Error, "Uncaught: the script was stopped (" + e.Message + ")");
                break;
            default:
                // A defect of the browser's own code, which the page survives.
                _console(ConsoleLevel.Error, $"Uncaught (browser) {e.GetType().Name}: {e.Message}");
                break;
        }
    }

    /// <summary>"Report the exception" for an error the platform raises with a message only: its <c>ErrorEvent</c>'s <c>error</c> is null.</summary>
    public void ReportError(string message) => ReportValue(JsValue.Null, "", message);

    /// <summary>"Report the exception" (HTML §8.1.6.3): an <c>ErrorEvent</c> at the window (its <c>onerror</c> called with five arguments), then the console unless canceled.</summary>
    private void ReportValue(JsValue error, string filename, string message = null)
    {
        message ??= ConsoleBinding.UncaughtText(error);
        // HTML's "in error reporting mode": an exception out of an error listener is not reported as another error event
        // at this global, but is unhandled, so a worker's still reaches its Worker object.
        if (_reporting)
        {
            Unreported(message, filename);
            return;
        }
        bool notCancelled = true;
        _reporting = true;
        try
        {
            ErrorEventNative e = EventImpl.Make(Dom, new ErrorEventNative(), InterfaceIds.ErrorEvent, "error", cancelable: true);
            (e.Message, e.Filename, e.Error) = (message, filename, error);
            notCancelled = EventTargetImpl.Dispatch(Dom, Window, e);
        }
        catch (Exception)
        {
        }
        finally
        {
            _reporting = false;
        }
        if (notCancelled)
            Unreported(message, filename);
    }

    /// <summary>An exception no listener canceled: a worker's to its <c>Worker</c> object (<see cref="Unhandled"/>), a window's to the console.</summary>
    private void Unreported(string message, string filename)
    {
        if (Unhandled != null)
            Unhandled(message, filename);
        else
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

    // ---- navigator

    private JsObject Navigator(string userAgent)
    {
        JsObject navigator = _realm.NewObject();
        navigator.CreateDataProperty("userAgent", userAgent);
        string language = System.Globalization.CultureInfo.CurrentUICulture.Name is { Length: > 0 } n ? n : "en-US";
        navigator.CreateDataProperty("language", language);
        JsArray languages = _realm.NewArray();
        languages.Push(new JsValue(language));
        navigator.CreateDataProperty("languages", languages);
        navigator.CreateDataProperty("onLine", true);
        navigator.CreateDataProperty("cookieEnabled", true);
        navigator.CreateDataProperty("platform", OperatingSystem.IsWindows() ? "Win32" : OperatingSystem.IsMacOS() ? "MacIntel" : "Linux x86_64");
        navigator.CreateDataProperty("vendor", "");
        navigator.CreateDataProperty("product", "Gecko");
        navigator.CreateDataProperty("appName", "Netscape");
        navigator.CreateDataProperty("maxTouchPoints", 0);
        navigator.CreateDataProperty("hardwareConcurrency", Environment.ProcessorCount);
        navigator.CreateDataProperty("webdriver", false);
        navigator.CreateDataProperty("pdfViewerEnabled", false);
        // Beacon (§3.2): an HTTP(S) URL or a TypeError; the data sent as a POST through the page's fetcher, nothing waited for; true as queued.
        _realm.Method(navigator, "sendBeacon", 1, (_, a) =>
        {
            var parsed = BlazorNative.Browser.Web.Url.WebUrl.Parse(Conversions.ToString(Realm.Arg(a, 0)), Dom.BaseWebUrl(Dom.CurrentDocument));
            if (parsed is not { Scheme: "http" or "https" } || parsed.ToUri() is not { } url)
                throw JsException.TypeError("Failed to execute 'sendBeacon' on 'Navigator': the URL is not an HTTP(S) URL.");
            if (Dom.Host?.Fetcher is not { } fetcher)
                return false;
            JsValue data = Realm.Arg(a, 1);
            byte[] body = data.IsNullish ? [] : data.O is string or JsObject { BuiltinTag: "URLSearchParams" } ? System.Text.Encoding.UTF8.GetBytes(Conversions.ToString(data)) : [];
            var request = new FetchRequest(url) { Method = "POST", Body = body, Headers = [new("Content-Type", "text/plain;charset=UTF-8")], Mode = "no-cors", Credentials = "include", Client = Navigation.UrlOf(Dom) };
            fetcher.FetchAsync(request, CancellationToken.None).ContinueWith(static t => t.Exception?.Handle(_ => true), TaskScheduler.Default);
            return true;
        });
        navigator.CreateDataProperty("clipboard", Clipboard());
        return navigator;
    }
}
