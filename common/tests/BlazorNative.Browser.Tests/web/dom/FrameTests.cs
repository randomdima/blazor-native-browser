using System.Text;
using BlazorNative.Browser.Tests.Web.Scripting;
using BlazorNative.Browser.Web.Dom;

namespace BlazorNative.Browser.Tests.Web.Dom;

/// <summary>
/// Jsfiddle-Plan JF4: an iframe is a browsing context with its own window and realm, loaded asynchronously through the
/// page's fetcher; its window and document seen from the page and the page from it, its <c>load</c>, navigation by a
/// form's and a link's target, and messages between the two.
/// </summary>
public sealed class FrameTests
{
    /// <summary>Pages by path under the test page's origin; each request kept, a POST with its body.</summary>
    private sealed class PageFetcher(Dictionary<string, string> pages) : IFetcher
    {
        public List<string> Requests { get; } = [];

        public Task<FetchResponse> FetchAsync(FetchRequest request, CancellationToken cancellation)
        {
            string path = request.Url.AbsolutePath.TrimStart('/');
            lock (Requests)
                Requests.Add($"{request.Method} {path}{request.Url.Query} {request.Destination}" + (request.Body is { } body ? " " + Encoding.UTF8.GetString(body) : ""));
            if (!pages.TryGetValue(path, out string page))
                return Task.FromResult(new FetchResponse(request.Url, 404, "Not Found", [new("Content-Type", "text/plain")], Encoding.UTF8.GetBytes("missing")));
            return Task.FromResult(new FetchResponse(request.Url, 200, "OK", [new("Content-Type", "text/html; charset=utf-8")], Encoding.UTF8.GetBytes(page)));
        }
    }

    /// <summary>The page loaded, its elements with an id as globals (the window has no named properties for them yet, Tech-Debt W22).</summary>
    private static async Task<TestPage> LoadAsync(string markup, PageFetcher fetcher)
    {
        TestPage page = await TestPage.LoadAsync(markup, fetcher: fetcher);
        await page.WaitForAsync("document.readyState === 'complete'");
        page.Evaluate("for (const e of document.querySelectorAll('[id]')) window[e.id] = e;");
        return page;
    }

    [Fact]
    public async Task AFrameHasItsOwnWindowAndRealmSeenFromThePageAndThePageFromIt()
    {
        var fetcher = new PageFetcher(new()
        {
            ["child.html"] = "<!DOCTYPE html><p id=c>child</p><script>window.value = 42; window.parentSeen = parent.document.title; window.arrays = [] instanceof parent.Array;</script>",
        });
        using TestPage page = await LoadAsync("<!DOCTYPE html><title>page</title><iframe id=a name=first src=child.html></iframe><iframe id=b></iframe>", fetcher);
        await page.WaitForAsync("a.contentWindow.value === 42");
        Assert.Equal("2|true|true|true|true|true|true|42|page|false|c|true|about:blank|true|true|http://test.invalid/child.html|first", page.Text("""
            var w = a.contentWindow, r = [];
            r.push(frames.length, frames[0] === w, window[1] === b.contentWindow, first === w, w !== window, w.parent === window, w.top === window,
                w.value, w.parentSeen, w.arrays, a.contentDocument.getElementById('c').id, w.frameElement === a,
                b.contentDocument.URL, b.contentDocument.body !== null, a.contentWindow === a.contentWindow, w.location.href, w.name);
            r.join('|')
            """));
        Assert.Equal("true|true|1", page.Text("""
            var w = a.contentWindow;
            [window.parent === window, window.top === window, w.document.querySelectorAll('p').length].join('|')
            """));
    }

    [Fact]
    public async Task TheElementsLoadFiresBeforeThePagesAndADynamicFrameLoads()
    {
        var fetcher = new PageFetcher(new() { ["child.html"] = "<!DOCTYPE html><script>window.ready = 'yes'</script>" });
        using TestPage page = await LoadAsync("""
            <!DOCTYPE html><script>window.log = []; addEventListener('load', () => log.push('page'));</script>
            <iframe id=a src=child.html onload="log.push('frame:' + this.contentWindow.ready)"></iframe>
            <iframe id=b onload="log.push('blank')"></iframe>
            """, fetcher);
        await page.WaitForAsync("log.includes('page')");
        page.Evaluate("""
            var d = document.createElement('iframe');
            d.onload = () => log.push('dynamic:' + d.contentWindow.ready + ':' + d.contentWindow.location.pathname);
            d.src = 'child.html';
            document.body.appendChild(d);
            """);
        await page.WaitForAsync("log.some(e => e.startsWith('dynamic'))");
        string log = page.Text("log.join()");
        Assert.Contains("frame:yes", log);
        Assert.Contains("blank", log);
        Assert.True(log.IndexOf("frame:yes", StringComparison.Ordinal) < log.IndexOf("page", StringComparison.Ordinal), log);
        Assert.EndsWith("dynamic:yes:/child.html", log);
        Assert.Equal("0", page.Text("d.remove(); frames.length - 2"));
    }

    [Fact]
    public async Task AFormPostsIntoTheFrameItsTargetNamesAndALinkNavigatesIt()
    {
        var fetcher = new PageFetcher(new()
        {
            ["post.html"] = "<!DOCTYPE html><p id=r>posted</p>",
            ["next.html"] = "<!DOCTYPE html><p id=r>next</p>",
        });
        using TestPage page = await LoadAsync("""
            <!DOCTYPE html>
            <form id=f method=post action="post.html?x=1" target=result hidden></form>
            <input name=title form=f value="a b">
            <a id=l href=next.html target=result>next</a>
            <iframe name=result></iframe>
            """, fetcher);
        page.Evaluate("f.submit()");
        await page.WaitForAsync("frames[0].document.getElementById('r') !== null");
        Assert.Equal("posted|http://test.invalid/post.html?x=1", page.Text("[frames[0].document.getElementById('r').textContent, frames[0].location.href].join('|')"));
        Assert.Contains("POST post.html?x=1 iframe title=a+b", fetcher.Requests);
        page.Evaluate("l.click()");
        await page.WaitForAsync("frames[0].document.getElementById('r')?.textContent === 'next'");
        page.Evaluate("frames[0].location.href = 'post.html?x=2'");
        await page.WaitForAsync("frames[0].location.search === '?x=2'");
        Assert.Empty(page.Navigable.Navigations);
        Assert.Equal("http://test.invalid/page.html", page.Text("location.href"));
    }

    [Fact]
    public async Task FramesMessageEachOtherWithTheirSourceAndOrigin()
    {
        var fetcher = new PageFetcher(new()
        {
            ["child.html"] = """
                <!DOCTYPE html><script>
                window.got = [];
                addEventListener('message', e => { got.push(e.data + ':' + (e.source === parent) + ':' + e.origin); });
                parent.postMessage({ hello: 'from child' }, '*');
                </script>
                """,
        });
        using TestPage page = await TestPage.LoadAsync("""
            <!DOCTYPE html><script>
            window.got = [];
            addEventListener('message', e => {
                got.push(e.data.hello + ':' + (e.source === frames[0]) + ':' + e.origin);
                e.source.postMessage('reply', '/');
                e.source.postMessage('dropped', 'http://elsewhere.invalid');
            });
            </script><iframe src=child.html></iframe>
            """, fetcher: fetcher);
        await page.WaitForAsync("got.length === 1 && frames[0].got.length === 1");
        await Task.Delay(100);
        Assert.Equal("from child:true:http://test.invalid", page.Text("got.join()"));
        Assert.Equal("reply:true:http://test.invalid", page.Text("frames[0].got.join()"));
    }

    /// <summary>
    /// Jsfiddle-Plan JF5: a navigation commits before the document is parsed, so a message the frame's script posts while
    /// its document still loads has the frame's current window as its <c>source</c> (a result frame's console relayed to
    /// its page, which compares the two).
    /// </summary>
    [Fact]
    public async Task AFramesDocumentIsItsWindowWhileItIsStillParsed()
    {
        var fetcher = new PageFetcher(new()
        {
            ["child.html"] = """
                <!DOCTYPE html><script>window.selfSeen = parent.frames[0] === window; parent.postMessage('early', '*');</script>
                <script src=slow.js></script><p id=late>late</p>
                """,
        });
        var files = new Dictionary<string, (string Text, int DelayMs)> { ["slow.js"] = ("window.slow = true", 1500) };
        using TestPage page = await TestPage.LoadAsync("""
            <!DOCTYPE html><script>
            window.got = [];
            addEventListener('message', e => got.push([e.data, e.source === frames[0], frames[0].document.getElementById('late') === null, frames[0].selfSeen].join(':')));
            </script><iframe src=child.html></iframe>
            """, files, fetcher);
        await page.WaitForAsync("got.length === 1");
        Assert.Equal("early:true:true:true", page.Text("got.join()"));
    }

    [Fact]
    public async Task AFrameRemovedIsUnloadedAndAnAboutBlankFrameInheritsTheOrigin()
    {
        var fetcher = new PageFetcher(new() { ["child.html"] = "<!DOCTYPE html><script>addEventListener('unload', () => parent.unloaded = true)</script>" });
        using TestPage page = await LoadAsync("<!DOCTYPE html><iframe id=a src=child.html></iframe><iframe id=b></iframe>", fetcher);
        await page.WaitForAsync("a.contentDocument.readyState === 'complete' && a.contentWindow.location.pathname === '/child.html'");
        Assert.Equal("http://test.invalid|http://test.invalid", page.Text("[b.contentWindow.origin, a.contentWindow.origin].join('|')"));
        page.Evaluate("a.remove()");
        Assert.Equal("true|true|1", page.Text("[window.unloaded, a.contentWindow === null, frames.length].join('|')"));
    }

    [Fact]
    public async Task CheckedSetBeforeTypeSurvivesTheTypeChange()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><form id=f></form>");
        page.Evaluate("window.f = document.getElementById('f')");
        Assert.Equal("true|true|p=0", page.Text("""
            var e = document.createElement('input');
            e.checked = true;
            e.setAttribute('type', 'radio');
            var b = e.checked;
            e.name = 'p'; e.value = '0'; e.setAttribute('form', 'f');
            document.body.appendChild(e);
            [b, e.checked, [...new FormData(f)].map(p => p.join('=')).join()].join('|')
            """));
    }
}
