namespace BlazorNative.Browser.JavaScript.RegularExpressions;

/// <summary>An immutable set of code points (code units outside the <c>u</c> and <c>v</c> modes): sorted, disjoint,
/// non-adjacent inclusive ranges.</summary>
public sealed class CodePointSet : IEquatable<CodePointSet>
{
    public const int MaxCodePoint = 0x10FFFF;

    public static readonly CodePointSet Empty = new([]);

    readonly (int Lo, int Hi)[] ranges;

    CodePointSet((int Lo, int Hi)[] normalized) => ranges = normalized;

    public ReadOnlySpan<(int Lo, int Hi)> Ranges => ranges;

    public static CodePointSet Of(int c) => new([(c, c)]);

    public static CodePointSet Range(int lo, int hi) => lo > hi ? Empty : new([(lo, hi)]);

    public static CodePointSet FromRanges(IEnumerable<(int Lo, int Hi)> items)
    {
        var sorted = items.Where(r => r.Lo <= r.Hi).ToArray();
        Array.Sort(sorted, static (a, b) => a.Lo.CompareTo(b.Lo));
        return new(Merge(sorted));
    }

    /// <summary>Ranges already sorted by start, possibly overlapping or adjacent.</summary>
    static (int, int)[] Merge(ReadOnlySpan<(int Lo, int Hi)> sorted)
    {
        var result = new List<(int Lo, int Hi)>(sorted.Length);
        foreach (var (lo, hi) in sorted)
        {
            if (result.Count > 0 && lo <= result[^1].Hi + 1)
                result[^1] = (result[^1].Lo, Math.Max(result[^1].Hi, hi));
            else
                result.Add((lo, hi));
        }
        return [.. result];
    }

    public static CodePointSet FromChars(string chars) => FromRanges(chars.Select(c => ((int)c, (int)c)));

    public bool IsEmpty => ranges.Length == 0;

    public int Count
    {
        get
        {
            int n = 0;
            foreach (var (lo, hi) in ranges)
                n += hi - lo + 1;
            return n;
        }
    }

    public bool Contains(int c)
    {
        int lo = 0, hi = ranges.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            if (c < ranges[mid].Lo)
                hi = mid - 1;
            else if (c > ranges[mid].Hi)
                lo = mid + 1;
            else
                return true;
        }
        return false;
    }

    public bool IsSingle(out int c)
    {
        bool single = ranges.Length == 1 && ranges[0].Lo == ranges[0].Hi;
        c = single ? ranges[0].Lo : -1;
        return single;
    }

    public CodePointSet Union(CodePointSet other)
    {
        if (other.IsEmpty)
            return this;
        if (IsEmpty)
            return other;
        var all = new (int, int)[ranges.Length + other.ranges.Length];
        int i = 0, j = 0, k = 0;
        while (i < ranges.Length || j < other.ranges.Length)
            all[k++] = j >= other.ranges.Length || i < ranges.Length && ranges[i].Lo <= other.ranges[j].Lo ? ranges[i++] : other.ranges[j++];
        return new(Merge(all));
    }

    /// <summary>The code points up to <paramref name="max"/> not in the set.</summary>
    public CodePointSet Complement(int max)
    {
        var result = new List<(int, int)>(ranges.Length + 1);
        int next = 0;
        foreach (var (lo, hi) in ranges)
        {
            if (lo > max)
                break;
            if (lo > next)
                result.Add((next, lo - 1));
            next = hi + 1;
        }
        if (next <= max)
            result.Add((next, max));
        return new([.. result]);
    }

    public CodePointSet Intersect(CodePointSet other)
    {
        var result = new List<(int, int)>();
        int i = 0, j = 0;
        while (i < ranges.Length && j < other.ranges.Length)
        {
            int lo = Math.Max(ranges[i].Lo, other.ranges[j].Lo), hi = Math.Min(ranges[i].Hi, other.ranges[j].Hi);
            if (lo <= hi)
                result.Add((lo, hi));
            if (ranges[i].Hi < other.ranges[j].Hi)
                i++;
            else
                j++;
        }
        return new([.. result]);
    }

    public CodePointSet Subtract(CodePointSet other) => other.IsEmpty ? this : Intersect(other.Complement(MaxCodePoint));

    public CodePointSet Clip(int lo, int hi) => Intersect(Range(lo, hi));

    public bool Equals(CodePointSet other) => other is not null && ranges.AsSpan().SequenceEqual(other.ranges);

    public override bool Equals(object obj) => Equals(obj as CodePointSet);

    public override int GetHashCode()
    {
        var h = new HashCode();
        foreach (var r in ranges)
            h.Add(r);
        return h.ToHashCode();
    }
}
