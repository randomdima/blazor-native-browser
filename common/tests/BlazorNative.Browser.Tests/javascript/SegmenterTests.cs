using System.Globalization;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;
using BlazorNative.Browser.JavaScript.RegularExpressions;

namespace BlazorNative.Browser.Tests.JavaScript;

/// <summary>Intl.Segmenter over Unicode's default boundaries, and those boundaries against the UCD's own break tests.</summary>
public class SegmenterTests
{
    static string Run(string source)
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        return Conversions.ToDisplayString(ScriptCompiler.Evaluate(realm, source, new CompileOptions()));
    }

    static string Segments(string granularity, string text) =>
        $"[...new Intl.Segmenter('en', {{ granularity: '{granularity}' }}).segment({text})].map(s => s.segment + (s.isWordLike ? '*' : '')).join('|')";

    [Theory]
    [InlineData("grapheme", "'e\\u0301a👍🏽🇫🇷\\r\\n'", "e\u0301|a|👍🏽|🇫🇷|\r\n")]
    [InlineData("word", "\"Hello, world! It's 3.14 o'clock_now.\"", "Hello*|,| |world*|!| |It's*| |3.14*| |o'clock_now*|.")]
    [InlineData("word", "'can\\'t  stop'", "can't*|  |stop*")]
    [InlineData("word", "'東京 カタカナ'", "東*|京*| |カタカナ*")]
    [InlineData("sentence", "'Mr. Smith went home. He said \"Hi!\" Then left.\\nNew'", "Mr. |Smith went home. |He said \"Hi!\" |Then left.\n|New")]
    [InlineData("sentence", "'e.g. this one. 3.5 and U.S. Army'", "e.g. this one. |3.5 and U.S. |Army")]
    public void SegmentsByGranularity(string granularity, string text, string expected) => Assert.Equal(expected, Run(Segments(granularity, text)));

    [Theory]
    [InlineData("var s = new Intl.Segmenter('en', { granularity: 'word' }).segment('ab cd'); var c = s.containing(4); [c.segment, c.index, c.input, c.isWordLike, s.containing(5), s.containing(-1)].join()", "cd,3,ab cd,true,,")]
    [InlineData("var s = new Intl.Segmenter().segment('a👍🏽b'); [s.containing(2).segment, s.containing(3).index, s.containing(1.9).index].join()", "👍🏽,1,1")]
    [InlineData("var it = new Intl.Segmenter().segment('ab')[Symbol.iterator](); [Object.prototype.toString.call(it), 'isWordLike' in it.next().value, it.next().value.index, it.next().done].join()", "[object Segmenter String Iterator],false,1,true")]
    [InlineData("var o = new Intl.Segmenter('de-DE', { granularity: 'sentence' }).resolvedOptions(); o.locale + ',' + o.granularity + ',' + Object.prototype.toString.call(new Intl.Segmenter())", "de-DE,sentence,[object Intl.Segmenter]")]
    [InlineData("var e = []; try { Intl.Segmenter(); } catch (x) { e.push(x.name); } try { new Intl.Segmenter('en', { granularity: 'line' }); } catch (x) { e.push(x.name); } try { new Intl.Segmenter('en', 'x'); } catch (x) { e.push(x.name); } e.join()", "TypeError,RangeError,TypeError")]
    public void SegmentsObjectsAndOptions(string source, string expected) => Assert.Equal(expected, Run(source));

    [Theory]
    [InlineData("auxiliary/GraphemeBreakTest.txt", BreakGranularity.Grapheme)]
    [InlineData("auxiliary/WordBreakTest.txt", BreakGranularity.Word)]
    [InlineData("auxiliary/SentenceBreakTest.txt", BreakGranularity.Sentence)]
    public void MatchesTheUcdBreakTests(string file, BreakGranularity granularity)
    {
        string path = Path.Combine(UcdDirectory(), file);
        int cases = 0;
        var failures = new List<string>();
        foreach (string raw in File.ReadLines(path))
        {
            string line = raw.Split('#')[0].Trim();
            if (line.Length == 0)
                continue;
            // "÷ 0020 × 0308 ÷": a mark before each code point and at the end, ÷ a boundary and × none.
            var text = new System.Text.StringBuilder();
            var want = new List<int>();
            foreach (string token in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (token == "÷")
                    want.Add(text.Length);
                else if (token != "×")
                    text.Append(char.ConvertFromUtf32(int.Parse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
            }
            string s = text.ToString();
            var got = new List<int>();
            for (int p = 0; p < s.Length; p = UnicodeBreaks.Next(s, p, granularity))
                got.Add(p);
            got.Add(s.Length);
            cases++;
            if (!want.SequenceEqual(got))
                failures.Add($"{raw.Split('#')[0].Trim()}: got {string.Join(',', got)}");
        }
        // The BCL's text elements predate GB9c (Unicode 15.1's Indic conjunct breaks, 16 cases) and miss one
        // Extended_Pictographic change of the UCD's version (Tech-Debt J34).
        int allowed = granularity == BreakGranularity.Grapheme ? 17 : 0;
        Assert.True(cases > 100 && failures.Count <= allowed, $"{failures.Count} of {cases} failed:\n{string.Join('\n', failures.Take(20))}");
    }

    static string UcdDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var deps = new DirectoryInfo(Path.Combine(dir.FullName, "build", "deps"));
            if (deps.Exists && deps.GetDirectories("ucd-*").FirstOrDefault() is { } ucd)
                return ucd.FullName;
        }
        throw new DirectoryNotFoundException("build/deps/ucd-*: the RegExp project's FetchUcd target fetches it");
    }
}
