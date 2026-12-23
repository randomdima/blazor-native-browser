using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Tests.JavaScript;

public class PreParserTests
{
    [Fact]
    public void FindsPlainFunctionsAndTheirNames()
    {
        const string source = "function a(x) { var y = z; function b() { return w; } } var o = { function() {}, m() { function c() {} } };";
        var top = PreParser.Scan(source);
        Assert.Equal(2, top.Count);
        Assert.Single(top[0].Children);
        Assert.Contains("z", LoadCostTests.Names(top[0]));
        Assert.Contains("w", LoadCostTests.Names(top[0]));
        Assert.Equal(source.IndexOf("function c", StringComparison.Ordinal), top[1].Start);
    }

    [Fact]
    public void SkeletonCutsBodiesAndMapsPositions()
    {
        const string source = "f(); function f() { return 1; } g;";
        var top = PreParser.Scan(source);
        var skeleton = PreParser.Build(source, 0, source.Length, top);
        Assert.Equal("f(); function f() {} g;", skeleton.Text);
        Assert.Equal(source.IndexOf('g'), skeleton.ToOriginal(skeleton.Text.IndexOf('g')));
    }

    [Fact]
    public void RegexAndTemplatesDoNotConfuseBraces()
    {
        var top = PreParser.Scan("var r = /}/; var t = `${ {a: 1} }`; function f() { return '}'; }");
        Assert.Single(top);
    }
}
