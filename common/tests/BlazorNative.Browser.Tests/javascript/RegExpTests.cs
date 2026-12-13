using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Tests.JavaScript;

/// <summary>RegExp's paths beyond test262's reach: the pristine fast paths against the specification's steps, exact
/// case-insensitive backreferences, and the interpreted and compiled tiers agreeing.</summary>
public class RegExpTests
{
    static string Run(string source, bool lazy = true)
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        return Conversions.ToDisplayString(ScriptCompiler.Evaluate(realm, source, new CompileOptions { Lazy = lazy }));
    }

    /// <summary>A RegExp whose own <c>exec</c> calls the built-in one takes the specification's path; a plain one the
    /// fast path. Both must agree.</summary>
    [Theory]
    [InlineData("s.replace(r, '[$2|$1|$<w>|$&|$`]')")]
    [InlineData("s.replace(r, function (m, a, b, i) { return a + i; })")]
    [InlineData("s.split(r).join('/')")]
    [InlineData("s.split(r, 3).join('/')")]
    [InlineData("String(s.match(r))")]
    [InlineData("s.search(r) + ',' + r.lastIndex")]
    [InlineData("[...s.matchAll(r)].map(m => m.index + m[0]).join()")]
    public void FastPathsMatchTheSpecificationsSteps(string use)
    {
        string setup = "var s = 'a1-b22, c333 -d'; var r = /(\\d*)(?<w>[a-z]?)/gu; ";
        string slow = setup + "r.exec = function (x) { return RegExp.prototype.exec.call(this, x); }; ";
        Assert.Equal(Run(setup + use), Run(slow + use));
    }

    [Theory]
    // Canonicalize without u leaves U+212A (Kelvin) alone; .NET's case table folds it to k.
    [InlineData("/(k)\\1/i.test('k\\u212a')", "false")]
    [InlineData("/(k)\\1/iu.test('k\\u212a')", "true")]
    [InlineData("/(\\u017f)\\1/i.test('\\u017fs')", "false")]
    [InlineData("/(\\u017f)\\1/iu.test('\\u017fs')", "true")]
    [InlineData("/(\\u00e9)\\1/i.exec('x\\u00e9\\u00c9y').index", "1")]
    // Astral case pairs: .NET compares code units.
    [InlineData("/(\\u{10400})\\1/iu.test('\\u{10400}\\u{10428}')", "true")]
    public void CaseInsensitiveBackreferencesAreExact(string source, string expected) => Assert.Equal(expected, Run(source));

    [Theory]
    // A literal behind a variable prefix: the prefilter skips to it, then the match starts up to the prefix before it.
    [InlineData("var r = /(^|[^\\\\])\"\\/Q\\(/g; var s = '\"/Q( x\\\\\"/Q( y\"/Q('; var m = []; var a; while (a = r.exec(s)) m.push(a.index + ':' + a[1]); m.join()", "0:,12:y")]
    [InlineData("/(?<=a)b?cd/.exec('xacd').index + ',' + /x?yz/.test('xyy') + ',' + /(ab|c)d/y.test('zcd')", "2,false,false")]
    [InlineData("var r = /.{0,2}foo/g; r.lastIndex = 3; r.exec('abfoo abfoo').index + ',' + r.lastIndex", "6,11")]
    public void LiteralPrefilterKeepsMatches(string source, string expected) => Assert.Equal(expected, Run(source));

    [Fact]
    public void ReplacerSeesEveryMatchBeforeItRuns()
    {
        // The specification collects every match before the first call: a replacer moving lastIndex changes nothing.
        Assert.Equal("[a][b][c]", Run("var r = /\\w/g; 'abc'.replace(r, function (m) { r.lastIndex = 0; return '[' + m + ']'; })"));
    }

    [Fact]
    public void CompiledTierMatchesAsTheInterpreter()
    {
        // A long input compiles the regex at once (RegExpProgram.CompileForLength); a short one stays interpreted.
        string source = "var r = /(?<=\\b)(\\w)(\\w*)\\1\\b/g; var short = 'abca xyzzx ok'; var long = short + ' '.repeat(40000) + short; "
            + "short.match(r).join() + '|' + long.match(r).join()";
        Assert.Equal("abca,xyzzx|abca,xyzzx,abca,xyzzx", Run(source));
    }

    [Theory]
    [InlineData("function f() { return /(?<a>x)(?<a>y)/; }")]
    [InlineData("function f() { return /a{2,1}/; }")]
    [InlineData("function f() { return /\\p{Basic_Emoji}/u; }")]
    public void PatternErrorsAreEarly(string source)
    {
        // Eagerly parsed: the lazy pre-parse checks a skipped body at its first call (Tech-Debt J1).
        var e = Assert.Throws<JsException>(() => Run(source, lazy: false));
        Assert.Equal(ErrorKind.SyntaxError, e.Kind);
    }
}
