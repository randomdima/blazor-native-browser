using System.Text;
using BlazorNative.Browser.Tests.Web.Scripting;
using BlazorNative.Browser.Web.Dom;
using BlazorNative.Browser.Web.Url;

namespace BlazorNative.Browser.Tests.Web.Dom;

/// <summary>
/// Browser-Plan WP4a: the URL Standard's parser (whatwg-url's port), <c>URL</c> and <c>URLSearchParams</c>, <c>Headers</c>,
/// <c>Request</c>, <c>Response</c>, <c>fetch</c>, <c>XMLHttpRequest</c> and <c>FormData</c> with text bodies, through a
/// fetcher the test answers.
/// </summary>
public sealed class FetchAndUrlTests
{
    [Theory]
    [InlineData("http://EXAMPLE.com:80/a/../b?c d#e f", null, "http://example.com/b?c%20d#e%20f")]
    [InlineData("\\\\x\\y", "http://h/", "http://x/y")]
    [InlineData("http://0x7f.1/", null, "http://127.0.0.1/")]
    [InlineData("http://[::1]:8080/", null, "http://[::1]:8080/")]
    [InlineData("mailto:Jane Doe", null, "mailto:Jane Doe")]
    [InlineData("file:///C|/x", null, "file:///C:/x")]
    [InlineData("http://bücher.example/", null, "http://xn--bcher-kva.example/")]
    [InlineData("?q=1", "https://a.test/p/x?y#z", "https://a.test/p/x?q=1")]
    public void TheParserFollowsTheStandard(string input, string baseUrl, string expected)
        => Assert.Equal(expected, (baseUrl == null ? WebUrl.Parse(input) : WebUrl.Parse(input, baseUrl))?.Href);

    [Theory]
    [InlineData("http://a b/")]
    [InlineData("http://[::1/")]
    [InlineData("http://1.2.3.256/")]
    [InlineData("x")]
    public void FailuresFail(string input) => Assert.Null(WebUrl.Parse(input));

    /// <summary>A fetcher that answers every request with its method, URL, headers and body echoed as JSON.</summary>
    private sealed class EchoFetcher : IFetcher
    {
        public Task<FetchResponse> FetchAsync(FetchRequest request, CancellationToken cancellation)
        {
            if (request.Url.AbsolutePath == "/fail")
                return Task.FromException<FetchResponse>(new IOException("refused"));
            string headers = string.Join(",", request.Headers.Select(h => $"\"{h.Key.ToLowerInvariant()}\":\"{h.Value}\""));
            string body = request.Body == null ? "null" : "\"" + Encoding.UTF8.GetString(request.Body).Replace("\r\n", "\\r\\n").Replace("\"", "\\\"") + "\"";
            string json = $"{{\"method\":\"{request.Method}\",\"url\":\"{request.Url.AbsoluteUri}\",\"headers\":{{{headers}}},\"body\":{body}}}";
            return Task.FromResult(new FetchResponse(request.Url, 201, "Created", [new("Content-Type", "application/json"), new("X-Echo", "yes")], Encoding.UTF8.GetBytes(json)));
        }
    }

    private static async Task<TestPage> LoadedAsync()
    {
        TestPage page = await TestPage.LoadAsync("<!DOCTYPE html><body><form id=f><input name=a value=1><input name=b value='x y'></form></body>", fetcher: new EchoFetcher());
        await page.WaitForAsync("document.readyState === 'complete'");
        return page;
    }

    [Fact]
    public async Task UrlAndSearchParamsFollowEachOther()
    {
        using TestPage page = await LoadedAsync();
        Assert.Equal("https://a.test/dir/p?x=1&y=two+words#h|two words|x=1&y=two+words&z=%E2%9C%93|y,z|true|a.test:8443", page.Text("""
            var u = new URL('p?x=1#h', 'https://a.test/dir/');
            u.searchParams.append('y', 'two words');
            var r = [u.href, u.searchParams.get('y')];
            u.search = 'x=1&y=two+words&z=✓';
            r.push(u.searchParams.toString(), [...u.searchParams.keys()].slice(1).join(), URL.canParse('/x', 'http://h'));
            u.host = 'a.test:8443'; r.push(u.host);
            r.join('|')
            """));
        Assert.Equal("TypeError||a=1&b=2", page.Text("""
            var r = [];
            try { new URL('nope'); } catch (e) { r.push(e.name); }
            r.push(URL.parse('nope'), new URLSearchParams({ a: '1', b: '2' }).toString());
            r.join('|')
            """));
    }

    [Fact]
    public async Task HeadersRequestAndResponse()
    {
        using TestPage page = await LoadedAsync();
        page.Evaluate("""
            var h = new Headers({ 'X-A': 'a' }); h.append('x-a', 'b'); h.set('Accept', 'text/plain');
            var req = new Request('/api?q#frag', { method: 'post', headers: h, body: 'hi' });
            var r = [h.get('X-A'), h.get('accept'), [...h.keys()].join(), req.method, req.url];
            try { new Request('/x', { method: 'GET', body: 'no' }); } catch (e) { r.push(e.name); }
            var res = new Response(null, { status: 404 });
            r.push(res.status, res.ok);
            Response.json({ k: 1 }).text().then(t => { r.push(t); window.done = r.join('|'); });
            setTimeout(() => {}, 0);
            """);
        await page.WaitForAsync("window.done !== undefined");
        Assert.Equal("a, b|text/plain|accept,x-a|POST|http://test.invalid/api?q|TypeError|404|false|{\"k\":1}", page.Text("window.done"));
    }

    [Fact]
    public async Task FetchSendsTheRequestAndReadsTheResponse()
    {
        using TestPage page = await LoadedAsync();
        page.Evaluate("""
            window.log = [];
            fetch('/echo?x=1', { method: 'POST', headers: { 'X-Test': 'v' }, body: new URLSearchParams('a=1&b=2') })
              .then(r => { log.push(r.status, r.statusText, r.ok, r.headers.get('x-echo'), r.url); return r.json(); })
              .then(j => { log.push(j.method, j.headers['x-test'], j.headers['content-type'], j.body); })
              .then(() => fetch('/fail')).catch(e => log.push(e.name))
              .then(() => { var c = new AbortController(); var p = fetch('/slow', { signal: c.signal }); c.abort(); return p; })
              .catch(e => { log.push(e && e.name); window.done = true; });
            """);
        await page.WaitForAsync("window.done === true");
        Assert.Equal("201|Created|true|yes|http://test.invalid/echo?x=1|POST|v|application/x-www-form-urlencoded;charset=UTF-8|a=1&b=2|TypeError|AbortError", page.Text("log.join('|')"));
    }

    [Fact]
    public async Task XmlHttpRequestAndFormData()
    {
        using TestPage page = await LoadedAsync();
        Assert.Equal("1,4|201|POST|a=1&b=x+y|yes", page.Text("""
            var sync = new XMLHttpRequest(), states = [];
            sync.onreadystatechange = () => states.push(sync.readyState);
            sync.open('POST', '/sync', false);
            sync.send(new URLSearchParams(new FormData(document.getElementById('f'))));
            [states.join(), sync.status, JSON.parse(sync.responseText).method, JSON.parse(sync.responseText).body, sync.getResponseHeader('X-Echo')].join('|')
            """));
        page.Evaluate("""
            window.events = [];
            var x = new XMLHttpRequest();
            x.responseType = 'json';
            ['loadstart', 'progress', 'load', 'loadend'].forEach(t => x.addEventListener(t, () => events.push(t)));
            x.onreadystatechange = () => events.push('rs' + x.readyState);
            x.onloadend = () => { events.push(x.response.method + ' ' + x.response.url); window.done = true; };
            x.open('GET', 'data.json?y=2');
            x.send();
            """);
        await page.WaitForAsync("window.done === true");
        Assert.Equal("rs1|loadstart|rs2|rs3|progress|rs4|load|loadend|GET http://test.invalid/data.json?y=2", page.Text("events.join('|')"));
        Assert.Equal("a=1|b=x y", page.Text("[...new FormData(document.getElementById('f'))].map(p => p[0] + '=' + p[1]).join('|')"));
    }
}
