using System.Text;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// A script's source text as the engine keeps it after its parse, for <c>Function.prototype.toString</c>, lazy parses and
/// error positions: a byte a character where the text is Latin-1, which nearly all of the web's is (Memory-Plan ME17).
/// Positions are the text's, in UTF-16 units, whatever is stored. Immutable, so any thread may read it.
/// </summary>
/// <remarks>Internal to the engine (Speedometer-Plan §4): a string read from it is an ordinary .NET <c>string</c>, and no
/// value a script sees refers to it.</remarks>
public sealed class ScriptSource
{
    /// <summary>Below this the text is kept as it is.</summary>
    const int MinChars = 4096;
    const int SegmentShift = 12, SegmentChars = 1 << SegmentShift;

    /// <summary>The text itself where narrowing it would save nothing; otherwise null.</summary>
    readonly string whole;
    /// <summary>A byte for every character; meaningless in the segments <see cref="wide"/> holds.</summary>
    readonly byte[] narrow;
    /// <summary>The segments holding a character past Latin-1, by index; null when there is none.</summary>
    /// <remarks>A few such characters are common in a large bundle, so they widen their segment, not the file.</remarks>
    readonly string[] wide;
    int[] lineStarts;

    public int Length { get; }

    /// <param name="shared">The host keeps the string as long as the script lives, so a narrowed copy would only add to it.</param>
    public ScriptSource(string text, bool shared = false)
    {
        Length = text.Length;
        if (shared || text.Length < MinChars)
        {
            whole = text;
            return;
        }
        int segments = (text.Length + SegmentChars - 1) >> SegmentShift, widened = 0;
        for (int i = 0; i < segments; i++)
        {
            var segment = SegmentOf(text, i);
            if (!segment.ContainsAnyExceptInRange('\0', '\u00ff'))
                continue;
            // A wide segment takes three bytes a character here, a narrow one one, the string two.
            if (++widened * 2 >= segments)
            {
                (whole, wide) = (text, null);
                return;
            }
            (wide ??= new string[segments])[i] = segment.ToString();
        }
        narrow = Encoding.Latin1.GetBytes(text);
    }

    static ReadOnlySpan<char> SegmentOf(string text, int i)
    {
        int at = i << SegmentShift;
        return text.AsSpan(at, Math.Min(SegmentChars, text.Length - at));
    }

    public char this[int index] =>
        whole is not null ? whole[index]
        : wide?[index >> SegmentShift] is { } segment ? segment[index & (SegmentChars - 1)]
        : (char)narrow[index];

    public string Substring(int start, int length) =>
        whole is not null ? whole.Substring(start, length)
        : string.Create(length, (Source: this, start), static (to, from) => from.Source.CopyTo(from.start, to));

    public override string ToString() => whole ?? Substring(0, Length);

    void CopyTo(int start, Span<char> to)
    {
        Encoding.Latin1.GetChars(narrow.AsSpan(start, to.Length), to);
        if (wide is null || to.IsEmpty)
            return;
        int end = start + to.Length;
        for (int i = start >> SegmentShift; i <= (end - 1) >> SegmentShift; i++)
            if (wide[i] is { } segment)
            {
                int at = i << SegmentShift, first = Math.Max(start, at), last = Math.Min(end, at + segment.Length);
                segment.AsSpan(first - at, last - first).CopyTo(to[(first - start)..]);
            }
    }

    /// <summary>1-based, columns in UTF-16 units, lines ended by ECMAScript's line terminators.</summary>
    public (int Line, int Column) LineAndColumn(int position)
    {
        var starts = lineStarts ??= FindLineStarts();
        int index = Array.BinarySearch(starts, position);
        if (index < 0)
            index = ~index - 1;
        return (index + 1, position - starts[index] + 1);
    }

    int[] FindLineStarts()
    {
        var list = new List<int> { 0 };
        for (int i = 0; i < Length; i++)
        {
            char c = this[i];
            if (c == '\r' && i + 1 < Length && this[i + 1] == '\n')
                continue;
            if (c is '\n' or '\r' or '\u2028' or '\u2029')
                list.Add(i + 1);
        }
        return list.ToArray();
    }
}
