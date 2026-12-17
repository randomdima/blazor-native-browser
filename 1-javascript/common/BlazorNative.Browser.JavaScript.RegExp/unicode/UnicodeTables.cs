using System.Text;

namespace BlazorNative.Browser.JavaScript.RegularExpressions;

/// <summary>
/// The Unicode data the engine needs, generated from the UCD at build time (common/tools/ucd-tables.cs) and embedded:
/// case canonicalization for <c>i</c>, the property escapes' sets, v-mode's properties of strings, and the break
/// properties of <see cref="UnicodeBreaks"/>. Loaded at first use.
/// </summary>
sealed class UnicodeTables
{
    static UnicodeTables instance;

    public static UnicodeTables Instance => instance ??= Load();

    public readonly string Version;

    /// <summary>Non-u Canonicalize (ECMA-262 §22.2.2.7.3) where it is not the identity, over code units.</summary>
    readonly Dictionary<int, int> canonicalize = [];
    /// <summary>Simple case folding (CaseFolding.txt C and S) where it is not the identity.</summary>
    readonly Dictionary<int, int> folding = [];
    readonly CaseClasses nonUnicodeClasses, unicodeClasses;
    readonly CodePointSet[] sets;
    readonly Dictionary<string, int> names = new(StringComparer.Ordinal);
    readonly Dictionary<string, int[][]> stringProperties = new(StringComparer.Ordinal);
    readonly Dictionary<string, BreakProperty> breakProperties = new(StringComparer.Ordinal);

    UnicodeTables(BinaryReader r)
    {
        if (r.ReadString() != "JSUCD2")
            throw new InvalidDataException("unicode-tables.bin: unknown format");
        Version = r.ReadString();
        ReadPairs(r, canonicalize);
        ReadPairs(r, folding);
        sets = new CodePointSet[r.Read7BitEncodedInt()];
        for (int i = 0; i < sets.Length; i++)
        {
            r.ReadString();
            var ranges = new (int, int)[r.Read7BitEncodedInt()];
            int previous = 0;
            for (int k = 0; k < ranges.Length; k++)
            {
                int lo = previous + r.Read7BitEncodedInt();
                previous = lo + r.Read7BitEncodedInt();
                ranges[k] = (lo, previous);
            }
            sets[i] = CodePointSet.FromRanges(ranges);
        }
        for (int n = r.Read7BitEncodedInt(); n > 0; n--)
        {
            string name = r.ReadString();
            names[name] = r.Read7BitEncodedInt();
        }
        for (int n = r.Read7BitEncodedInt(); n > 0; n--)
        {
            string name = r.ReadString();
            var list = new int[r.Read7BitEncodedInt()][];
            for (int k = 0; k < list.Length; k++)
            {
                list[k] = new int[r.Read7BitEncodedInt()];
                for (int c = 0; c < list[k].Length; c++)
                    list[k][c] = r.Read7BitEncodedInt();
            }
            stringProperties[name] = list;
        }
        for (int n = r.Read7BitEncodedInt(); n > 0; n--)
        {
            string name = r.ReadString();
            var values = new string[r.Read7BitEncodedInt()];
            for (int k = 0; k < values.Length; k++)
                values[k] = r.ReadString();
            breakProperties[name] = BreakProperty.Read(r, values);
        }
        nonUnicodeClasses = new CaseClasses(canonicalize, 0xFFFF);
        unicodeClasses = new CaseClasses(folding, CodePointSet.MaxCodePoint);
    }

    static UnicodeTables Load()
    {
        using var stream = typeof(UnicodeTables).Assembly.GetManifestResourceStream("unicode-tables.bin")
            ?? throw new InvalidOperationException("unicode-tables.bin is not embedded (the UnicodeTables target)");
        using var reader = new BinaryReader(stream, Encoding.UTF8);
        return new UnicodeTables(reader);
    }

    static void ReadPairs(BinaryReader r, Dictionary<int, int> into)
    {
        for (int n = r.Read7BitEncodedInt(); n > 0; n--)
        {
            int from = r.Read7BitEncodedInt();
            into[from] = r.Read7BitEncodedInt();
        }
    }

    /// <summary>Canonicalize (§22.2.2.7.3): simple case folding with full Unicode matching, else the non-u mapping.</summary>
    public int Canonicalize(int c, bool unicode) =>
        (unicode ? folding : canonicalize).TryGetValue(c, out int to) ? to : c;

    public CaseClasses Classes(bool unicode) => unicode ? unicodeClasses : nonUnicodeClasses;

    /// <summary>A property's set by a key of ucd-tables.cs: <c>gc:NAME</c>, <c>sc:NAME</c>, <c>scx:NAME</c>,
    /// <c>bin:NAME</c>, by any alias ECMA-262 allows.</summary>
    public CodePointSet Property(string key) => names.TryGetValue(key, out int i) ? sets[i] : null;

    /// <summary>A property of strings (<c>v</c> mode): its sequences of code points, single code points included.</summary>
    public int[][] StringProperty(string name) => stringProperties.GetValueOrDefault(name);

    /// <summary>An enumerated break property (<c>Word_Break</c>, <c>Sentence_Break</c>) by name.</summary>
    public BreakProperty Breaks(string name) => breakProperties[name];

    public bool IsIdStart(int c) => c is '$' or '_' || Property("bin:ID_Start").Contains(c);

    public bool IsIdContinue(int c) => c is '$' or 0x200C or 0x200D || Property("bin:ID_Continue").Contains(c);
}

/// <summary>An enumerated property over every code point: sorted, disjoint ranges with a value index each, 0 elsewhere.</summary>
sealed class BreakProperty
{
    public string[] Values { get; private init; }
    int[] starts, ends;
    byte[] values;
    readonly byte[] latin1 = new byte[256];

    public static BreakProperty Read(BinaryReader r, string[] names)
    {
        int count = r.Read7BitEncodedInt();
        var p = new BreakProperty { Values = names, starts = new int[count], ends = new int[count], values = new byte[count] };
        int previous = 0;
        for (int i = 0; i < count; i++)
        {
            p.starts[i] = previous + r.Read7BitEncodedInt();
            p.ends[i] = previous = p.starts[i] + r.Read7BitEncodedInt();
            p.values[i] = checked((byte)r.Read7BitEncodedInt());
        }
        for (int c = 0; c < 256; c++)
            p.latin1[c] = p.Search(c);
        return p;
    }

    public byte Of(int c) => (uint)c < 256 ? latin1[c] : Search(c);

    byte Search(int c)
    {
        int i = Array.BinarySearch(starts, c);
        if (i < 0)
            i = ~i - 1;
        return i >= 0 && c <= ends[i] ? values[i] : (byte)0;
    }
}

/// <summary>The case classes of one Canonicalize: sets of characters with the same canonical value, two or more
/// members each.</summary>
sealed class CaseClasses
{
    readonly int[][] classes;
    readonly Dictionary<int, int[]> classOf = [];
    readonly int max;

    public CaseClasses(Dictionary<int, int> canonical, int max)
    {
        this.max = max;
        var byValue = new Dictionary<int, List<int>>();
        foreach (var (from, to) in canonical)
        {
            if (!byValue.TryGetValue(to, out var list))
                byValue[to] = list = [to];
            list.Add(from);
        }
        classes = [.. byValue.Values.Select(l => l.Distinct().Order().ToArray()).Where(c => c.Length > 1)];
        foreach (var c in classes)
            foreach (int member in c)
                classOf[member] = c;
        Members = CodePointSet.FromRanges(classOf.Keys.Select(c => (c, c)));
    }

    /// <summary>Every character with another of the same canonical value.</summary>
    public CodePointSet Members { get; }

    /// <summary>The class of <paramref name="c"/>, or null when it is alone.</summary>
    public int[] ClassOf(int c) => classOf.GetValueOrDefault(c);

    /// <summary>The set with every member of each class it meets: what a case-insensitive matcher matches.</summary>
    public CodePointSet Closure(CodePointSet set)
    {
        var meets = set.Intersect(Members);
        if (meets.IsEmpty)
            return set;
        var extra = new List<(int, int)>();
        foreach (var (lo, hi) in meets.Ranges)
            for (int c = lo; c <= hi; c++)
                foreach (int m in classOf[c])
                    if (m <= max)
                        extra.Add((m, m));
        return set.Union(CodePointSet.FromRanges(extra));
    }
}
