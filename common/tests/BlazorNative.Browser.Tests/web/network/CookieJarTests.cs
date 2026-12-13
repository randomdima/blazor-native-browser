using BlazorNative.Browser.Web.Network;

namespace BlazorNative.Browser.Tests.Web.Network;

/// <summary>The cookie jar's rules (RFC 6265bis) without a server: domains, paths, expiry, Secure, the prefixes, SameSite and dates.</summary>
public sealed class CookieJarTests
{
    private DateTimeOffset _now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    private CookieJar Jar() => new(() => _now);

    private static WebRequest Top(string url) => new(new Uri(url)) { Destination = RequestDestination.Document };

    private static string Header(CookieJar jar, string url) => jar.HeaderFor(new Uri(url), Top(url));

    [Fact]
    public void DomainCookiesReachSubdomainsHostOnlyOnesDoNot()
    {
        CookieJar jar = Jar();
        Assert.True(jar.Store(new Uri("https://www.example.test/"), "wide=1; Domain=.example.test", Top("https://www.example.test/")));
        Assert.True(jar.Store(new Uri("https://www.example.test/"), "narrow=2", Top("https://www.example.test/")));
        Assert.False(jar.Store(new Uri("https://www.example.test/"), "other=3; Domain=elsewhere.test", Top("https://www.example.test/")));
        Assert.False(jar.Store(new Uri("https://www.example.test/"), "tld=4; Domain=test", Top("https://www.example.test/")));
        Assert.Equal("wide=1; narrow=2", Header(jar, "https://www.example.test/"));
        Assert.Equal("wide=1", Header(jar, "https://api.example.test/"));
        Assert.Null(Header(jar, "https://example.org/"));
    }

    /// <summary>document.cookie's view (Browser-Plan WP5): HttpOnly cookies neither read nor set nor replaced by script.</summary>
    [Fact]
    public void ScriptSeesAndSetsNoHttpOnlyCookie()
    {
        CookieJar jar = Jar();
        var url = new Uri("http://a.test/app/page.html");
        jar.Store(url, "session=s; HttpOnly; Path=/", Top("http://a.test/"));
        Assert.True(jar.StoreFromScript(url, "theme=dark; Path=/"));
        Assert.False(jar.StoreFromScript(url, "sneaky=1; HttpOnly"));
        Assert.False(jar.StoreFromScript(url, "session=forged; Path=/"));
        Assert.Equal("theme=dark", jar.ScriptCookies(url));
        Assert.Equal("session=s; theme=dark", Header(jar, "http://a.test/"));
    }

    [Fact]
    public void PathsDefaultToTheDirectoryAndMatchBySegment()
    {
        CookieJar jar = Jar();
        jar.Store(new Uri("http://a.test/docs/page.html"), "dir=1", Top("http://a.test/docs/page.html"));
        Assert.Equal("dir=1", Header(jar, "http://a.test/docs/other"));
        Assert.Null(Header(jar, "http://a.test/docsx"));
        Assert.Null(Header(jar, "http://a.test/"));
        Assert.Equal("/", CookieJar.DefaultPath(new Uri("http://a.test/page")));
    }

    [Fact]
    public void ExpiryMaxAgeAndDeletion()
    {
        CookieJar jar = Jar();
        var url = new Uri("http://a.test/");
        jar.Store(url, "a=1; Max-Age=60", Top("http://a.test/"));
        jar.Store(url, "b=2; Expires=Sun, 13 Dec 2026 12:00:00 GMT", Top("http://a.test/"));
        jar.Store(url, "c=3", Top("http://a.test/"));
        Assert.Equal("a=1; b=2; c=3", Header(jar, "http://a.test/"));
        _now = _now.AddMinutes(2);
        Assert.Equal("b=2; c=3", Header(jar, "http://a.test/"));
        jar.Store(url, "c=; Max-Age=0", Top("http://a.test/"));
        Assert.Equal("b=2", Header(jar, "http://a.test/"));
        _now = _now.AddDays(2);
        Assert.Null(Header(jar, "http://a.test/"));
    }

    [Fact]
    public void SecureAndPrefixes()
    {
        CookieJar jar = Jar();
        Assert.False(jar.Store(new Uri("http://a.test/"), "s=1; Secure", Top("http://a.test/")));
        Assert.True(jar.Store(new Uri("https://a.test/"), "s=1; Secure", Top("https://a.test/")));
        Assert.Null(Header(jar, "http://a.test/"));
        Assert.False(jar.Store(new Uri("http://a.test/"), "s=2", Top("http://a.test/")));         // cannot shadow a Secure cookie
        Assert.False(jar.Store(new Uri("https://a.test/"), "__Secure-x=1", Top("https://a.test/")));
        Assert.False(jar.Store(new Uri("https://a.test/"), "__Host-x=1; Secure; Path=/; Domain=a.test", Top("https://a.test/")));
        Assert.True(jar.Store(new Uri("https://a.test/"), "__Host-x=1; Secure; Path=/", Top("https://a.test/")));
        Assert.False(jar.Store(new Uri("https://a.test/"), "n=1; SameSite=None", Top("https://a.test/")));       // None needs Secure
    }

    [Fact]
    public void ACrossSiteResponseCannotSetASameSiteCookieExceptByNavigatingTheTopLevel()
    {
        CookieJar jar = Jar();
        var image = new WebRequest(new Uri("https://tracker.test/pixel")) { Destination = RequestDestination.Image, TopLevel = new Uri("https://news.test/"), Initiator = Origin.Of(new Uri("https://news.test/")) };
        Assert.False(jar.Store(new Uri("https://tracker.test/pixel"), "id=1", image));
        Assert.True(jar.Store(new Uri("https://tracker.test/pixel"), "id=1; SameSite=None; Secure", image));
        Assert.True(jar.Store(new Uri("https://tracker.test/"), "lax=1", Top("https://tracker.test/")));
    }

    [Fact]
    public void ReplacingKeepsTheCreationOrder()
    {
        CookieJar jar = Jar();
        var url = new Uri("http://a.test/");
        jar.Store(url, "first=1", Top("http://a.test/"));
        _now = _now.AddSeconds(1);
        jar.Store(url, "second=2", Top("http://a.test/"));
        jar.Store(url, "first=again", Top("http://a.test/"));
        Assert.Equal("first=again; second=2", Header(jar, "http://a.test/"));
    }

    [Theory]
    [InlineData("Sun, 06 Nov 1994 08:49:37 GMT", "1994-11-06T08:49:37")]
    [InlineData("Sunday, 06-Nov-94 08:49:37 GMT", "1994-11-06T08:49:37")]
    [InlineData("Sun Nov  6 08:49:37 1994", "1994-11-06T08:49:37")]
    [InlineData("Wed, 01 Jan 2031 00:00:00 GMT", "2031-01-01T00:00:00")]
    [InlineData("not a date", null)]
    public void CookieDates(string text, string expected)
        => Assert.Equal(expected, SetCookie.ParseDate(text)?.UtcDateTime.ToString("s"));

    [Fact]
    public void OriginsAndSites()
    {
        Assert.Equal("https://example.test", Origin.Of(new Uri("https://www.example.test/x")).Site);
        Assert.True(Origin.SameSite(new Uri("https://a.example.test/"), new Uri("https://b.example.test:8443/")));
        Assert.False(Origin.SameSite(new Uri("http://example.test/"), new Uri("https://example.test/")));
        Assert.False(Origin.Of(new Uri("file:///tmp/a")).Equals(Origin.Of(new Uri("file:///tmp/a"))));
        Assert.Equal("http://127.0.0.1:8080", Origin.Of(new Uri("http://127.0.0.1:8080/x")).ToString());
    }
}
