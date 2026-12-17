using BlazorNative.Browser.Tests.Web.Scripting;

namespace BlazorNative.Browser.Tests.Web.Dom;

/// <summary>
/// The canvas element's 2D context as script sees it (Browser-Plan WP7), over Blazor Native's: getContext, the state's
/// attributes read back as the standard serializes them, invalid values ignored, drawing read back through image data,
/// paths and Path2D, gradients and patterns, errors by their DOM names, and toDataURL.
/// </summary>
public sealed class CanvasTests
{
    [Fact]
    public async Task GetContextGivesOneTwoDContextAndNullForOthers()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><canvas id=c></canvas></body>");
        Assert.Equal("true|true|||300|150|true|CanvasRenderingContext2D", page.Text("""
            var c = document.getElementById('c'), ctx = c.getContext('2d');
            [ctx === c.getContext('2d'), ctx.canvas === c, c.getContext('webgl'), c.getContext('bitmaprenderer'), c.width, c.height,
                ctx instanceof CanvasRenderingContext2D, Object.prototype.toString.call(ctx).slice(8, -1)].join('|')
            """));
    }

    [Fact]
    public async Task TheStateReadsBackAsTheStandardSerializesItAndIgnoresInvalidValues()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><canvas id=c></canvas></body>");
        Assert.Equal("#000000|#ff0000|rgba(0, 0, 255, 0.5)|rgba(0, 0, 255, 0.5)|10px sans-serif|bold 16px Arial|round|round|0.5|0.5|multiply|multiply|5,10,5,5|center|top", page.Text("""
            var ctx = document.getElementById('c').getContext('2d'), r = [ctx.fillStyle];
            ctx.fillStyle = 'red'; r.push(ctx.fillStyle);
            ctx.fillStyle = 'rgba(0, 0, 255, .5)'; r.push(ctx.fillStyle);
            ctx.fillStyle = 'not a colour'; r.push(ctx.fillStyle);
            r.push(ctx.font); ctx.font = 'bold 12pt Arial'; r.push(ctx.font);
            ctx.lineCap = 'round'; r.push(ctx.lineCap); ctx.lineCap = 'nonsense'; r.push(ctx.lineCap);
            ctx.globalAlpha = 0.5; r.push(ctx.globalAlpha); ctx.globalAlpha = 2; r.push(ctx.globalAlpha);
            ctx.globalCompositeOperation = 'multiply'; r.push(ctx.globalCompositeOperation);
            ctx.globalCompositeOperation = 'nope'; r.push(ctx.globalCompositeOperation);
            ctx.setLineDash([5, 10, 5]); r.push(ctx.getLineDash().slice(0, 4).join(','));
            ctx.textAlign = 'center'; ctx.textBaseline = 'top'; r.push(ctx.textAlign, ctx.textBaseline);
            r.join('|')
            """));
        Assert.Equal("blue|black", page.Text("""
            var ctx = document.getElementById('c').getContext('2d');
            ctx.fillStyle = 'blue'; ctx.save(); ctx.fillStyle = 'black'; var inner = ctx.fillStyle; ctx.restore();
            [ctx.fillStyle === '#0000ff' ? 'blue' : ctx.fillStyle, inner === '#000000' ? 'black' : inner].join('|')
            """));
    }

    [Fact]
    public async Task DrawingReadsBackThroughImageData()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><canvas id=c width=20 height=10></canvas></body>");
        Assert.Equal("255,0,0,255|0,0,0,0|0,255,0,255|0,0,255,255|4|Uint8ClampedArray", page.Text("""
            var ctx = document.getElementById('c').getContext('2d');
            ctx.fillStyle = '#f00'; ctx.fillRect(0, 0, 5, 5);
            ctx.fillStyle = '#0f0'; ctx.beginPath(); ctx.rect(10, 0, 5, 5); ctx.fill();
            ctx.translate(15, 5); ctx.fillStyle = '#00f'; ctx.fill(new Path2D('M0 0h5v5h-5z'));
            var px = (x, y) => Array.from(ctx.getImageData(x, y, 1, 1).data).join(',');
            var d = ctx.getImageData(0, 0, 1, 1);
            [px(2, 2), px(7, 2), px(12, 2), px(17, 7), d.data.length, d.data.constructor.name].join('|')
            """));
        Assert.Equal("10,20,30,255|true|0|7", page.Text("""
            var c = document.getElementById('c'), ctx = c.getContext('2d');
            var img = ctx.createImageData(1, 1); img.data.set([10, 20, 30, 255]); ctx.putImageData(img, 19, 9);
            var g = ctx.createLinearGradient(0, 0, 10, 0); g.addColorStop(0, 'red');
            var r = [Array.from(ctx.getImageData(19, 9, 1, 1).data).join(','), c.toDataURL().startsWith('data:image/png;base64,')];
            c.width = 7; r.push(ctx.getImageData(0, 0, 1, 1).data[3], c.width);
            r.join('|')
            """));
    }

    [Fact]
    public async Task ErrorsCarryTheirDomNames()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><canvas id=c></canvas></body>");
        Assert.Equal("IndexSizeError|IndexSizeError|SyntaxError|IndexSizeError|SyntaxError|RangeError|TypeError", page.Text("""
            var ctx = document.getElementById('c').getContext('2d'), r = [];
            function t(f) { try { f(); r.push('none'); } catch (e) { r.push(e.name); } }
            t(() => ctx.arc(0, 0, -1, 0, 1));
            t(() => ctx.getImageData(0, 0, 0, 1));
            t(() => ctx.createPattern(document.getElementById('c'), 'sideways'));
            t(() => ctx.createLinearGradient(0, 0, 1, 1).addColorStop(2, 'red'));
            t(() => ctx.createLinearGradient(0, 0, 1, 1).addColorStop(0, 'nonsense'));
            t(() => ctx.roundRect(0, 0, 10, 10, [1, 2, 3, 4, 5]));
            t(() => ctx.drawImage({}, 0, 0));
            r.join('|')
            """));
    }

    [Fact]
    public async Task ACanvasDrawsAnotherAndAPatternRepeatsIt()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><canvas id=a width=2 height=2></canvas><canvas id=b width=8 height=8></canvas></body>");
        Assert.Equal("255,0,0,255|255,0,0,255|0,0,0,0|0,0,255,255", page.Text("""
            var a = document.getElementById('a').getContext('2d'), b = document.getElementById('b').getContext('2d');
            a.fillStyle = 'red'; a.fillRect(0, 0, 1, 2); a.fillStyle = 'blue'; a.fillRect(1, 0, 1, 2);
            b.imageSmoothingEnabled = false;
            b.drawImage(a.canvas, 0, 0, 4, 4);
            b.fillStyle = b.createPattern(a.canvas, 'repeat'); b.fillRect(0, 4, 8, 4);
            var px = (x, y) => Array.from(b.getImageData(x, y, 1, 1).data).join(',');
            [px(1, 1), px(0, 5), px(5, 1), px(3, 6)].join('|')
            """));
    }
}
