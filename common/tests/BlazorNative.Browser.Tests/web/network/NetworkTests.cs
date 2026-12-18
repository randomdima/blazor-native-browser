using System.IO.Compression;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using BlazorNative.Browser.Web.Network;
using Microsoft.AspNetCore.Http;

namespace BlazorNative.Browser.Tests.Web.Network;

/// <summary>
/// The network layer (Browser-Plan NET1) against Kestrel on loopback: HTTP and HTTPS through a test-made CA, redirects
/// reported, cookies per site across hops, the HTTP cache's hits and revalidations, the pool per origin, streaming.
/// </summary>
public sealed class NetworkTests(Xunit.Abstractions.ITestOutputHelper output) : IAsyncLifetime
{
    private readonly List<WebTestServer> _servers = new();
    private WebNetwork _network = new(new NetworkOptions { TrustedRoots = [TestCertificates.Ca] });

    private async Task<WebTestServer> Serve(RequestDelegate handler, bool https = false, string host = "127.0.0.1")
    {
        WebTestServer server = await WebTestServer.StartAsync(handler, https, host);
        _servers.Add(server);
        return server;
    }

    private static Task Text(HttpContext context, string body, string type = "text/html; charset=utf-8")
    {
        context.Response.ContentType = type;
        return context.Response.WriteAsync(body);
    }

    private async Task<(WebResponse Response, string Body)> Get(Uri url, WebRequest request = null)
    {
        WebResponse response = await _network.FetchAsync((request ?? new WebRequest(url)) with { Url = url });
        using (response)
            return (response, Encoding.UTF8.GetString(await response.ReadAllAsync()));
    }

    [Fact]
    public async Task LoadsOverHttpsTrustingTheTestCa()
    {
        WebTestServer server = await Serve(c => Text(c, "<p>secure</p>"), https: true, host: "localhost");
        (WebResponse response, string body) = await Get(server["page.html"]);
        Assert.Equal((200, "<p>secure</p>", "text/html", "utf-8"), (response.Status, body, response.MediaType, response.Charset));
        Assert.Equal("https", response.Url.Scheme);
    }

    [Fact]
    public async Task RefusesACertificateItDoesNotTrust()
    {
        WebTestServer server = await Serve(c => Text(c, "x"), https: true, host: "localhost");
        using var untrusting = new WebNetwork(new NetworkOptions { TrustedRoots = [X509CertificateLoader.LoadCertificate(TestCertificates.Server.RawData)] });
        var e = await Assert.ThrowsAsync<NetworkException>(() => untrusting.FetchAsync(new WebRequest(server["x"])));
        Assert.Contains("localhost", e.Message);
    }

    [Fact]
    public async Task FollowsRedirectsReportingTheChainAndChangingPostToGet()
    {
        WebTestServer server = await Serve(context => context.Request.Path.Value switch
        {
            "/a" => Redirect(context, 301, "/b#keep"),
            "/b" => Redirect(context, 307, "c"),
            "/post" => Redirect(context, 303, "/c"),
            "/loop" => Redirect(context, 302, "/loop"),
            _ => Text(context, $"{context.Request.Method} {context.Request.ContentLength ?? 0}"),
        });
        (WebResponse response, string body) = await Get(server["a"]);
        Assert.Equal([server["a"], server["b#keep"]], response.Redirects);
        Assert.Equal(server["c#keep"], response.Url);
        Assert.Equal("GET 0", body);

        (_, body) = await Get(server["post"], new WebRequest(server.Root) { Method = "POST", Body = ("q=1"u8.ToArray(), "application/x-www-form-urlencoded") });
        Assert.Equal("GET 0", body);

        var e = await Assert.ThrowsAsync<NetworkException>(() => _network.FetchAsync(new WebRequest(server["loop"])));
        Assert.Contains("redirects", e.Message);
    }

    private static Task Redirect(HttpContext context, int status, string location)
    {
        context.Response.StatusCode = status;
        context.Response.Headers.Location = location;
        return Task.CompletedTask;
    }

    [Fact]
    public async Task CookiesSetOnARedirectReachTheNextHopAndStayWithTheirSite()
    {
        WebTestServer server = await Serve(context =>
        {
            if (context.Request.Path == "/login")
            {
                context.Response.Headers.Append("Set-Cookie", "session=abc; Path=/; HttpOnly");
                context.Response.Headers.Append("Set-Cookie", "secure=1; Secure");
                context.Response.Headers.Append("Set-Cookie", "scoped=2; Path=/account");
                return Redirect(context, 302, "/account/home");
            }
            return Text(context, context.Request.Headers.Cookie.ToString());
        });
        (WebResponse response, string body) = await Get(server["login"]);
        Assert.Equal(server["account/home"], response.Url);
        Assert.Equal("scoped=2; session=abc", body);                // longer path first; Secure not stored over http
        (_, body) = await Get(server["other"]);
        Assert.Equal("session=abc", body);

        // localhost is another site than 127.0.0.1, though the same server.
        (_, body) = await Get(new UriBuilder(server["other"]) { Host = "localhost" }.Uri);
        Assert.Equal("", body);
    }

    [Fact]
    public async Task SameSiteCookiesStayOffCrossSiteSubresources()
    {
        WebTestServer server = await Serve(context =>
        {
            if (context.Request.Path == "/set")
            {
                context.Response.Headers.Append("Set-Cookie", "lax=1");
                context.Response.Headers.Append("Set-Cookie", "strict=2; SameSite=Strict");
            }
            return Text(context, context.Request.Headers.Cookie.ToString());
        });
        await Get(server["set"]);
        var otherSite = new Uri("http://other.test/page.html");
        (_, string body) = await Get(server["img"], new WebRequest(server.Root) { Destination = RequestDestination.Image, TopLevel = otherSite, Initiator = Origin.Of(otherSite) });
        Assert.Equal("", body);
        (_, body) = await Get(server["page"], new WebRequest(server.Root) { Destination = RequestDestination.Document, Initiator = Origin.Of(otherSite) });
        Assert.Equal("lax=1", body);                                // a top-level navigation from another site carries Lax, not Strict
        (_, body) = await Get(server["img"], new WebRequest(server.Root) { Destination = RequestDestination.Image, TopLevel = server.Root, Initiator = Origin.Of(server.Root) });
        Assert.Equal("lax=1; strict=2", body);
    }

    [Fact]
    public async Task AFreshResponseIsServedFromTheCacheAndAStaleOneRevalidated()
    {
        WebTestServer server = await Serve(context =>
        {
            switch (context.Request.Path.Value)
            {
                case "/fresh.css":
                    context.Response.Headers.CacheControl = "max-age=3600";
                    return Text(context, "p {}", "text/css");
                case "/tagged.png":
                    context.Response.Headers.CacheControl = "no-cache";
                    context.Response.Headers.ETag = "\"v1\"";
                    if (context.Request.Headers.IfNoneMatch == "\"v1\"")
                    {
                        context.Response.StatusCode = 304;
                        return Task.CompletedTask;
                    }
                    return Text(context, "png", "image/png");
                default:
                    context.Response.Headers.CacheControl = "no-store";
                    return Text(context, "dynamic");
            }
        });
        (WebResponse first, string body) = await Get(server["fresh.css"]);
        Assert.Equal(CacheOutcome.Stored, first.Cache);
        (WebResponse second, string again) = await Get(server["fresh.css"]);
        Assert.Equal((CacheOutcome.Hit, "p {}"), (second.Cache, again));
        Assert.Equal(["/fresh.css"], server.Paths);

        await Get(server["tagged.png"]);
        (WebResponse revalidated, string png) = await Get(server["tagged.png"]);
        Assert.Equal((CacheOutcome.Revalidated, "png"), (revalidated.Cache, png));
        Assert.Equal("\"v1\"", server.Requests[^1].Headers.IfNoneMatch.ToString());

        await Get(server["dynamic"]);
        (WebResponse notStored, _) = await Get(server["dynamic"]);
        Assert.Equal(CacheOutcome.Network, notStored.Cache);

        CacheStatistics stats = _network.Cache.Statistics;
        Assert.Equal((1, 1, 2), (stats.Hits, stats.Revalidated, stats.Stored));
    }

    [Fact]
    public async Task CacheModesReloadAndHistory()
    {
        int version = 0;
        WebTestServer server = await Serve(context =>
        {
            context.Response.Headers.CacheControl = "max-age=0";
            context.Response.Headers.LastModified = "Mon, 01 Dec 2025 00:00:00 GMT";
            if (context.Request.Headers.IfModifiedSince.Count > 0 && version == 0)
            {
                context.Response.StatusCode = 304;
                return Task.CompletedTask;
            }
            return Text(context, $"v{version}");
        });
        Uri page = server["page"];
        await Get(page);
        (WebResponse back, string body) = await Get(page, new WebRequest(page) { Cache = CacheMode.ForceCache });
        Assert.Equal((CacheOutcome.Hit, "v0"), (back.Cache, body));               // Back shows what was shown, stale or not
        (WebResponse reload, body) = await Get(page, new WebRequest(page) { Cache = CacheMode.NoCache });
        Assert.Equal((CacheOutcome.Revalidated, "v0"), (reload.Cache, body));
        version = 1;
        (reload, body) = await Get(page, new WebRequest(page) { Cache = CacheMode.NoCache });
        Assert.Equal((CacheOutcome.Stored, "v1"), (reload.Cache, body));
        Assert.Equal(3, server.Requests.Length);
    }

    [Fact]
    public async Task APostInvalidatesItsUrlAndVaryKeepsVariantsApart()
    {
        int posts = 0;
        WebTestServer server = await Serve(context =>
        {
            if (HttpMethods.IsPost(context.Request.Method))
                posts++;
            context.Response.Headers.CacheControl = "max-age=600";
            context.Response.Headers.Vary = "Accept-Language";
            return Text(context, $"{posts} {context.Request.Headers.AcceptLanguage}");
        });
        Uri page = server["page"];
        var french = new WebRequest(page) { Headers = [new("Accept-Language", "fr")] };
        Assert.Equal("0 fr", (await Get(page, french)).Body);
        Assert.Equal("0 de", (await Get(page, french with { Headers = [new("Accept-Language", "de")] })).Body);
        Assert.Equal(CacheOutcome.Hit, (await Get(page, french)).Response.Cache);
        await Get(page, new WebRequest(page) { Method = "POST", Body = ([], null) });
        Assert.Equal("1 fr", (await Get(page, french)).Body);
    }

    [Fact]
    public async Task ARequestsContentHeadersReachTheServerWithItsBody()
    {
        WebTestServer server = await Serve(context => Text(context,
            $"{context.Request.Headers.ContentEncoding}|{context.Request.Headers.ContentLanguage}|{context.Request.ContentType}"));
        var post = new WebRequest(server["post"])
        {
            Method = "POST",
            Body = ([0x1f, 0x8b], "application/json"),
            Headers = [new("Content-Encoding", "gzip"), new("Content-Language", "pl")],
        };
        Assert.Equal("gzip|pl|application/json", (await Get(post.Url, post)).Body);
    }

    /// <summary>
    /// NET1's measurement (printed; Browser-Plan NET1's results): a page of 30 resources behind a server answering after
    /// 20 ms, loaded cold, again (fresh hits and revalidations) and on Reload, six at a time.
    /// </summary>
    [Fact]
    public async Task MeasuresWhatTheCacheSaves()
    {
        WebTestServer server = await Serve(async context =>
        {
            await Task.Delay(20);
            string path = context.Request.Path.Value!;
            if (path.StartsWith("/fresh/"))
                context.Response.Headers.CacheControl = "max-age=600";
            else
            {
                context.Response.Headers.CacheControl = "no-cache";
                context.Response.Headers.ETag = "\"" + path + "\"";
                if (context.Request.Headers.IfNoneMatch == "\"" + path + "\"")
                {
                    context.Response.StatusCode = 304;
                    return;
                }
            }
            await Text(context, new string('x', 20_000), "text/css");
        });
        Uri[] resources = [.. Enumerable.Range(0, 20).Select(i => server[$"fresh/{i}.css"]), .. Enumerable.Range(0, 10).Select(i => server[$"tagged/{i}.png"])];
        var lines = new List<string>();
        foreach ((string pass, CacheMode mode) in new[] { ("cold", CacheMode.Default), ("again", CacheMode.Default), ("reload", CacheMode.NoCache) })
        {
            int before = server.Requests.Length;
            CacheStatistics stats = _network.Cache.Statistics;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            using var six = new SemaphoreSlim(6);
            await Task.WhenAll(resources.Select(async url =>
            {
                await six.WaitAsync();
                try
                {
                    await Get(url, new WebRequest(url) { Cache = mode });
                }
                finally
                {
                    six.Release();
                }
            }));
            CacheStatistics after = _network.Cache.Statistics;
            lines.Add($"{pass}: {clock.Elapsed.TotalMilliseconds:F0} ms, {server.Requests.Length - before} requests, {after.Hits - stats.Hits} hits, {after.Revalidated - stats.Revalidated} revalidated, {(after.BytesServed - stats.BytesServed) / 1024} KiB from the cache");
        }
        output.WriteLine("NET1 cache: " + string.Join("; ", lines));
        Assert.Contains(", 10 requests, 20 hits, 10 revalidated", lines[1]);
        Assert.Contains(", 30 requests, 0 hits, 10 revalidated", lines[2]);     // a reload asks for everything again; a 304 saves the body
    }

    [Fact]
    public async Task ConnectionsArePooledPerOriginSixAtMost()
    {
        var gate = new TaskCompletionSource();
        WebTestServer server = await Serve(async context =>
        {
            if (context.Request.Path.StartsWithSegments("/slow"))
                await gate.Task;
            await Text(context, "ok");
        });
        for (int i = 0; i < 5; i++)
            await Get(server[$"one/{i}"]);
        Assert.Single(server.Requests.Select(r => r.ClientPort).Distinct());       // one connection, reused

        Task<(WebResponse, string)>[] parallel = [.. Enumerable.Range(0, 12).Select(i => Get(server[$"slow/{i}"]))];
        for (int i = 0; i < 200 && server.Requests.Count(r => r.Path.StartsWith("/slow")) < 6; i++)
            await Task.Delay(10);
        await Task.Delay(100);
        Assert.Equal(6, server.Requests.Count(r => r.Path.StartsWith("/slow")));    // the seventh waits for a connection
        gate.SetResult();
        await Task.WhenAll(parallel);
        Assert.InRange(server.Requests.Where(r => r.Path.StartsWith("/slow")).Select(r => r.ClientPort).Distinct().Count(), 1, 6);
    }

    [Fact]
    public async Task ABodyStreamsBeforeItEnds()
    {
        var rest = new TaskCompletionSource();
        WebTestServer server = await Serve(async context =>
        {
            context.Response.ContentType = "text/html";
            await context.Response.WriteAsync("<p>first</p>");
            await context.Response.Body.FlushAsync();
            await rest.Task;
            await context.Response.WriteAsync("<p>last</p>");
        });
        using WebResponse response = await _network.FetchAsync(new WebRequest(server["page"]));
        byte[] buffer = new byte[64];
        int read = await response.Body.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("<p>first</p>", Encoding.UTF8.GetString(buffer, 0, read));
        rest.SetResult();
        using var memory = new MemoryStream();
        await response.Body.CopyToAsync(memory);
        Assert.Equal("<p>last</p>", Encoding.UTF8.GetString(memory.ToArray()));
    }

    [Fact]
    public async Task DecodesGzip()
    {
        WebTestServer server = await Serve(async context =>
        {
            context.Response.ContentType = "text/plain";
            context.Response.Headers.ContentEncoding = "gzip";
            using var memory = new MemoryStream();
            using (var gzip = new GZipStream(memory, CompressionLevel.Fastest, leaveOpen: true))
                gzip.Write("unzipped"u8);
            await context.Response.Body.WriteAsync(memory.ToArray());
        });
        Assert.Equal("unzipped", (await Get(server["z"])).Body);
        Assert.Contains("gzip", server.Requests[0].Headers.AcceptEncoding.ToString());
    }

    [Fact]
    public async Task SendsAcceptLanguageAndTheRefererByPolicy()
    {
        WebTestServer server = await Serve(c => Text(c, $"{c.Request.Headers.Referer}|{c.Request.Headers.Accept}"));
        var request = new WebRequest(server.Root) { Referrer = server["dir/page.html#frag"], Destination = RequestDestination.Style };
        Assert.Equal($"{server["dir/page.html"]}|text/css,*/*;q=0.1", (await Get(server["a.css"], request)).Body);
        Assert.Equal("https://other.test/", WebNetwork.Referer(request with { Referrer = new Uri("https://other.test/x?y"), Url = new Uri("https://site.test/") }));
        Assert.Null(WebNetwork.Referer(request with { Referrer = new Uri("https://other.test/x"), Url = new Uri("http://site.test/") }));
        Assert.False(string.IsNullOrEmpty(server.Requests[0].Headers.AcceptLanguage.ToString()));
    }

    [Fact]
    public async Task DataAndFileUrls()
    {
        Assert.Equal("a b", (await Get(new Uri("data:,a%20b"))).Body);
        (WebResponse data, string body) = await Get(new Uri("data:text/html;base64,PHA+aGk8L3A+"));
        Assert.Equal(("text/html", "<p>hi</p>"), (data.MediaType, body));
        string path = Path.Combine(Directory.CreateTempSubdirectory("browser-net-").FullName, "a.css");
        await File.WriteAllTextAsync(path, "p {}");
        (WebResponse file, body) = await Get(new Uri(path));
        Assert.Equal(("text/css", "p {}"), (file.MediaType, body));
        await Assert.ThrowsAsync<NetworkException>(() => _network.FetchAsync(new WebRequest(new Uri(path + ".missing"))));
        await Assert.ThrowsAsync<NetworkException>(() => _network.FetchAsync(new WebRequest(new Uri("ftp://example.test/"))));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _network.Dispose();
        foreach (WebTestServer server in _servers)
            await server.DisposeAsync();
    }
}
