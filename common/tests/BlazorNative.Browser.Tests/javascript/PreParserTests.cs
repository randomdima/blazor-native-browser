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
    public void CompactedNamesKeepEveryNameAndMark()
    {
        // 150 names, every third assigned: the marks span several words of bits.
        string body = string.Join(" ", Enumerable.Range(0, 150).Select(i => i % 3 == 0 ? $"v{i} = 1;" : $"use(v{i});"));
        var top = PreParser.Scan("function f() { " + body + " }");
        var names = new List<(string Name, bool Assigned)>();
        top[0].VisitNames((name, assigned) => names.Add((name, assigned)));
        // Its own name is among its tokens.
        Assert.Equal(152, names.Count);
        Assert.Contains(("use", false), names);
        Assert.Contains(("f", false), names);
        Assert.All(names.Where(n => n.Name is not ("use" or "f")), n => Assert.Equal(int.Parse(n.Name[1..]) % 3 == 0, n.Assigned));
    }

    [Fact]
    public void RegexAndTemplatesDoNotConfuseBraces()
    {
        var top = PreParser.Scan("var r = /}/; var t = `${ {a: 1} }`; function f() { return '}'; }");
        Assert.Single(top);
    }
}
