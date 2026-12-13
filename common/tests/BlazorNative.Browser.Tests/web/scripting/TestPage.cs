using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;
using BlazorNative.Browser.Web.Dom;
using BlazorNative.Browser.Web.Scripting;
using BlazorNative.Html;

namespace BlazorNative.Browser.Tests.Web.Scripting;

/// <summary>
/// A page with no UI for the scripting tests: markup parsed with its scripts run, external ones from <see cref="Files"/>,
/// then shown on an <see cref="EventLoopThread"/>; script evaluated on that thread, the console collected.
/// </summary>
internal sealed class TestPage : IDisposable
{
    private readonly List<string> _console = new List<string>();

    private TestPage(Uri url, Dictionary<string, (string Text, int DelayMs)> files, IFetcher fetcher)
    {
        Thread = new EventLoopThread("test page");
        Parser = new HtmlDocumentParser("test");
        Scripting = new PageScripting(url, Parser, new ScriptEnvironment
        {
            Navigable = Navigable,
            Fetcher = fetcher,
            FetchScript = async (request, cancellation) =>
            {
                if (!files.TryGetValue(request.Url.AbsolutePath.TrimStart('/'), out var file))
                    throw new IOException("404");
                await Task.Delay(file.DelayMs, cancellation);
                return file.Text;
            },
            Console = (level, text) =>
            {
                lock (_console)
                    _console.Add($"{level}: {text}");
            },
        });
        Navigable.Page = Scripting;
    }

    /// <summary>The page's session history, and the navigations to other documents it asked for.</summary>
    public LocalNavigable Navigable { get; } = new LocalNavigable();

    public EventLoopThread Thread { get; }

    public HtmlDocumentParser Parser { get; }

    public PageScripting Scripting { get; }

    public IReadOnlyList<string> Console
    {
        get
        {
            lock (_console)
                return [.. _console];
        }
    }

    /// <summary>Parses <paramref name="markup"/> whole with its scripts, then shows the page; <paramref name="files"/> are its external scripts by path.</summary>
    public static async Task<TestPage> LoadAsync(string markup, Dictionary<string, (string Text, int DelayMs)> files = null, IFetcher fetcher = null)
    {
        var page = new TestPage(new Uri("http://test.invalid/page.html"), files ?? [], fetcher);
        page.Parser.Append(markup.AsSpan());
        page.Parser.Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await page.Scripting.ParseAsync(timeout.Token);
        await page.Scripting.FinishParsingAsync(timeout.Token);
        page.Thread.Invoke(() =>
        {
            page.Scripting.Shown(page.Thread);
            return 0;
        });
        return page;
    }

    /// <summary>Evaluates <paramref name="script"/> in the page's realm on its loop's thread, as a task would.</summary>
    public JsValue Evaluate(string script) => Thread.Invoke(() =>
    {
        Realm previous = Realm.CurrentOrNull;
        Realm.Current = Scripting.Realm;
        try
        {
            return ScriptCompiler.Evaluate(Scripting.Realm, script);
        }
        finally
        {
            Realm.Current = previous;
        }
    });

    public string Text(string script) => Conversions.ToString(Evaluate(script));

    /// <summary>Waits until <paramref name="script"/> is truthy in the page, checked on its thread.</summary>
    public async Task WaitForAsync(string script, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!Conversions.ToBoolean(Evaluate(script)))
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"'{script}' stayed false; the console: {string.Join(" | ", Console)}");
            await Task.Delay(10);
        }
    }

    public void Dispose()
    {
        Thread.Invoke(() =>
        {
            Scripting.Dispose();
            return 0;
        });
        Thread.Dispose();
    }
}
