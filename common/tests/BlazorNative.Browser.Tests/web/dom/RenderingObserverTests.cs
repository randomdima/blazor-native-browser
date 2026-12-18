using BlazorNative.Browser.Tests.Web.Scripting;
using BlazorNative.Browser.Web.Dom;

namespace BlazorNative.Browser.Tests.Web.Dom;

/// <summary>
/// Jsfiddle-Plan JF2: <c>ResizeObserver</c> and <c>IntersectionObserver</c> follow their specifications' steps at each
/// rendering update of a laid-out page, not once per target.
/// </summary>
public class RenderingObserverTests
{
    private static Task<TestPage> LaidOutAsync(string body) => TestPage.LoadAsync($"<!doctype html><html><body style=\"margin:0\">{body}</body></html>", viewport: (800, 600));

    [Fact]
    public async Task ResizeObserverReportsEachChangeOfTheObservedBox()
    {
        using TestPage page = await LaidOutAsync("""<div id="a" style="width:100px;height:50px;padding:10px;border:2px solid"></div>""");
        page.Evaluate("""
            window.log = [];
            var a = document.getElementById('a');
            new ResizeObserver(entries => {
                var r = entries[0].contentRect;
                log.push('content ' + r.x + ',' + r.y + ' ' + r.width + 'x' + r.height + ' ' + entries[0].contentBoxSize[0].inlineSize);
            }).observe(a);
            new ResizeObserver(entries => log.push('border ' + entries[0].borderBoxSize[0].inlineSize + 'x' + entries[0].borderBoxSize[0].blockSize)).observe(a, { box: 'border-box' });
            """);
        await page.WaitForAsync("log.length >= 2");
        page.Evaluate("a.style.marginLeft = '30px'; setTimeout(() => { a.style.width = '200px'; }, 50);");
        await page.WaitForAsync("log.length >= 4");
        page.Evaluate("a.style.padding = '0'");
        await page.WaitForAsync("log.length >= 5");
        Assert.Equal("content 10,10 100x50 100|border 124x74|content 10,10 200x50 200|border 224x74|border 204x54", page.Text("log.join('|')"));
    }

    [Fact]
    public async Task ResizeObserverGoesDeeperThenReportsTheLoopLimit()
    {
        using TestPage page = await LaidOutAsync("""<div id="outer" style="width:100px"><div id="inner" style="height:10px"></div></div>""");
        page.Evaluate("""
            window.log = [];
            window.onerror = message => log.push('error ' + message);
            var outer = document.getElementById('outer'), inner = document.getElementById('inner');
            var rounds = 0;
            var observer = new ResizeObserver(entries => {
                log.push(entries.map(e => e.target.id + ' ' + e.contentRect.width + 'x' + e.contentRect.height).join(' '));
                if (++rounds == 1)
                    inner.style.height = '11px';        // inner is deeper than the shallowest reported: delivered in this update
                else if (rounds == 2)
                    outer.style.width = '150px';        // no deeper than inner: skipped, and the loop error reported
            });
            observer.observe(outer);
            observer.observe(inner);
            """);
        await page.WaitForAsync("log.length >= 4");
        Assert.Equal("outer 100x10 inner 100x10|inner 100x11|error ResizeObserver loop completed with undelivered notifications.|outer 150x11 inner 150x11",
            page.Text("log.join('|')"));
    }

    [Fact]
    public async Task IntersectionObserverFollowsScrollingAcrossItsThresholds()
    {
        using TestPage page = await LaidOutAsync("""
            <div id="root" style="height:100px;overflow:scroll"><div style="height:150px"></div><div id="target" style="height:50px"></div><div style="height:200px"></div></div>
            """);
        page.Evaluate("""
            window.log = [];
            var root = document.getElementById('root');
            var observer = new IntersectionObserver(entries => {
                for (var e of entries)
                    log.push(e.isIntersecting + ' ' + e.intersectionRatio + ' ' + e.intersectionRect.height + ' ' + e.rootBounds.height + ' ' + (e.time > 0));
            }, { root: root, threshold: [1, 0, 0.5], rootMargin: '10px' });
            observer.observe(document.getElementById('target'));
            log.push(observer.thresholds.join() + ' ' + observer.rootMargin);
            """);
        await page.WaitForAsync("log.length >= 2");
        page.Evaluate("root.scrollTop = 65");
        await page.WaitForAsync("log.length >= 3");
        page.Evaluate("root.scrollTop = 100");
        await page.WaitForAsync("log.length >= 4");
        Assert.Equal("0,0.5,1 10px 10px 10px 10px|false 0 0 120 true|true 0.5 25 120 true|true 1 50 120 true", page.Text("log.join('|')"));
    }

    [Fact]
    public async Task IntersectionObserverChecksItsOptions()
    {
        using TestPage page = await TestPage.LoadAsync("<!doctype html><body></body>");
        Assert.Equal("SyntaxError,SyntaxError,RangeError,0px 0px 0px 0px,10% 20px 10% 20px,1px 2px 3px 2px,0",
            page.Text("""
                var r = [];
                for (var options of [{ rootMargin: '1' }, { rootMargin: '1em' }, { threshold: [1.5] }])
                    try { new IntersectionObserver(() => {}, options); } catch (e) { r.push(e.name); }
                for (var margin of [' ', '10% 20px', '1px 2px 3px'])
                    r.push(new IntersectionObserver(() => {}, { rootMargin: margin }).rootMargin);
                r.push(new IntersectionObserver(() => {}, { threshold: [] }).thresholds.join());
                r.join()
                """));
    }

    [Fact]
    public async Task AnUnchangedPageAllocatesNothingInTheRenderingSteps()
    {
        using TestPage page = await LaidOutAsync("""<div id="a" style="width:100px;height:50px"></div><div id="b" style="height:20px"></div>""");
        page.Evaluate("""
            window.log = [];
            new ResizeObserver(e => log.push('resize')).observe(document.getElementById('a'));
            var io = new IntersectionObserver(e => log.push('intersection'), { threshold: [0, 0.5, 1] });
            io.observe(document.getElementById('a'));
            io.observe(document.getElementById('b'));
            """);
        await page.WaitForAsync("log.length >= 2");
        long allocated = page.Thread.Invoke(() =>
        {
            DomRealm dom = page.Scripting.Dom;
            Action<Action> runScript = run => run();
            for (int i = 0; i < 50; i++)
                RenderingObservers.Update(dom, runScript);        // warm: first calls, tiering
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
                RenderingObservers.Update(dom, runScript);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        });
        Assert.Equal(0, allocated);
        Assert.Equal("intersection,resize", page.Text("log.slice().sort().join()"));
    }

    /// <summary>
    /// The resize steps: a page's script sees no viewport while it is parsed, so once shown the window gets a
    /// <c>resize</c> for the viewport it has, and no other while the size stays.
    /// </summary>
    [Fact]
    public async Task TheWindowGetsAResizeForTheViewportItIsShownIn()
    {
        using TestPage page = await LaidOutAsync("""<script>window.log = ['parsed ' + innerWidth]; addEventListener('resize', () => log.push('resize ' + innerWidth + 'x' + innerHeight));</script>""");
        await page.WaitForAsync("log.length >= 2");
        page.Evaluate("document.body.style.height = '2000px'");
        await Task.Delay(200);
        Assert.Equal("parsed 0|resize 800x600", page.Text("log.join('|')"));
    }
}
