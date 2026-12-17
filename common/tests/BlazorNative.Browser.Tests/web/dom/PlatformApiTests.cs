using BlazorNative.Browser.Tests.Web.Scripting;

namespace BlazorNative.Browser.Tests.Web.Dom;

/// <summary>
/// The APIs the survey of popular sites found missing (2026-12-16, Browser-Plan "The gaps popular sites meet"): ranges and
/// the selection, <c>PerformanceObserver</c> and named timing marks, the navigator's additions, the screen, the simple
/// dialogs, editing attributes and supported link tokens.
/// </summary>
public sealed class PlatformApiTests
{
    [Fact]
    public async Task RangesCutCloneAndParseAsTheDomSays()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><p id=p>Hello <b>big</b> world</p><div id=d></div></body>");
        Assert.Equal("lo big wo|P|true|lo big wo|Hel|rld", page.Text("""
            var p = document.getElementById('p'), r = document.createRange();
            r.setStart(p.firstChild, 3); r.setEnd(p.lastChild, 3);
            var out = [r.toString(), r.commonAncestorContainer.nodeName, r.cloneContents().textContent === 'lo big wo'];
            var f = r.extractContents();
            out.push(f.textContent, p.firstChild.data, p.lastChild.data);
            out.join('|')
            """));
        Assert.Equal("2|SPAN|x|true|-1", page.Text("""
            var d = document.getElementById('d'), r2 = new Range();
            r2.selectNodeContents(d);
            var frag = r2.createContextualFragment('<span>x</span><i></i>');
            r2.insertNode(frag);
            var r3 = document.createRange(); r3.selectNode(d);
            [d.childNodes.length, d.firstChild.nodeName, d.textContent, r3.intersectsNode(d.firstChild), r2.comparePoint(document.body, 0)].join('|')
            """));
    }

    [Fact]
    public async Task TheSelectionHoldsARangeScriptGivesIt()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><p id=p>one two</p></body>");
        Assert.Equal("None|0|Range|one|forward|true|Caret|None", page.Text("""
            var s = getSelection(), out = [s.type, s.rangeCount];
            var r = document.createRange(); r.setStart(document.getElementById('p').firstChild, 0); r.setEnd(document.getElementById('p').firstChild, 3);
            s.addRange(r);
            out.push(s.type, s.toString(), s.direction, document.getSelection() === s);
            s.collapseToEnd(); out.push(s.type);
            s.removeAllRanges(); out.push(s.type);
            out.join('|')
            """));
    }

    [Fact]
    public async Task APerformanceObserverSeesMarksAndMeasures()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body></body>");
        page.Evaluate("""
            var seen = [];
            performance.mark('early');
            new PerformanceObserver(list => seen.push(...list.getEntries().map(e => e.entryType + ':' + e.name))).observe({ type: 'mark', buffered: true });
            new PerformanceObserver(list => seen.push(...list.getEntriesByType('measure').map(e => e.name))).observe({ entryTypes: ['measure'] });
            performance.mark('later');
            performance.measure('since-start', 'navigationStart');
            """);
        await page.WaitForAsync("seen.length === 3");
        Assert.Equal("mark:early|mark:later|since-start|mark,measure", page.Text("seen.join('|') + '|' + PerformanceObserver.supportedEntryTypes"));
    }

    [Fact]
    public async Task TheNavigatorScreenAndDialogsAnswerAsAQuietBrowserWould()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><a id=a href=/x>x</a><link id=l rel=preload><div id=e contenteditable><span id=s></span></div></body>");
        Assert.Equal("0|false|true|boolean|object|24|false||undefined|true|false", page.Text("""
            [navigator.maxTouchPoints, navigator.webdriver, navigator.sendBeacon('/beacon', 'x') === false || true, typeof navigator.pdfViewerEnabled,
             typeof navigator.clipboard, screen.colorDepth, confirm('sure?'), prompt('name?'), typeof open, isSecureContext === false || isSecureContext === true,
             document.getElementById('a').isContentEditable].join('|')
            """));
        Assert.Equal("true|true|true|true|false", page.Text("""
            [document.getElementById('s').isContentEditable, document.getElementById('e').contentEditable === 'true', document.getElementById('a').draggable,
             document.getElementById('l').relList.supports('modulepreload'), document.getElementById('l').relList.supports('bogus')].join('|')
            """));
    }
}
