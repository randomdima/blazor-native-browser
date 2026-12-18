using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.Tests.Web.Scripting;

namespace BlazorNative.Browser.Tests.Web.Dom;

/// <summary>
/// SVG's geometry for script (Blazor Native's SVG-Plan SV4, Tech-Debt W44): <c>getBBox</c>, <c>getCTM</c>,
/// <c>getScreenCTM</c>, client rects, <c>createSVGPoint</c> and the 2D <c>DOMMatrix</c> over a laid-out page, each value
/// Chromium 159's for the same page (a probe of it under <c>--dump-dom</c>).
/// </summary>
public class SvgGeometryTests
{
    private const string Page = """
        <!doctype html><html><body style="margin:0"><div style="padding:10px 20px"><svg id="s" width="300" height="180" viewBox="0 0 150 90" style="border:3px solid black">
        <g id="g" transform="translate(10 10)"><rect id="r" width="40" height="30" fill="blue"/><g transform="rotate(30 65 10)"><rect id="t" x="50" width="30" height="20" stroke="black" stroke-width="2"/></g></g>
        <circle id="c" cx="120" cy="60" r="10"/></svg></div></body></html>
        """;

    private static string Text(JsValue v) => Conversions.ToString(v);

    private const string Matrix = "function m(x) { return x ? [x.a, x.b, x.c, x.d, x.e, x.f].map(v => +v.toFixed(4)).join(',') : 'null'; }";

    [Fact]
    public async Task BoxesAndMatricesAreChromiums()
    {
        using TestPage page = await TestPage.LoadAsync(Page, viewport: (800, 600));
        Assert.Equal("50,0,30,20|1.7321,1,-1,1.7321,47.4167,-42.3205|1.7321,1,-1,1.7321,70.4167,-29.3205|2,0,0,2,0,0|2,0,0,2,23,13|1 43,33,80,60",
            Text(page.Evaluate(Matrix + """
                var s = document.getElementById('s'), t = document.getElementById('t'), b = t.getBBox(), rc = document.getElementById('r').getClientRects();
                [[b.x, b.y, b.width, b.height].join(','), m(t.getCTM()), m(t.getScreenCTM()), m(s.getCTM()), m(s.getScreenCTM()),
                 rc.length + ' ' + [rc[0].x, rc[0].y, rc[0].width, rc[0].height].join(',')].join('|')
                """)));
    }

    /// <summary>What a chart library does with a mouse event: the client point into a group's user space.</summary>
    [Fact]
    public async Task AClientPointMapsIntoAGroupsUserSpace()
    {
        using TestPage page = await TestPage.LoadAsync(Page, viewport: (800, 600));
        Assert.Equal("28.5,13.5", Text(page.Evaluate("""
            var s = document.getElementById('s'), g = document.getElementById('g');
            var p = s.createSVGPoint(); p.x = 100; p.y = 60;
            var q = p.matrixTransform(g.getScreenCTM().inverse());
            [q.x, q.y].map(v => +v.toFixed(4)).join(',')
            """)));
    }

    [Fact]
    public async Task ElementsHaveTheirSvgInterfacesAndOwners()
    {
        using TestPage page = await TestPage.LoadAsync(Page, viewport: (800, 600));
        Assert.Equal("true,true,true,true,true|s true true", Text(page.Evaluate("""
            var s = document.getElementById('s'), r = document.getElementById('r'), g = document.getElementById('g');
            [r instanceof SVGRectElement, r instanceof SVGGeometryElement, g instanceof SVGGraphicsElement, s instanceof SVGSVGElement, r instanceof SVGElement].join(',')
              + '|' + r.ownerSVGElement.id + ' ' + (s.ownerSVGElement === null) + ' ' + (r.viewportElement === s)
            """)));
    }

    [Fact]
    public async Task DomMatrixAndDomPointWorkIn2D()
    {
        using TestPage page = await TestPage.LoadAsync("<!doctype html><body></body>");
        Assert.Equal("2,0,0,2,7,10 6,0,0,6,5,6 0,2,-2,0,5,6 2,0,0,2,25,6 0.5,0,0,0.5,-2.5,-3 true false|7,8,1|3,4,1,1|2,0,0,2,15,6",
            Text(page.Evaluate(Matrix + """
                var mm = new DOMMatrix([2, 0, 0, 2, 5, 6]);
                var r = [m(mm.translate(1, 2)), m(mm.scale(3)), m(mm.rotate(90)), m(mm.multiply({ a: 1, b: 0, c: 0, d: 1, e: 10, f: 0 })), m(mm.inverse()), mm.is2D, mm.isIdentity].join(' ');
                var tp = mm.transformPoint({ x: 1, y: 1 }), pt = new DOMPoint(3, 4);
                mm.translateSelf(5, 0);
                [r, [tp.x, tp.y, tp.w].join(','), [pt.x, pt.y, pt.z || 1, pt.w].join(','), m(mm)].join('|')
                """)));
    }

    [Fact]
    public async Task ElementFromPointFindsTheShape()
    {
        using TestPage page = await TestPage.LoadAsync(Page, viewport: (800, 600));
        Assert.Equal("c r", Text(page.Evaluate("document.elementFromPoint(23 + 240, 13 + 120).id + ' ' + document.elementFromPoint(23 + 30, 13 + 30).id")));
    }

    [Fact]
    public async Task AResizeObserverMeasuresAShapeByItsBoundingBox()
    {
        using TestPage page = await TestPage.LoadAsync(Page, viewport: (800, 600));
        page.Evaluate("""
            window.log = [];
            new ResizeObserver(es => { for (const e of es) log.push([e.contentRect.x, e.contentRect.y, e.contentRect.width, e.contentRect.height].join(',') + ' ' + e.borderBoxSize[0].inlineSize + 'x' + e.borderBoxSize[0].blockSize); })
                .observe(document.getElementById('t'));
            """);
        await page.WaitForAsync("log.length >= 1");
        Assert.Equal("0,0,30,20 30x20", Text(page.Evaluate("log[0]")));
    }
}
