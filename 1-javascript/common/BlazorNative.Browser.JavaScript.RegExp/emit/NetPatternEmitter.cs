using System.Text;

namespace BlazorNative.Browser.JavaScript.RegularExpressions;

/// <summary>
/// Writes a parsed pattern as a .NET pattern that matches as ECMAScript's does, run with no option but
/// <c>CultureInvariant</c> (and <c>Compiled</c> once hot): every set spelled out, every JavaScript group an explicitly
/// numbered one, and the rewrites of SP4's table (Browser-Plan §3.6) where the two engines differ.
/// </summary>
sealed class NetPatternEmitter
{
    readonly StringBuilder sb = new();
    readonly bool unicode;
    /// <summary>Backreferences compared exactly: the matcher runs the pattern over an input whose characters it replaced
    /// by their case classes' representatives (<see cref="RegExpProgram"/>).</summary>
    readonly bool exactBackreferences;
    int helper;
    /// <summary>Inside a lookbehind .NET matches right to left, so a sequence runs from its end: the helpers that must
    /// come first in an iteration go at its end.</summary>
    bool rightToLeft;

    NetPatternEmitter(bool unicode, bool exactBackreferences)
    {
        this.unicode = unicode;
        this.exactBackreferences = exactBackreferences;
    }

    /// <summary>The pattern; with <paramref name="sticky"/> anchored where the match is asked for (<c>\G</c>).</summary>
    public static string Emit(ParsedPattern pattern, bool sticky, bool exactBackreferences)
    {
        bool unicode = (pattern.Flags & (RegExpFlags.Unicode | RegExpFlags.UnicodeSets)) != 0;
        var e = new NetPatternEmitter(unicode, exactBackreferences);
        if (sticky)
            e.sb.Append(@"\G");
        // With full Unicode a match never starts inside a surrogate pair (§22.2.7.2: AdvanceStringIndex).
        if (unicode)
            e.sb.Append(@"(?<![\uD800-\uDBFF](?=[\uDC00-\uDFFF]))");
        e.sb.Append("(?:");
        e.Write(pattern.Root);
        e.sb.Append(')');
        return e.sb.ToString();
    }

    void Write(Node n)
    {
        switch (n)
        {
            case EmptyNode:
                break;
            case SetNode s:
                WriteSet(s.Set);
                break;
            case StringsNode st:
                WriteStrings(st);
                break;
            case SequenceNode q:
                foreach (var i in q.Items)
                    Write(i);
                break;
            case AlternationNode a:
                sb.Append("(?:");
                for (int i = 0; i < a.Alternatives.Count; i++)
                {
                    if (i > 0)
                        sb.Append('|');
                    Write(a.Alternatives[i]);
                }
                sb.Append(')');
                break;
            case GroupNode g:
                sb.Append(g.Capture > 0 ? $"(?<{g.Capture}>" : "(?:");
                Write(g.Body);
                sb.Append(')');
                break;
            case LookaroundNode l:
                sb.Append(l.Behind ? l.Negative ? "(?<!" : "(?<=" : l.Negative ? "(?!" : "(?=");
                bool saved = rightToLeft;
                rightToLeft = l.Behind;
                Write(l.Body);
                rightToLeft = saved;
                sb.Append(')');
                break;
            case AssertionNode a:
                WriteAssertion(a);
                break;
            case BackreferenceNode b:
                WriteBackreference(b);
                break;
            case QuantifierNode q:
                WriteQuantifier(q);
                break;
            default:
                throw new InvalidOperationException(n.GetType().Name);
        }
    }

    void WriteStrings(StringsNode st)
    {
        sb.Append("(?:");
        bool first = true;
        foreach (var s in st.Strings)
        {
            if (!first)
                sb.Append('|');
            first = false;
            foreach (var c in s)
                WriteSet(c);
        }
        if (!st.Singles.IsEmpty)
        {
            if (!first)
                sb.Append('|');
            WriteSet(st.Singles);
        }
        else if (first)
            sb.Append("(?!)");
        sb.Append(')');
    }

    const string LineTerminators = @"\n\r\u2028\u2029";

    void WriteAssertion(AssertionNode a)
    {
        switch (a.Kind)
        {
            case AssertionKind.InputStart:
                sb.Append(@"\A");
                break;
            case AssertionKind.InputEnd:
                sb.Append(@"\z");
                break;
            case AssertionKind.LineStart:
                sb.Append($"(?<![^{LineTerminators}])");
                break;
            case AssertionKind.LineEnd:
                sb.Append($"(?![^{LineTerminators}])");
                break;
            default:
                {
                    // JavaScript's word characters are ASCII (with U+017F and U+212A under u and i); .NET's \b is Unicode's.
                    var w = new StringBuilder();
                    ClassBody(w, a.Word.Clip(0, 0xFFFF));
                    string wc = $"[{w}]";
                    sb.Append(a.Kind == AssertionKind.WordBoundary
                        ? $"(?:(?<={wc})(?!{wc})|(?<!{wc})(?={wc}))"
                        : $"(?:(?<={wc})(?={wc})|(?<!{wc})(?!{wc}))");
                    break;
                }
        }
    }

    void WriteBackreference(BackreferenceNode b)
    {
        // A reference to a group that has not participated matches empty in JavaScript and fails in .NET: (?(n)\n|).
        // Groups sharing a name: whichever participated.
        sb.Append(b.IgnoreCase && !exactBackreferences ? "(?i:" : "(?:");
        foreach (int g in b.Groups)
            sb.Append($"(?({g})\\{g}|");
        sb.Append(')', b.Groups.Length);
        sb.Append(')');
    }

    void WriteQuantifier(QuantifierNode q)
    {
        var captures = new List<int>();
        q.Body.Captures(captures);
        long max = q.Max < 0 || q.Max > int.MaxValue ? -1 : q.Max;
        long min = q.Min;
        if (min > int.MaxValue)
        {
            if (!q.Body.Nullable)
            {
                sb.Append("(?!)");
                return;
            }
            // A string cannot hold that many non-empty iterations: the rest match empty.
            min = int.MaxValue;
        }
        // JavaScript clears the body's captures at the start of every iteration (RepeatMatcher, §22.2.2.3.1 step 4); .NET
        // keeps the last. Pop each one .NET holds; with at most one iteration they are clear on entry already.
        var reset = new StringBuilder();
        if (captures.Count > 0 && max != 1)
            foreach (int c in captures)
                reset.Append($"(?({c})(?<-{c}>))");
        string lazy = q.Greedy ? "" : "?";
        bool emptyCheck = q.Body.Nullable && (max < 0 || max > min);
        if (!emptyCheck)
        {
            WriteIterations(q.Body, reset, min, max);
            sb.Append(lazy);
            return;
        }
        // JavaScript fails an iteration past the minimum that matches empty (RepeatMatcher step 2.b) and backtracks into it;
        // .NET accepts it and leaves the loop. The iteration's span is a helper group, and an empty one fails: a
        // backreference at the end of the input matches only empty.
        int h = helper++;
        string check = $"(?!(?>[\\s\\S]*)\\k<_w{h}>)";
        sb.Append("(?:");
        if (min > 0 && !rightToLeft)
            WriteIterations(q.Body, reset, min, min);
        sb.Append("(?:");
        if (!rightToLeft)
            sb.Append(reset);
        else
            sb.Append(check);
        sb.Append($"(?<_w{h}>");
        Write(q.Body);
        sb.Append(')');
        if (!rightToLeft)
            sb.Append(check);
        else
            sb.Append(reset);
        sb.Append(')');
        sb.Append(Bounds(0, max < 0 ? -1 : max - min)).Append(lazy);
        if (min > 0 && rightToLeft)
            WriteIterations(q.Body, reset, min, min);
        sb.Append(')');
    }

    void WriteIterations(Node body, StringBuilder reset, long min, long max)
    {
        sb.Append("(?:");
        if (!rightToLeft)
            sb.Append(reset);
        Write(body);
        if (rightToLeft)
            sb.Append(reset);
        sb.Append(')').Append(Bounds(min, max));
    }

    static string Bounds(long min, long max) => (min, max) switch
    {
        (0, -1) => "*",
        (1, -1) => "+",
        (0, 1) => "?",
        (1, 1) => "",
        (_, -1) => $"{{{min},}}",
        _ when min == max => $"{{{min}}}",
        _ => $"{{{min},{max}}}",
    };

    // ---- sets

    void WriteSet(CodePointSet s)
    {
        if (!unicode)
        {
            if (s.IsSingle(out int c))
                AppendChar(sb, c);
            else if (s.IsEmpty)
                sb.Append("(?!)");
            else if (s.Ranges.Length == 1 && s.Ranges[0] == (0, 0xFFFF))
                sb.Append(@"[\s\S]");
            else
            {
                sb.Append('[');
                ClassBody(sb, s);
                sb.Append(']');
            }
            return;
        }
        // Full Unicode: a code point is one or two code units, and a surrogate matches only when unpaired.
        var alternatives = new List<string>();
        var bmp = s.Clip(0, 0xD7FF).Union(s.Clip(0xE000, 0xFFFF));
        if (!bmp.IsEmpty)
        {
            var b = new StringBuilder();
            if (bmp.IsSingle(out int c))
                AppendChar(b, c);
            else
                ClassBody(b.Append('['), bmp).Append(']');
            alternatives.Add(b.ToString());
        }
        var high = s.Clip(0xD800, 0xDBFF);
        if (!high.IsEmpty)
            alternatives.Add(ClassBody(new StringBuilder("["), high).Append(@"](?![\uDC00-\uDFFF])").ToString());
        var low = s.Clip(0xDC00, 0xDFFF);
        if (!low.IsEmpty)
            alternatives.Add(ClassBody(new StringBuilder(@"(?<![\uD800-\uDBFF])["), low).Append(']').ToString());
        var astral = s.Clip(0x10000, CodePointSet.MaxCodePoint);
        if (!astral.IsEmpty)
            alternatives.AddRange(AstralAlternatives(astral));
        if (alternatives.Count == 0)
            sb.Append("(?!)");
        else if (alternatives.Count == 1 && !alternatives[0].Contains('|'))
            sb.Append(alternatives[0]);
        else
            sb.Append("(?:").AppendJoin('|', alternatives).Append(')');
    }

    /// <summary>Astral code points as surrogate pairs, grouped by their high surrogate: runs of high surrogates whose
    /// whole low range is in the set become one <c>[hi-hi][\uDC00-\uDFFF]</c>.</summary>
    static List<string> AstralAlternatives(CodePointSet astral)
    {
        var byHigh = new SortedDictionary<int, List<(int, int)>>();
        foreach (var (lo, hi) in astral.Ranges)
        {
            for (int h = (lo - 0x10000) >> 10; h <= (hi - 0x10000) >> 10; h++)
            {
                int blockLo = 0x10000 + (h << 10), blockHi = blockLo + 0x3FF;
                int a = Math.Max(lo, blockLo) - blockLo, b = Math.Min(hi, blockHi) - blockLo;
                if (!byHigh.TryGetValue(h, out var l))
                    byHigh[h] = l = [];
                l.Add((0xDC00 + a, 0xDC00 + b));
            }
        }
        var result = new List<string>();
        int fullStart = -1, fullEnd = -1;
        void FlushFull()
        {
            if (fullStart < 0)
                return;
            var hs = ClassBody(new StringBuilder("["), CodePointSet.Range(0xD800 + fullStart, 0xD800 + fullEnd));
            result.Add(hs.Append(@"][\uDC00-\uDFFF]").ToString());
            fullStart = -1;
        }
        foreach (var (h, lows) in byHigh)
        {
            if (lows.Count == 1 && lows[0] == (0xDC00, 0xDFFF))
            {
                if (fullStart < 0 || fullEnd != h - 1)
                {
                    FlushFull();
                    fullStart = h;
                }
                fullEnd = h;
                continue;
            }
            FlushFull();
            var b = new StringBuilder();
            AppendChar(b, 0xD800 + h);
            ClassBody(b.Append('['), CodePointSet.FromRanges(lows)).Append(']');
            result.Add(b.ToString());
        }
        FlushFull();
        return result;
    }

    static StringBuilder ClassBody(StringBuilder sb, CodePointSet s)
    {
        foreach (var (lo, hi) in s.Ranges)
        {
            AppendChar(sb, lo);
            if (hi > lo)
            {
                if (hi > lo + 1)
                    sb.Append('-');
                AppendChar(sb, hi);
            }
        }
        return sb;
    }

    /// <summary>A character in the pattern: ASCII letters, digits and a few safe punctuators as themselves, every other as
    /// <c>\uXXXX</c>, so nothing is read as .NET syntax.</summary>
    static void AppendChar(StringBuilder sb, int c)
    {
        if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or ' ' or ',' or '%' or '@' or '!' or '"' or '\'' or ';' or ':' or '=' or '<' or '>' or '&' or '~' or '`' or '/')
            sb.Append((char)c);
        else
            sb.Append($"\\u{c:X4}");
    }
}
