using Test262;

namespace BlazorNative.Browser.Tests.Test262Runner;

public class FrontmatterTests
{
    [Fact]
    public void ReadsFlowAndBlockListsAndNegative()
    {
        const string source = """
            // Copyright header
            /*---
            esid: sec-example
            description: |
              A description: with a colon
              - and a dash line
            negative:
              phase: parse
              type: SyntaxError
            flags: [onlyStrict, "noStrict"]
            features:
              - class-fields-public
              - 'BigInt'
            includes: [compareArray.js,
              propertyHelper.js]
            ---*/
            $DONOTEVALUATE();
            """;
        TestFile test = TestFile.Read("language/x.js", source);
        Assert.Equal(["onlyStrict", "noStrict"], test.Flags);
        Assert.Equal(["class-fields-public", "BigInt"], test.Features);
        Assert.Equal(["compareArray.js", "propertyHelper.js"], test.Includes);
        Assert.Equal("parse", test.NegativePhase);
        Assert.Equal("SyntaxError", test.NegativeType);
    }

    [Fact]
    public void WithoutFrontmatterIsAPlainTest()
    {
        TestFile test = TestFile.Read("x.js", "1 + 1;");
        Assert.Empty(test.Flags);
        Assert.Null(test.NegativePhase);
        Assert.Equal([Scenario.Sloppy, Scenario.Strict], test.Scenarios());
    }

    [Theory]
    [InlineData("module", "Module")]
    [InlineData("raw", "Sloppy")]
    [InlineData("noStrict", "Sloppy")]
    [InlineData("onlyStrict", "Strict")]
    public void FlagsChooseOneScenario(string flag, string expected)
    {
        TestFile test = TestFile.Read("x.js", $"/*---\nflags: [{flag}]\n---*/");
        Assert.Equal([Enum.Parse<Scenario>(expected)], test.Scenarios());
    }

    [Fact]
    public void StrictScenarioPrependsTheDirective()
    {
        TestFile test = TestFile.Read("x.js", "with (a) {}");
        Assert.StartsWith("\"use strict\";", test.SourceFor(Scenario.Strict));
        Assert.Equal("with (a) {}", test.SourceFor(Scenario.Sloppy));
    }

    [Fact]
    public void ParseEngineJudgesBothWays()
    {
        var engine = new ParseEngine();
        TestFile with = TestFile.Read("x.js", "with (a) {}");
        Assert.True(engine.Run(with, Scenario.Sloppy).Passed);
        Assert.False(engine.Run(with, Scenario.Strict).Passed);

        TestFile negative = TestFile.Read("y.js", "/*---\nnegative:\n  phase: parse\n  type: SyntaxError\n---*/\nwith (a) {}");
        Assert.False(engine.Run(negative, Scenario.Sloppy).Passed);
        Assert.True(engine.Run(negative, Scenario.Strict).Passed);
    }
}
