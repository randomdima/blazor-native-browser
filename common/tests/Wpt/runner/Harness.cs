using System.Diagnostics;
using System.Text.Json;
using BlazorNative.Browser.JavaScript;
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
/// bindings, with no view.
/// </remarks>
sealed class Harness(string suite)
{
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

    public async Task<TestResult> RunAsync(WptTest test)
    {
        long start = Stopwatch.GetTimestamp();
        var report = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var console = new List<string>();
        var environment = new ScriptEnvironment
        {
            FetchScript = (request, _) => Task.FromResult(Read(request.Url)),
            Console = (level, text) =>
            {
                lock (console)
                    console.Add($"{level}: {text}");
            },
        };
        var url = new Uri(Origin + test.Path);
        using var thread = new EventLoopThread("wpt");
        IDisposable global = null;
        List<Subtest> subtests;
        try
        {
            string failed = test.Kind == TestKind.Script ? Script(test, url, environment, thread, report, console, out global) : await PageAsync(test, url, environment, thread, report, console, g => global = g);
            // A page whose scripts threw while it loaded has a broken harness: reported now rather than after the timeout.
            if (failed == null && test.Kind == TestKind.Page && !report.Task.IsCompleted && FirstError(console) is { } error)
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
    async Task<string> PageAsync(WptTest test, Uri url, ScriptEnvironment environment, EventLoopThread thread, TaskCompletionSource<string> report, List<string> console, Action<IDisposable> keep)
    {
        var parser = new HtmlDocumentParser(Path.GetFileName(test.Path));
        var page = new PageScripting(url, parser, environment);
        keep(page);
        InstallReport(page.Realm, report);
        parser.Append(File.ReadAllText(Path.Combine(suite, test.Path)).AsSpan());
        parser.Close();
        using var timeout = new CancellationTokenSource(Normal);
        await page.ParseAsync(timeout.Token);
        await page.FinishParsingAsync(timeout.Token);
        return thread.Invoke(() =>
        {
            page.Shown(thread);
            return IsFunction(page.Realm, "add_completion_callback") ? null : "testharness.js did not start" + First(console);
        });
    }

    string Read(Uri url)
    {
        if (url.AbsolutePath == "/resources/testharnessreport.js")
            return Reporter;
        string file = Path.Combine(suite, url.AbsolutePath.TrimStart('/'));
        return File.Exists(file) ? File.ReadAllText(file) : throw new IOException($"404 {url.AbsolutePath}");
    }

    static void InstallReport(Realm realm, TaskCompletionSource<string> report)
        => realm.Method(realm.GlobalObject, "__wptReport", 1, (_, a) =>
        {
            report.TrySetResult(Conversions.ToString(Realm.Arg(a, 0)));
            return JsValue.Undefined;
        });

    static bool IsFunction(Realm realm, string name) => realm.GlobalObject.Get(name).O is JsFunction;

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
