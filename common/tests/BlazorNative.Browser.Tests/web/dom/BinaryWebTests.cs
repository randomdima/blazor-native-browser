using System.Text;
using BlazorNative.Browser.Tests.Web.Scripting;
using BlazorNative.Browser.Web.Dom;

namespace BlazorNative.Browser.Tests.Web.Dom;

/// <summary>
/// Browser-Plan WP4b on JS8's ArrayBuffer and typed arrays: TextEncoder and TextDecoder, Blob, File and FileReader,
/// ReadableStream, FormData with files, and binary fetch and XMLHttpRequest bodies.
/// </summary>
public sealed class BinaryWebTests
{
    /// <summary>Answers with the request's body echoed back as bytes, typed as the request was.</summary>
    private sealed class BytesFetcher : IFetcher
    {
        public Task<FetchResponse> FetchAsync(FetchRequest request, CancellationToken cancellation)
        {
            string type = request.Headers.FirstOrDefault(h => h.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase)).Value ?? "application/octet-stream";
            byte[] body = request.Body ?? [0xE2, 0x9C, 0x93];
            return Task.FromResult(new FetchResponse(request.Url, 200, "OK", [new("Content-Type", type)], body));
        }
    }

    private static async Task<TestPage> LoadedAsync()
    {
        TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body></body>", fetcher: new BytesFetcher());
        await page.WaitForAsync("document.readyState === 'complete'");
        return page;
    }

    [Fact]
    public async Task TextIsEncodedAndDecoded()
    {
        using TestPage page = await LoadedAsync();
        Assert.Equal("226,156,147|1,3|✓|windows-1252|€|�|TypeError|RangeError|x|", page.Text("""
            var r = [];
            r.push([...new TextEncoder().encode('✓')].join());
            var dest = new Uint8Array(3), res = new TextEncoder().encodeInto('✓x', dest); r.push(res.read + ',' + res.written);
            r.push(new TextDecoder().decode(new Uint8Array([0xEF, 0xBB, 0xBF, 0xE2, 0x9C, 0x93])));
            var latin = new TextDecoder('latin1'); r.push(latin.encoding, latin.decode(new Uint8Array([0x80])));
            r.push(new TextDecoder().decode(new Uint8Array([0xFF])));
            try { new TextDecoder('utf-8', { fatal: true }).decode(new Uint8Array([0xFF])); } catch (e) { r.push(e.name); }
            try { new TextDecoder('replacement'); } catch (e) { r.push(e.name); }
            var d = new TextDecoder(), s = d.decode(new Uint8Array([0xE2, 0x9C]), { stream: true }); r.push(s + 'x' + d.decode(new Uint8Array([0x93])).slice(1));
            r.push(new TextDecoder('x-user-defined').decode(new Uint8Array([0x80])));
            r.join('|')
            """).Replace("x✓", "x"));
    }

    [Fact]
    public async Task BlobsFilesAndTheirReaders()
    {
        using TestPage page = await LoadedAsync();
        page.Evaluate("""
            window.log = [];
            var b = new Blob(['ab', new Uint8Array([99]), new Blob(['d'])], { type: 'Text/Plain' });
            log.push(b.size, b.type, b.slice(1, -1).size);
            var f = new File(['x'], 'n.txt', { lastModified: 5 });
            log.push(f.name, f.lastModified, f instanceof Blob);
            b.text().then(t => log.push(t))
              .then(() => b.arrayBuffer()).then(a => log.push(a.byteLength))
              .then(() => { var r = new FileReader(); r.onload = () => { log.push(r.result); var r2 = new FileReader(); r2.onloadend = () => { log.push(r2.result); window.done = true; }; r2.readAsText(b); }; r.readAsDataURL(f); });
            setTimeout(() => {}, 0);
            """);
        await page.WaitForAsync("window.done === true");
        Assert.Equal("4|text/plain|2|n.txt|5|true|abcd|4|data:application/octet-stream;base64,eA==|abcd", page.Text("log.join('|')"));
    }

    /// <summary>File API §8: a blob URL of the page's origin, fetched by <c>fetch</c> and XMLHttpRequest until revoked (Speedometer-Plan SM1).</summary>
    [Fact]
    public async Task BlobUrlsAreMadeFetchedAndRevoked()
    {
        using TestPage page = await LoadedAsync();
        page.Evaluate("""
            window.log = [];
            var u = URL.createObjectURL(new Blob(['{"a":1}'], { type: 'application/json' }));
            log.push(/^blob:http:\/\/test\.invalid\/[0-9a-f-]{36}$/.test(u), u !== URL.createObjectURL(new Blob([])));
            fetch(u).then(r => { log.push(r.status, r.headers.get('content-type')); return r.json(); })
              .then(j => {
                log.push(j.a);
                var x = new XMLHttpRequest(); x.open('GET', u + '#frag');
                x.onload = () => {
                  log.push(x.responseText);
                  URL.revokeObjectURL(u);
                  fetch(u).then(() => log.push('fetched'), e => log.push(e.name)).then(() => window.done = true);
                };
                x.send();
              });
            setTimeout(() => {}, 0);
            """);
        await page.WaitForAsync("window.done === true");
        Assert.Equal("true|true|200|application/json|1|{\"a\":1}|TypeError", page.Text("log.join('|')"));
    }

    [Fact]
    public async Task StreamsQueueReadTeeAndIterate()
    {
        using TestPage page = await LoadedAsync();
        page.Evaluate("""
            window.log = [];
            var s = new ReadableStream({ start(c) { c.enqueue('a'); c.enqueue('b'); c.close(); } });
            var [x, y] = s.tee();
            (async () => {
              for await (const chunk of x) log.push('x' + chunk);
              var r = y.getReader(); log.push(y.locked);
              for (let v; !(v = await r.read()).done;) log.push('y' + v.value);
              var n = 0, p = new ReadableStream({ pull(c) { if (++n > 2) c.close(); else c.enqueue(n); } });
              for await (const v of p) log.push('p' + v);
              var body = await new Response('hé').body.getReader().read(); log.push(body.value.constructor.name + body.value.length);
              window.done = true;
            })().catch(e => { log.push('error ' + e); window.done = true; });
            setTimeout(() => {}, 0);
            """);
        await page.WaitForAsync("window.done === true");
        Assert.Equal("xa|xb|true|ya|yb|p1|p2|Uint8Array3", page.Text("log.join('|')"));
    }

    [Fact]
    public async Task FormDataFilesAndBinaryBodies()
    {
        using TestPage page = await LoadedAsync();
        page.Evaluate("""
            window.log = [];
            var fd = new FormData(); fd.append('t', 'v'); fd.append('f', new Blob(['xyz'], { type: 'text/plain' }), 'a.txt');
            log.push(fd.get('f').name, fd.get('f').size, fd.get('f') instanceof File);
            fetch('/echo', { method: 'POST', body: fd }).then(r => r.formData()).then(back => {
                log.push(back.get('t'), back.get('f').name);
                return back.get('f').text();
            }).then(t => { log.push(t); return fetch('/bin', { method: 'POST', body: new Uint8Array([1, 2, 3]) }); })
              .then(r => r.arrayBuffer()).then(a => { log.push([...new Uint8Array(a)].join()); return fetch('/blob').then(r => r.blob()); })
              .then(b => { log.push(b.size);
                var x = new XMLHttpRequest(); x.responseType = 'arraybuffer'; x.open('POST', '/x'); x.onload = () => { log.push(x.response.byteLength); window.done = true; }; x.send(new Blob(['12345']));
              }).catch(e => { log.push('error ' + e); window.done = true; });
            """);
        await page.WaitForAsync("window.done === true");
        Assert.Equal("a.txt|3|true|v|a.txt|xyz|1,2,3|3|5", page.Text("log.join('|')"));
    }
}
