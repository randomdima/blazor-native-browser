using BlazorNative.Browser.App.Model;

namespace BlazorNative.Browser.Tests.Browser;

public class AddressTests
{
    [Theory]
    [InlineData("https://example.com/a?b#c", "https://example.com/a?b#c")]
    [InlineData("  http://example.com  ", "http://example.com/")]
    [InlineData("example.com", "https://example.com/")]
    [InlineData("example.com/path?q=1", "https://example.com/path?q=1")]
    [InlineData("localhost:8080", "http://localhost:8080/")]
    [InlineData("localhost/x", "http://localhost/x")]
    [InlineData("127.0.0.1:5000/index.html", "http://127.0.0.1:5000/index.html")]
    [InlineData("about:home", "about:home")]
    [InlineData("file:///tmp/a%20b.html", "file:///tmp/a%20b.html")]
    [InlineData("/tmp/page.html", "file:///tmp/page.html")]
    public void Parses(string text, string expected) => Assert.Equal(expected, Address.Parse(text)!.AbsoluteUri);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("two words")]
    [InlineData("intranet")]
    [InlineData("javascript:alert(1)")]
    public void RefusesWhatNamesNothing(string text) => Assert.Null(Address.Parse(text));

    [Fact]
    public void HomeRelativePath()
        => Assert.Equal(new Uri(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "x.html")), Address.Parse("~/x.html"));

    [Fact]
    public void DisplaysFilesUnescaped() => Assert.Equal("file:///tmp/a b.html", Address.Display(new Uri("file:///tmp/a%20b.html")));
}
