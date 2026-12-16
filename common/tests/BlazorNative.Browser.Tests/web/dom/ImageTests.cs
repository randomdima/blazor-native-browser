using BlazorNative.Browser.Tests.Web.Scripting;
using BlazorNative.Browser.Web.Dom;

namespace BlazorNative.Browser.Tests.Web.Dom;

/// <summary>
/// <c>Image</c>, <c>Option</c> and <c>Audio</c> (Web IDL's legacy factory functions), and the img element's loading as script
/// sees it: fetched through the page's fetcher in the document or not, its natural size from the header, <c>load</c> and
/// <c>error</c>, <c>decode()</c>, <c>srcset</c>, and the page's <c>load</c> waiting for its images.
/// </summary>
public sealed class ImageTests
{
    /// <summary>A 3×2 GIF's header: what the natural size is read from.</summary>
    private static readonly byte[] Gif = [(byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', 3, 0, 2, 0, 0x80, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x3B];

    /// <summary>Images by path, each after its delay; the requests' paths and destinations kept; anything else a 404.</summary>
    private sealed class ImageFetcher : IFetcher
    {
        public readonly List<string> Requests = new List<string>();
        public int DelayMs;

        public async Task<FetchResponse> FetchAsync(FetchRequest request, CancellationToken cancellation)
        {
            lock (Requests)
                Requests.Add(request.Destination + " " + request.Url.AbsolutePath);
            await Task.Delay(DelayMs, cancellation);
            return request.Url.AbsolutePath switch
            {
                "/pixel.gif" or "/2x.gif" => new FetchResponse(request.Url, 200, "OK", [new("Content-Type", "image/gif")], Gif),
                "/text" => new FetchResponse(request.Url, 200, "OK", [new("Content-Type", "text/plain")], "not an image"u8.ToArray()),
                _ => new FetchResponse(request.Url, 404, "Not Found", [], []),
            };
        }
    }

    [Fact]
    public async Task TheFactoryFunctionsMakeElementsOfTheCurrentDocument()
    {
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body></body>");
        Assert.Equal("true|IMG|4|5|true|true|TypeError|0", page.Text("""
            var i = new Image(4, 5);
            var r = [i instanceof HTMLImageElement, i.tagName, i.getAttribute('width'), i.getAttribute('height'),
                Image.prototype === HTMLImageElement.prototype, i.ownerDocument === document];
            try { Image(); } catch (e) { r.push(e.name); }
            r.push(Image.length);
            r.join('|')
            """));
        Assert.Equal("text|v|true|false|true|true|false", page.Text("""
            var o = new Option('text', 'v', true, false), p = new Option('', undefined, false, true);
            p.setAttribute('selected', ''); var q = p.selected; p.removeAttribute('selected');
            [o.text, o.value, o.hasAttribute('selected'), o.selected, p.hasChildNodes() === false, q, p.selected].join('|')
            """));
        Assert.Equal("true|auto|a.mp3||2", page.Text("""
            var a = new Audio('a.mp3');
            [a instanceof HTMLAudioElement && a instanceof HTMLMediaElement, a.getAttribute('preload'), a.getAttribute('src'),
                a.canPlayType('audio/mpeg'), HTMLMediaElement.NETWORK_LOADING].join('|')
            """));
    }

    [Fact]
    public async Task AnImageOutsideTheDocumentLoadsThroughTheFetcher()
    {
        var fetcher = new ImageFetcher();
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body></body>", fetcher: fetcher);
        await page.WaitForAsync("document.readyState === 'complete'");
        page.Evaluate("""
            var log = [];
            var img = new Image();
            log.push('complete before: ' + img.complete);
            img.onload = () => log.push('load ' + img.naturalWidth + 'x' + img.naturalHeight + ' ' + img.width + ' ' + img.complete + ' ' + img.currentSrc);
            img.src = '/pixel.gif';
            log.push('pending: ' + img.complete);
            var bad = new Image(); bad.addEventListener('error', () => log.push('error ' + bad.naturalWidth + ' ' + bad.complete));
            bad.src = '/missing.png';
            var text = new Image(); text.onerror = () => log.push('not an image');
            text.src = '/text';
            var empty = new Image(); empty.onerror = () => log.push('empty src');
            empty.src = '';
            """);
        await page.WaitForAsync("log.length === 6");
        Assert.Equal("complete before: true|pending: false|empty src|error 0 true|load 3x2 3 true http://test.invalid/pixel.gif|not an image",
            page.Text("log.slice(0, 2).concat(log.slice(2).sort()).join('|')"));
        lock (fetcher.Requests)
            Assert.Contains("image /pixel.gif", fetcher.Requests);
    }

    [Fact]
    public async Task DecodeSettlesWithTheRequest()
    {
        var fetcher = new ImageFetcher { DelayMs = 50 };
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body></body>", fetcher: fetcher);
        page.Evaluate("""
            var log = [];
            var ok = new Image(); ok.src = '/pixel.gif';
            ok.decode().then(() => log.push('decoded ' + ok.naturalWidth), e => log.push('ok rejected ' + e.name));
            var bad = new Image(); bad.src = '/missing.png';
            bad.decode().then(() => log.push('bad decoded'), e => log.push('bad ' + e.name));
            var replaced = new Image(); replaced.src = '/pixel.gif';
            replaced.decode().then(() => log.push('replaced decoded'), e => log.push('replaced ' + e.name));
            replaced.src = '/2x.gif';
            new Image().decode().catch(e => log.push('no src ' + e.name));
            """);
        await page.WaitForAsync("log.length === 4");
        Assert.Equal("bad EncodingError|decoded 3|no src EncodingError|replaced EncodingError", page.Text("log.sort().join('|')"));
    }

    [Fact]
    public async Task ParsedImagesFireLoadAndDelayThePagesLoad()
    {
        var fetcher = new ImageFetcher { DelayMs = 200 };
        using TestPage page = await TestPage.LoadAsync("""
            <!DOCTYPE html><script>var log = []; addEventListener('load', () => log.push('window load'));</script>
            <img id=a src=/pixel.gif onload="log.push('img load ' + this.naturalWidth)">
            <img id=b srcset="/pixel.gif 1x, /2x.gif 2x" onload="log.push('srcset ' + this.currentSrc)">
            """, fetcher: fetcher);
        await page.WaitForAsync("log.length === 3");
        Assert.Equal("img load 3|srcset http://test.invalid/pixel.gif|window load", page.Text("log.slice(0, 2).sort().concat(log.slice(2)).join('|')"));
    }

    [Fact]
    public async Task ALazyImageDoesNotDelayThePagesLoad()
    {
        var fetcher = new ImageFetcher { DelayMs = 1500 };
        using TestPage page = await TestPage.LoadAsync("""
            <!DOCTYPE html><script>var log = []; addEventListener('load', () => log.push('window load'));</script>
            <img src=/pixel.gif loading=lazy onload="log.push('img load')">
            """, fetcher: fetcher);
        await page.WaitForAsync("log.length === 2");
        Assert.Equal("window load|img load", page.Text("log.join('|')"));
    }

    [Fact]
    public async Task AnImageScriptConnectsLoads()
    {
        var fetcher = new ImageFetcher();
        using TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body></body>", fetcher: fetcher);
        page.Evaluate("""
            var log = [];
            document.body.innerHTML = '<p><img src=/pixel.gif></p>';
            document.querySelector('img').onload = e => log.push('load ' + e.target.naturalWidth);
            """);
        await page.WaitForAsync("log.length === 1");
        Assert.Equal("load 3", page.Text("log[0]"));
    }

    [Theory]
    [InlineData(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 1, 0, 0, 0, 0, 0x80 }, 256, 128)]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 0, 0, 0xFF, 0xC0, 0, 17, 8, 0, 0x60, 0, 0x50, 3, 1, 0x22, 0 }, 80, 96)]
    [InlineData(new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0, 0, 0, 0, (byte)'W', (byte)'E', (byte)'B', (byte)'P', (byte)'V', (byte)'P', (byte)'8', (byte)'X', 10, 0, 0, 0, 0, 0, 0, 0, 99, 0, 0, 49, 0, 0 }, 100, 50)]
    [InlineData(new byte[] { 0, 0, 1, 0, 1, 0, 16, 0, 0, 0, 0, 0 }, 16, 256)]
    public void TheNaturalSizeIsReadFromTheHeader(byte[] bytes, int width, int height)
        => Assert.Equal((width, height), HTMLImageElementImpl.NaturalSize(bytes));

    [Fact]
    public void SrcsetCandidatesAreParsed()
    {
        var candidates = HTMLImageElementImpl.ParseSrcset(" a.png 1x,b.png 2x , c.png 640w, d,e.png, bad.png 2q");
        Assert.Equal(["a.png 1 0", "b.png 2 0", "c.png 0 640", "d,e.png 1 0"], candidates.Select(c => $"{c.Url} {c.Density} {c.Width}"));
    }
}
