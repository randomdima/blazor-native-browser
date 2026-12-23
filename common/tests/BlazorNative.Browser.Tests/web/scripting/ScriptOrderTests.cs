using BlazorNative.Browser.App.Model;
using BlazorNative.Browser.App.Native;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.Tests.Browser;
using BlazorNative.Browser.Web.Network;
using BlazorNative.Browser.Web.Scripting;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Tests.Web.Scripting;

/// <summary>
/// Scripts in a page from a server, as the browser loads it (its <c>PageParser</c> over the network as the body arrives,
/// <see cref="PageScripts"/>): inline, external, <c>async</c>, <c>defer</c> and <c>document.write</c> interleaved, in
/// Chromium's order (Browser-Plan WP1's gate).
/// </summary>
public sealed class ScriptOrderTests : IDisposable
{
    /// <summary>
    /// The order Chromium 158 (headless, `--dump-dom` with a virtual time budget) gives the page below, served with the
    /// same delays (2026-12-12, three runs alike).
    /// </summary>
    private const string ChromiumOrder = "inline1 micro1 timeout0 extA written-inline after-write after-write-ext written-ext inline-after-written-ext " +
        "readyState:loading inline-defer-runs-now inline-async-runs-now body-inline defer1:interactive defer2 DOMContentLoaded:interactive async1 load:complete";

    private readonly TestServer _server = new TestServer();
    private readonly WebNetwork _network = new WebNetwork();
    private readonly List<string> _console = new List<string>();

    public ScriptOrderTests()
    {
        _server.Add("order.html", "text/html", """
            <!doctype html>
            <html><head><title>order</title>
            <script>var log = []; function L(s) { log.push(s); }</script>
            <script>L('inline1'); Promise.resolve().then(() => L('micro1')); setTimeout(() => L('timeout0'), 0);</script>
            <script src="ext-a.js"></script>
            <script defer src="defer1.js"></script>
            <script async src="async1.js"></script>
            <script>document.write('<script>L("written-inline")<\/script>'); L('after-write');</script>
            <script>document.write('<script src="written-ext.js"><\/script>'); L('after-write-ext');</script>
            <script>L('inline-after-written-ext'); L('readyState:' + document.readyState);</script>
            <script defer>L('inline-defer-runs-now')</script>
            <script async>L('inline-async-runs-now')</script>
            <script defer src="defer2.js"></script>
            <script>
            document.addEventListener('DOMContentLoaded', () => L('DOMContentLoaded:' + document.readyState));
            window.addEventListener('load', () => { L('load:' + document.readyState); setTimeout(() => { document.title = log.join(' '); document.getElementById('out').textContent = log.join(' '); }, 100); });
            </script>
            </head><body><p id="out">waiting</p>
            <script>L('body-inline'); document.write('<p>written paragraph</p>');</script>
            <p>after</p>
            </body></html>
            """)
            .Add("ext-a.js", "text/javascript", "L('extA');", delayMilliseconds: 300)
            .Add("defer1.js", "text/javascript", "L('defer1:' + document.readyState);", delayMilliseconds: 200)
            .Add("async1.js", "text/javascript", "L('async1');", delayMilliseconds: 700)
            .Add("written-ext.js", "text/javascript", "L('written-ext');", delayMilliseconds: 100)
            .Add("defer2.js", "text/javascript", "L('defer2');");
    }

    [Fact]
    public async Task ScriptsRunInChromiumsOrder()
    {
        using var thread = new EventLoopThread();
        var scripts = new PageScripts(_network, () => thread, (level, text) => { lock (_console) _console.Add(text); });
        Document document = await LoadAsync(scripts, _server["order.html"], thread);
        PageScripting page = scripts.Of(document);
        await WaitAsync(() => Conversions.ToString(page.Realm.GlobalObject.Get("document").AsObject.Get("title")).StartsWith("inline1", StringComparison.Ordinal), thread);
        string title = thread.Invoke(() => Conversions.ToString(page.Realm.GlobalObject.Get("document").AsObject.Get("title")));
        Assert.Equal(ChromiumOrder, title);
        // document.write's paragraph, parsed where the script stood, and the timer's change to the DOM after load.
        string body = thread.Invoke(() => document.GetElementById("out").TextContent);
        Assert.Equal(ChromiumOrder, body);
        Assert.Empty(_console);
    }

    [Fact]
    public async Task NoRealmOutlivesItsPageAcrossNavigations()
    {
        _server.Add("busy.html", "text/html", """
            <script>
            var junk = []; for (let i = 0; i < 10000; i++) junk.push({ i, s: 'x' + i });
            setInterval(() => junk.push(1), 5);
            requestAnimationFrame(function again() { requestAnimationFrame(again); });
            Promise.resolve().then(() => {});
            </script>
            <p>busy</p>
            """);
        using var thread = new EventLoopThread();
        var scripts = new PageScripts(_network, () => thread, (_, _) => { });
        var realms = new List<WeakReference>();
        long before = 0;
        for (int i = 0; i < 30; i++)
        {
            Document document = await LoadAsync(scripts, _server["busy.html"], thread);
            realms.Add(new WeakReference(scripts.Of(document).Realm));
            await Task.Delay(20);
            thread.Invoke(() =>
            {
                scripts.DocumentUnloaded(new PageDocument(_server["busy.html"], document, [], null));
                return 0;
            });
            if (i == 9)
                before = Collect();
        }
        long after = Collect();
        int[] alive = [.. Enumerable.Range(0, realms.Count).Where(i => realms[i].IsAlive)];
        Assert.True(alive.Length == 0, $"a page's realm outlived it: pages {string.Join(", ", alive)} of {realms.Count}");
        // Twenty more pages leave no more behind than ten did (a page's own heap is about 1 MB).
        Assert.True(after - before < 4 << 20, $"the heap grew {(after - before) >> 10} KiB over 20 navigations");
    }

    /// <summary>
    /// A page left is collected though the engine keeps nodes of it that are not in its connected tree (Memory-Plan ME6),
    /// as Blazor Native's image store kept an SVG scene's elements: a shadow tree's, a template's contents', a removed
    /// subtree's with a listener, an attribute node and a mutation observer, a custom element removed, a canvas and its
    /// gradient, and the document, whose state holds the history's state and its selection.
    /// </summary>
    [Fact]
    public async Task ARealmIsCollectedThoughTheEngineKeepsNodesOfItsPageLeft()
    {
        (WeakReference realm, List<object> kept) = await LoadAndLeaveAsync();
        Collect();
        Assert.False(realm.IsAlive, "the page's realm outlived it through a node the engine kept");
        GC.KeepAlive(kept);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static async Task<(WeakReference, List<object>)> LoadAndLeaveAsync()
    {
        var page = await TestPage.LoadAsync("""
            <body><p>page</p><template id="t"><b>in a template</b></template>
            <script>
            const host = document.createElement('div');
            document.body.append(host);
            const root = host.attachShadow({ mode: 'open' });
            root.innerHTML = '<span>in a shadow tree</span>';
            root.firstChild.onclick = () => {};
            document.getElementById('t').content.firstChild.expando = { big: new Array(1000) };
            const gone = document.createElement('section');
            gone.innerHTML = '<i a="1">removed</i>';
            document.body.append(gone);
            gone.firstChild.addEventListener('click', () => {});
            const attr = gone.firstChild.getAttributeNode('a');
            new MutationObserver(() => {}).observe(gone, { childList: true, subtree: true });
            gone.remove();
            customElements.define('x-kept', class extends HTMLElement { connectedCallback() { this.seen = true; } });
            const custom = document.createElement('x-kept');
            document.body.append(custom);
            custom.remove();
            const canvas = document.createElement('canvas');
            const context = canvas.getContext('2d');
            context.fillStyle = context.createLinearGradient(0, 0, 10, 10);
            context.fillRect(0, 0, 5, 5);
            history.replaceState({ state: [1, 2, 3] }, '');
            document.getSelection().selectAllChildren(document.body);
            var kept = [root.firstChild, document.getElementById('t').content.firstChild, gone.firstChild, gone, custom, canvas, document];
            </script></body>
            """);
        var kept = new List<object>();
        for (int i = 0; i < 7; i++)
            kept.Add(((BlazorNative.Browser.Web.Dom.PlatformObject)page.Evaluate($"kept[{i}]").O).Native);
        var realm = new WeakReference(page.Scripting.Realm);
        page.Dispose();
        return (realm, kept);
    }

    private static long Collect()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        return GC.GetTotalMemory(forceFullCollection: true);
    }

    /// <summary>Loads a page as the content area does: opened streaming, parsed with its scripts, then shown on <paramref name="thread"/>.</summary>
    private async Task<Document> LoadAsync(PageScripts scripts, Uri url, EventLoopThread thread)
    {
        IPageLoader loader = new NetworkPageLoader(_network);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        PageResponse response = await loader.OpenAsync(new PageRequest(url), timeout.Token);
        Document document = await PageParser.ParseAsync(response, "page", scripts, timeout.Token);
        thread.Invoke(() =>
        {
            scripts.DocumentLoaded(new PageDocument(url, document, [], null));
            return 0;
        });
        return document;
    }

    private static async Task WaitAsync(Func<bool> condition, EventLoopThread thread, int timeoutMs = 10_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!thread.Invoke(condition))
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("the page's scripts did not finish");
            await Task.Delay(20);
        }
    }

    public void Dispose()
    {
        _network.Dispose();
        _server.Dispose();
    }
}
