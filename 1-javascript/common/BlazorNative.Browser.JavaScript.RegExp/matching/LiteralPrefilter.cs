namespace BlazorNative.Browser.JavaScript.RegularExpressions;

/// <summary>
/// A literal every match holds within a bounded distance of its start (Tech-Debt J14): <c>(^|[^\\])"\/Qngr\(</c>'s
/// <c>"\/Qngr(</c> at most one character in. .NET finds no literal to search for behind such a variable prefix and tries
/// every position; an ordinal <c>IndexOf</c> of the literal first skips to where a match can start, or to no match.
/// </summary>
sealed class LiteralPrefilter
{
    public readonly string Literal;
    /// <summary>The most code units between a match's start and the literal.</summary>
    public readonly int MaxPrefix;

    LiteralPrefilter(string literal, int maxPrefix)
    {
        Literal = literal;
        MaxPrefix = maxPrefix;
    }

    /// <summary>The prefilter of a pattern's top-level sequence: its longest run of single characters whose prefix has
    /// a bounded width; null when there is none or when it begins the pattern (.NET searches for that one itself).</summary>
    public static LiteralPrefilter For(ParsedPattern pattern, bool fullUnicode)
    {
        var items = pattern.Root is SequenceNode s ? s.Items : [pattern.Root];
        string best = null;
        int bestPrefix = 0;
        long max = 0;
        var run = new System.Text.StringBuilder();
        long runPrefix = 0;
        foreach (var item in items)
        {
            if (item is SetNode set && set.Set.IsSingle(out int c) && c <= 0xFFFF && !(c is >= 0xD800 and <= 0xDFFF))
            {
                if (run.Length == 0)
                    runPrefix = max;
                run.Append((char)c);
                max++;
                continue;
            }
            Take();
            long width = MaxWidth(item, fullUnicode);
            if (width < 0)
                break;
            max += width;
            if (max > 64)
                break;
        }
        Take();
        return best is null || bestPrefix == 0 ? null : new LiteralPrefilter(best, bestPrefix);

        void Take()
        {
            if (run.Length > (best?.Length ?? 0))
            {
                best = run.ToString();
                bestPrefix = (int)runPrefix;
            }
            run.Clear();
        }
    }

    /// <summary>The most code units a node can match; -1 when unbounded or unknown (a backreference).</summary>
    static long MaxWidth(Node node, bool fullUnicode)
    {
        switch (node)
        {
            case SetNode s:
                return fullUnicode && Astral(s.Set) ? 2 : 1;
            case StringsNode strings:
            {
                long most = fullUnicode && Astral(strings.Singles) ? 2 : 1;
                foreach (var str in strings.Strings)
                    most = Math.Max(most, str.Count * (fullUnicode ? 2L : 1L));
                return most;
            }
            case SequenceNode seq:
            {
                long sum = 0;
                foreach (var i in seq.Items)
                {
                    long w = MaxWidth(i, fullUnicode);
                    if (w < 0)
                        return -1;
                    sum += w;
                }
                return sum;
            }
            case AlternationNode alt:
            {
                long most = 0;
                foreach (var a in alt.Alternatives)
                {
                    long w = MaxWidth(a, fullUnicode);
                    if (w < 0)
                        return -1;
                    most = Math.Max(most, w);
                }
                return most;
            }
            case GroupNode g:
                return MaxWidth(g.Body, fullUnicode);
            case QuantifierNode q:
            {
                if (q.Max < 0)
                    return -1;
                long w = MaxWidth(q.Body, fullUnicode);
                return w < 0 || q.Max > 1024 ? -1 : w * q.Max;
            }
            case LookaroundNode or AssertionNode or EmptyNode:
                return 0;
            default:
                return -1;
        }
    }

    static bool Astral(CodePointSet set) => !set.IsEmpty && set.Ranges[^1].Hi > 0xFFFF;

    /// <summary>Where a match at or after <paramref name="start"/> can begin; -1 when none can.</summary>
    public int Skip(string subject, int start)
    {
        int at = subject.IndexOf(Literal, start, StringComparison.Ordinal);
        return at < 0 ? -1 : Math.Max(start, at - MaxPrefix);
    }
}
