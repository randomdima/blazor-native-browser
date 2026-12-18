using BlazorNative.Browser.Web.Url;

namespace BlazorNative.Browser.Tests.Web.Url;

/// <summary>
/// The URL Standard's parser (Browser-Plan WP4a, the port of whatwg-url): chosen cases of WPT's URL test data, the setters,
/// and application/x-www-form-urlencoded.
/// </summary>
public sealed class WebUrlTests
{
    [Theory]
    [InlineData("http://EXAMPLE.com:80/a/../b?c d#e f", null, "http://example.com/b?c%20d#e%20f")]
    [InlineData("\\\\x\\y", "http://h/", "http://x/y")]
    [InlineData("http://0x7f.1/", null, "http://127.0.0.1/")]
    [InlineData("http://[::1]:8080/", null, "http://[::1]:8080/")]
    [InlineData("http://[1:0:0:0:0:0:0:1]/", null, "http://[1::1]/")]
    [InlineData("mailto:Jane Doe", null, "mailto:Jane Doe")]
    [InlineData("file:///C|/x", null, "file:///C:/x")]
    [InlineData("http://bücher.example/", null, "http://xn--bcher-kva.example/")]
    [InlineData("?q=1", "https://a.test/p/x?y#z", "https://a.test/p/x?q=1")]
    [InlineData("  http://a.test/\t\n ", null, "http://a.test/")]
    [InlineData("sc://ñ/x", null, "sc://%C3%B1/x")]
    public void TheParserFollowsTheStandard(string input, string baseUrl, string expected)
        => Assert.Equal(expected, (baseUrl == null ? WebUrl.Parse(input) : WebUrl.Parse(input, baseUrl))?.Href);

    [Theory]
    [InlineData("data:a b ?q#f", "data:a b%20?q#f")]
    [InlineData("data:a\u0001b#x y\u0001z", "data:a%01b#x%20y%01z")]
    [InlineData("data:a#", "data:a#")]
    public void AnOpaquePathAndAFragmentAreEncodedAsTheyWere(string input, string expected) => Assert.Equal(expected, WebUrl.Parse(input).Href);

    /// <summary>
    /// A megabyte <c>data:</c> URL and fragment parse in linear time: appended a code point at a time to the URL's strings,
    /// a 270 K one took 4.2 s.
    /// </summary>
    [Fact]
    public void LongOpaquePathsAndFragmentsParseInLinearTime()
    {
        string payload = new('A', 1 << 20);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        WebUrl url = WebUrl.Parse("data:application/json;base64," + payload + "#" + payload);
        clock.Stop();
        Assert.Equal("application/json;base64," + payload, url.Pathname);
        Assert.Equal("#" + payload, url.Hash);
        Assert.True(clock.ElapsedMilliseconds < 2000, $"{clock.ElapsedMilliseconds} ms");
    }

    [Theory]
    [InlineData("http://a b/")]
    [InlineData("http://[::1/")]
    [InlineData("http://1.2.3.256/")]
    [InlineData("http://example.com:65536/")]
    [InlineData("x")]
    public void FailuresFail(string input) => Assert.Null(WebUrl.Parse(input));

    [Fact]
    public void SettersChangeTheirComponent()
    {
        WebUrl url = WebUrl.Parse("https://user:pw@a.test:8443/p?q#h");
        Assert.Equal("https://a.test:8443", url.Origin);
        url.Protocol = "http";
        url.HostAndPort = "b.test:80";
        url.Pathname = "/x y";
        url.Search = "?k=v";
        url.Hash = "";
        Assert.Equal("http://user:pw@b.test/x%20y?k=v", url.Href);
        url.Protocol = "mailto";
        Assert.Equal("http", url.Scheme);
    }

    [Fact]
    public void UrlEncodedRoundTrips()
    {
        List<KeyValuePair<string, string>> pairs = UrlEncoded.Parse("a=1&b=x+y&&c=%E2%9C%93&d");
        Assert.Equal(["a=1", "b=x y", "c=✓", "d="], pairs.Select(p => p.Key + "=" + p.Value));
        Assert.Equal("a=1&b=x+y&c=%E2%9C%93&d=", UrlEncoded.Serialize(pairs));
    }
}
