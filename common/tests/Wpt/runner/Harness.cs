using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.Web.Dom;
using BlazorNative.Browser.Web.Scripting;
using BlazorNative.Html;

namespace Wpt;

/// <summary>
/// Runs one test file through the browser's scripting (2-web/scripting): on an event loop of its own, testharness.js
/// reporting through a completion callback in place of <c>testharnessreport.js</c>, as the suite's own runners substitute it.
/// </summary>
/// <remarks>
/// A script test runs in a <see cref="ShellGlobal"/>, a window global with no <c>document</c>, so testharness.js takes its
/// shell environment. A page test is parsed with its scripts by <see cref="PageScripting"/> and runs on the DOM's
/// bindings, with no view; in a laid-out subset (<paramref name="layout"/>) with the engine's view of its document, laid out
/// at <see cref="Viewport"/> at each frame of its loop, its sheets and images read from the suite, and the engine's
/// interaction on it, which testdriver.js drives (<see cref="TestDriverVendor"/>).
/// </remarks>
sealed class Harness(string suite, bool layout = false)
{
    /// <summary>The viewport of a laid-out page test, in CSS px: the suite's reference size.</summary>
    static readonly (int Width, int Height) Viewport = (800, 600);

    /// <summary>The suite's own timeouts (its docs, "writing-tests/testharness-api"): 10 s, 60 s for <c>timeout=long</c>.</summary>
    static readonly TimeSpan Normal = TimeSpan.FromSeconds(10), Long = TimeSpan.FromSeconds(60);

    /// <summary>
    /// What the runner waits beyond the suite's timeout: a page test's testharness.js times out by itself at the same 10 s
    /// and reports its subtests then, which a runner timing out at the same moment would race (found at WP2).
    /// </summary>
    static readonly TimeSpan Grace = TimeSpan.FromSeconds(5);

    const string Origin = "http://web-platform.test/";

    const string Reporter = """
        add_completion_callback(function (tests, status) {
            __wptReport(JSON.stringify({
                status: status.status,
                message: status.message,
                tests: tests.map(function (t) { return { name: t.name, status: t.status, message: t.message }; })
            }));
        });
        """;

    /// <summary>
    /// testdriver.js's vendor part (served as <c>/resources/testdriver-vendor.js</c>, as the suite's runners substitute it):
    /// clicks, keys and action sequences as the engine's input on the page's interaction (<see cref="InstallInput"/>), a
    /// tick at a time with a task between; element origins at their in-view centre. With no interaction (a page not laid
    /// out) the calls reject, as a vendor without the feature does.
    /// </summary>
    const string TestDriverVendor = """
        (function () {
            var named = { '\uE003': 'Backspace', '\uE004': 'Tab', '\uE006': 'Enter', '\uE007': 'Enter', '\uE00C': 'Escape', '\uE00D': 'Space',
                '\uE00E': 'PageUp', '\uE00F': 'PageDown', '\uE010': 'End', '\uE011': 'Home', '\uE012': 'ArrowLeft', '\uE013': 'ArrowUp',
                '\uE014': 'ArrowRight', '\uE015': 'ArrowDown', '\uE017': 'Delete' };
            var modifier = { '\uE008': 'Shift', '\uE050': 'Shift', '\uE009': 'Control', '\uE051': 'Control', '\uE00A': 'Alt', '\uE052': 'Alt', '\uE03D': 'Meta', '\uE053': 'Meta' };
            var held = [], px = 0, py = 0;
            function key(down, value) {
                var m = modifier[value];
                if (m) {
                    held = held.filter(function (h) { return h !== m; });
                    if (down) held.push(m);
                    __wptKey(down, m, 0, held.join('+'));
                    return;
                }
                if (value === ' ') value = '\uE00D';
                __wptKey(down, named[value] || '', named[value] ? 0 : value.codePointAt(0), held.join('+'));
            }
            function centre(e) {
                var r = e.getClientRects()[0] || e.getBoundingClientRect();
                return [r.left + r.width / 2, r.top + r.height / 2];
            }
            var internal = window.test_driver_internal;
            internal.in_automation = true;
            internal.click = async function (element, coords) {
                await loaded();
                __wptPointerType('mouse');
                __wptPointer('move', coords.x, coords.y, 0);
                __wptPointer('down', coords.x, coords.y, 0);
                __wptPointer('up', coords.x, coords.y, 0);
            };
            internal.send_keys = async function (element, keys) {
                await loaded();
                element.focus();
                for (var c of keys) { key(true, c); key(false, c); }
            };
            function loaded() {
                return document.readyState === 'complete' ? Promise.resolve() : new Promise(function (resolve) { window.addEventListener('load', resolve); });
            }
            internal.action_sequence = async function (sources) {
                await loaded();
                var ticks = 0;
                for (var s of sources) ticks = Math.max(ticks, s.actions.length);
                for (var i = 0; i < ticks; i++) {
                    var pause = 0;
                    for (var s of sources) {
                        var a = s.actions[i];
                        if (!a) continue;
                        if (a.type === 'pause') { pause = Math.max(pause, a.duration || 0); continue; }
                        if (s.type === 'key') key(a.type === 'keyDown', a.value);
                        else if (s.type === 'pointer' || s.type === 'wheel') {
                            __wptPointerType(s.parameters && s.parameters.pointerType || 'mouse');
                            if (a.type === 'pointerMove' || a.type === 'scroll') {
                                var x = a.x || 0, y = a.y || 0;
                                if (a.origin === 'pointer') { x += px; y += py; }
                                else if (a.origin && a.origin !== 'viewport') { var c = centre(a.origin); x += c[0]; y += c[1]; }
                                px = Math.floor(x); py = Math.floor(y);
                                if (a.type === 'scroll') __wptWheel(px, py, a.deltaX || 0, a.deltaY || 0);
                                else __wptPointer('move', px, py, 0);
                                pause = Math.max(pause, a.duration || 0);
                            } else if (a.type === 'pointerDown' || a.type === 'pointerUp')
                                __wptPointer(a.type === 'pointerDown' ? 'down' : 'up', px, py, a.button || 0);
                        }
                    }
                    await new Promise(function (resolve) { setTimeout(resolve, pause); });
                }
            };
        })();
        """;

    public async Task<TestResult> RunAsync(WptTest test)
    {
        long start = Stopwatch.GetTimestamp();
        var report = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var console = new List<string>();
        var environment = new ScriptEnvironment
        {
            FetchScript = (request, _) => Task.FromResult(Read(request.Url)),
            Fetcher = new SuiteFetcher(suite),
            // Tests run four at a time on one origin: each its own localStorage, as each runs in a fresh profile in the suite's runners.
            StoragePartition = new object(),
            Console = (level, text) =>
            {
                lock (console)
                    console.Add($"{level}: {text}");
            },
        };
        bool windowScript = test.Kind == TestKind.Script && test.Path.EndsWith(".window.js", StringComparison.Ordinal);
        var url = new Uri(Origin + (windowScript ? test.Path[..^".js".Length] + ".html" : test.Path));
        using var thread = new EventLoopThread("wpt");
        IDisposable global = null;
        List<Subtest> subtests;
        try
        {
            string failed = test.Kind == TestKind.Script && !windowScript ? Script(test, url, environment, thread, report, console, out global) : await PageAsync(test, url, environment, thread, report, console, g => global = g, windowScript ? WindowWrapper(test) : null);
            // A page whose scripts threw while it loaded has a broken harness: reported now rather than after the timeout,
            // unless the test lets testharness.js take uncaught exceptions (its setup's allow_uncaught_exception).
            if (failed == null && (test.Kind == TestKind.Page || windowScript) && !report.Task.IsCompleted && !AllowsUncaught(test) && FirstError(console) is { } error)
                failed = "the page's scripts threw while it loaded: " + error;
            if (failed != null)
                subtests = [new Subtest(Subtest.HarnessName, "ERROR", failed)];
            else if (await Task.WhenAny(report.Task, Task.Delay((test.LongTimeout ? Long : Normal) + Grace)) == report.Task)
                subtests = Parse(report.Task.Result);
            else
                subtests = [new Subtest(Subtest.HarnessName, "TIMEOUT", Last(console) + First(console))];
        }
        catch (Exception e)
        {
            subtests = [new Subtest(Subtest.HarnessName, "ERROR", $"runner: {e.GetType().Name}: {e.Message}")];
        }
        finally
        {
            thread.Invoke(() =>
            {
                global?.Dispose();
                return 0;
            });
        }
        return new TestResult(test, subtests, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }

    /// <summary>A script test: testharness.js, the reporter, its <c>META</c> scripts and the file, in a shell global; an error that stops it, else null.</summary>
    string Script(WptTest test, Uri url, ScriptEnvironment environment, EventLoopThread thread, TaskCompletionSource<string> report, List<string> console, out IDisposable global)
    {
        var shell = thread.Invoke(() =>
        {
            var g = new ShellGlobal(url, environment);
            g.Attach(thread);
            return g;
        });
        global = shell;
        return thread.Invoke(() =>
        {
            InstallReport(shell.Realm, report);
            shell.RunScript(Read(new Uri(Origin + "resources/testharness.js")), "testharness.js");
            if (!IsFunction(shell.Realm, "add_completion_callback"))
                return "testharness.js did not start" + First(console);
            shell.RunScript(Reporter, "testharnessreport.js");
            foreach (string script in test.Scripts)
                shell.RunScript(Read(new Uri(url, script)), script);
            shell.RunScript(File.ReadAllText(Path.Combine(suite, test.Path)), Path.GetFileName(test.Path));
            return null;
        });
    }

    /// <summary>A page test: parsed with its scripts (the reporter served as <c>testharnessreport.js</c>), then shown on the loop's thread.</summary>
    /// <summary>
    /// The page the suite's server makes of a <c>.window.js</c> test (<c>NAME.window.html</c>): testharness.js, the reporter,
    /// the <c>META: script</c>s and the file, in a document, as the suite's own runners load it.
    /// </summary>
    static string WindowWrapper(WptTest test)
    {
        var page = new System.Text.StringBuilder("<!doctype html>\n<meta charset=utf-8>\n<script src=\"/resources/testharness.js\"></script>\n<script src=\"/resources/testharnessreport.js\"></script>\n");
        foreach (string script in test.Scripts)
            page.Append("<script src=\"").Append(script).Append("\"></script>\n");
        page.Append("<div id=log></div>\n<script src=\"").Append(Path.GetFileName(test.Path)).Append("\"></script>\n");
        return page.ToString();
    }

    async Task<string> PageAsync(WptTest test, Uri url, ScriptEnvironment environment, EventLoopThread thread, TaskCompletionSource<string> report, List<string> console, Action<IDisposable> keep, string markup = null)
    {
        var parser = new HtmlDocumentParser(Path.GetFileName(test.Path));
        var page = new PageScripting(url, parser, environment);
        keep(page);
        InstallReport(page.Realm, report);
        var interaction = new StrongBox<BlazorNative.Interaction>();
        if (layout)
            InstallInput(page.Realm, interaction);
        parser.Append((markup ?? File.ReadAllText(Path.Combine(suite, test.Path))).AsSpan());
        parser.Close();
        using var timeout = new CancellationTokenSource(Normal);
        await page.ParseAsync(timeout.Token);
        await page.FinishParsingAsync(timeout.Token);
        return thread.Invoke(() =>
        {
            BlazorNative.DocumentView view = layout ? LaidOut(page.Document, url, thread) : null;
            interaction.Value = view == null ? null : new BlazorNative.Interaction(view, view.Style);
            page.Shown(thread, view, view == null ? null : () => interaction.Value);
            return IsFunction(page.Realm, "add_completion_callback") ? null : "testharness.js did not start" + First(console);
        });
    }

    /// <summary>The engine's view of a page test's document, laid out now and at each frame of <paramref name="thread"/>; on its thread.</summary>
    BlazorNative.DocumentView LaidOut(BlazorNative.Dom.Document document, Uri url, EventLoopThread thread)
    {
        // A text port per test: each runs on a thread of its own, and a port is used by one thread.
        var text = BlazorNative.Text.TextPort.Load(Path.Combine(AppContext.BaseDirectory, "fonts"));
        BlazorNative.DocumentView view = BlazorNative.DocumentLoader.Load(url.AbsoluteUri, document, text, new SuiteResources(suite), new BlazorNative.Diagnostics());
        thread.Update = () => view.Update(Viewport.Width, Viewport.Height);
        thread.Update();
        return view;
    }

    /// <summary>A laid-out page's sheets and images: the suite's files under the test origin.</summary>
    sealed class SuiteResources(string suite) : BlazorNative.Images.IResourcePort
    {
        public byte[] Load(string url, string documentLocation)
        {
            var at = new Uri(new Uri(documentLocation), url);
            string file = Path.Combine(suite, Uri.UnescapeDataString(at.AbsolutePath).TrimStart('/'));
            return at.AbsoluteUri.StartsWith(Origin, StringComparison.Ordinal) && File.Exists(file) ? File.ReadAllBytes(file) : throw new FileNotFoundException(at.AbsoluteUri);
        }

        public string Locate(string url, string documentLocation) => new Uri(new Uri(documentLocation), url).AbsoluteUri;
    }

    /// <summary>
    /// <c>fetch</c> and <c>XMLHttpRequest</c> in a test: the suite's files by path under the test origin, a missing one a 404;
    /// the suite's Python handlers (<c>.py</c>) are not run, so their requests are 404s too.
    /// </summary>
    sealed class SuiteFetcher(string suite) : IFetcher
    {
        public Task<FetchResponse> FetchAsync(FetchRequest request, CancellationToken cancellation)
        {
            if (!request.Url.AbsoluteUri.StartsWith(Origin, StringComparison.Ordinal))
                return Task.FromException<FetchResponse>(new IOException("only the test origin is served"));
            string path = Uri.UnescapeDataString(request.Url.AbsolutePath).TrimStart('/');
            string file = Path.Combine(suite, path);
            if (path == "resources/testharnessreport.js")
                return Task.FromResult(Respond(request, 200, "OK", "text/javascript", System.Text.Encoding.UTF8.GetBytes(Reporter)));
            if (path == "resources/testdriver-vendor.js")
                return Task.FromResult(Respond(request, 200, "OK", "text/javascript", System.Text.Encoding.UTF8.GetBytes(TestDriverVendor)));
            if (path == "xhr/resources/delay.py")
                return DelayAsync(request, cancellation);
            if (path.EndsWith(".py", StringComparison.Ordinal) || !File.Exists(file))
                return Task.FromResult(Respond(request, 404, "Not Found", "text/plain", System.Text.Encoding.UTF8.GetBytes("not found")));
            string type = Path.GetExtension(file) switch
            {
                ".json" => "application/json", ".js" => "text/javascript", ".html" or ".htm" => "text/html", ".css" => "text/css", ".txt" => "text/plain", ".xml" => "application/xml", _ => "application/octet-stream",
            };
            return Task.FromResult(Respond(request, 200, "OK", type, request.Method == "HEAD" ? [] : File.ReadAllBytes(file)));
        }

        /// <summary>
        /// The xhr tests' <c>delay.py</c>, the one handler served, as their timeouts race its answer (Tech-Debt W36): its text
        /// after <c>ms</c> milliseconds (500 by default). Answered at once, as other handlers' 404s are, its <c>load</c> raced
        /// the tests' aborts and won whenever the page's timers ran late.
        /// </summary>
        static async Task<FetchResponse> DelayAsync(FetchRequest request, CancellationToken cancellation)
        {
            string ms = System.Web.HttpUtility.ParseQueryString(request.Url.Query)["ms"];
            await Task.Delay(TimeSpan.FromMilliseconds(double.TryParse(ms, System.Globalization.CultureInfo.InvariantCulture, out double delay) ? delay : 500), cancellation);
            return Respond(request, 200, "OK", "text/plain", "TEST_DELAY"u8.ToArray());
        }

        static FetchResponse Respond(FetchRequest request, int status, string text, string type, byte[] body)
            => new FetchResponse(request.Url, status, text, [new KeyValuePair<string, string>("Content-Type", type), new KeyValuePair<string, string>("Content-Length", body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))], body);
    }

    string Read(Uri url)
    {
        if (url.AbsolutePath == "/resources/testharnessreport.js")
            return Reporter;
        if (url.AbsolutePath == "/resources/testdriver-vendor.js")
            return TestDriverVendor;
        if (url.Scheme == "data")
            return DataUrlText(url.OriginalString["data:".Length..]);
        string file = Path.Combine(suite, url.AbsolutePath.TrimStart('/'));
        // A script from a Python handler is a 404, as fetch's are (SuiteFetcher): its source is no script.
        return !url.AbsolutePath.EndsWith(".py", StringComparison.Ordinal) && File.Exists(file) ? File.ReadAllText(file) : throw new IOException($"404 {url.AbsolutePath}");
    }

    /// <summary>A <c>data:</c> URL's body as text (Fetch §4.2's data: URL processor, its media type ignored), as the browser's network layer serves it.</summary>
    static string DataUrlText(string data)
    {
        int comma = data.IndexOf(',');
        if (comma < 0)
            throw new IOException("a data: URL without a comma");
        string body = Uri.UnescapeDataString(data[(comma + 1)..]);
        return data[..comma].TrimEnd().EndsWith(";base64", StringComparison.OrdinalIgnoreCase) ? System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(body)) : body;
    }

    static void InstallReport(Realm realm, TaskCompletionSource<string> report)
        => realm.Method(realm.GlobalObject, "__wptReport", 1, (_, a) =>
        {
            report.TrySetResult(Conversions.ToString(Realm.Arg(a, 0)));
            return JsValue.Undefined;
        });

    static bool IsFunction(Realm realm, string name) => realm.GlobalObject.Get(name).O is JsFunction;

    /// <summary>
    /// The input <see cref="TestDriverVendor"/> sends, delivered to the page's interaction at once once it is shown (the vendor
    /// waits for the page's load): a pointer's move, press and release at a point in CSS px (the ratio is 1), the wheel, and
    /// a key by the engine's name or the character it types.
    /// </summary>
    static void InstallInput(Realm realm, StrongBox<BlazorNative.Interaction> shown)
    {
        BlazorNative.Interaction interaction = null;
        void Shown() => interaction = shown.Value ?? throw JsException.TypeError("the page is not shown yet");
        realm.Method(realm.GlobalObject, "__wptPointer", 4, (_, a) =>
        {
            Shown();
            int x = (int)Conversions.ToNumber(Realm.Arg(a, 1)), y = (int)Conversions.ToNumber(Realm.Arg(a, 2)), button = (int)Conversions.ToNumber(Realm.Arg(a, 3));
            switch (Conversions.ToString(Realm.Arg(a, 0)))
            {
                case "move":
                    interaction.PointerMove(x, y);
                    break;
                case "down":
                    interaction.PointerDown(button, x, y);
                    break;
                default:
                    interaction.PointerUp(button, x, y);
                    break;
            }
            return JsValue.Undefined;
        });
        realm.Method(realm.GlobalObject, "__wptPointerType", 1, (_, a) =>
        {
            Shown();
            interaction.Touch = Conversions.ToString(Realm.Arg(a, 0)) == "touch";
            return JsValue.Undefined;
        });
        realm.Method(realm.GlobalObject, "__wptWheel", 4, (_, a) =>
        {
            Shown();
            int x = (int)Conversions.ToNumber(Realm.Arg(a, 0)), y = (int)Conversions.ToNumber(Realm.Arg(a, 1));
            int notchesX = Math.Sign((int)Conversions.ToNumber(Realm.Arg(a, 2))), notchesY = Math.Sign((int)Conversions.ToNumber(Realm.Arg(a, 3)));
            interaction.Wheel(notchesX, notchesY, x, y);
            return JsValue.Undefined;
        });
        realm.Method(realm.GlobalObject, "__wptKey", 4, (_, a) =>
        {
            Shown();
            bool down = Conversions.ToBoolean(Realm.Arg(a, 0));
            string name = Conversions.ToString(Realm.Arg(a, 1));
            int text = (int)Conversions.ToNumber(Realm.Arg(a, 2));
            var modifiers = BlazorNative.UiModifiers.None;
            foreach (string m in Conversions.ToString(Realm.Arg(a, 3)).Split('+', StringSplitOptions.RemoveEmptyEntries))
                modifiers |= Enum.Parse<BlazorNative.UiModifiers>(m);
            BlazorNative.UiKey key = Enum.TryParse(name, out BlazorNative.UiKey k) ? k : BlazorNative.UiKey.Other;
            if (key == BlazorNative.UiKey.Space)
                text = ' ';
            if (down)
                interaction.KeyDown(key, modifiers, text);
            else
                interaction.KeyUp(key, modifiers, text);
            return JsValue.Undefined;
        });
    }

    static List<Subtest> Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        var subtests = new List<Subtest>
        {
            new Subtest(Subtest.HarnessName, Statuses.Harness(root.GetProperty("status").GetInt32()), Text(root, "message")),
        };
        foreach (JsonElement t in root.GetProperty("tests").EnumerateArray())
            subtests.Add(new Subtest(Text(t, "name"), Statuses.Subtest(t.GetProperty("status").GetInt32()), Text(t, "message")));
        return subtests;
    }

    static string Text(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    bool AllowsUncaught(WptTest test) => File.ReadAllText(Path.Combine(suite, test.Path)).Contains("allow_uncaught_exception", StringComparison.Ordinal);

    static string FirstError(List<string> console)
    {
        lock (console)
            return console.FirstOrDefault(line => line.StartsWith("Error: Uncaught", StringComparison.Ordinal));
    }

    static string First(List<string> console)
    {
        lock (console)
            return console.Count == 0 ? "" : "; the console's first: " + console[0];
    }

    static string Last(List<string> console)
    {
        lock (console)
            return console.Count == 0 ? "no result" : "no result; the console's last: " + console[^1];
    }
}
