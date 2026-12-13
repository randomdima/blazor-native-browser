using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace BlazorNative.Browser.JavaScript.RegularExpressions;

/// <summary>
/// A pattern with its flags, parsed and translated to .NET <see cref="Regex"/>: the matcher of RegExp objects
/// (ECMA-262 §22.2.2's [[RegExpMatcher]]). Immutable and shared: every RegExp with the same source and flags, in any
/// realm or thread, uses one (<see cref="For"/>).
/// </summary>
/// <remarks>
/// Interpreted first, compiled when hot (Browser-Plan §3.6): a regex starts on .NET's interpreter and gets
/// <see cref="RegexOptions.Compiled"/> (IL through <c>DynamicMethod</c>) after <see cref="CompileAfter"/> matches or on a
/// long input. Where the runtime cannot compile (os.net until its §4.3 item 2), .NET interprets with the same results.
/// </remarks>
public sealed class RegExpProgram
{
    /// <summary>Matches on the interpreter before a regex is compiled; 0 compiles at first use, a negative value never.</summary>
    public static int CompileAfter = 64;

    /// <summary>Input length from which a match compiles at once: a long input repays the compile in one match.</summary>
    public static int CompileForLength = 1 << 15;

    const int CacheLimit = 8192;
    static readonly ConcurrentDictionary<(string, string), RegExpProgram> cache = new();

    public readonly string Source;
    public readonly string FlagsText;
    public readonly RegExpFlags Flags;
    public readonly int GroupCount;
    /// <summary>Each group's name by number (index 0 unused), null for an unnamed one.</summary>
    public readonly string[] GroupNames;
    public readonly bool HasNamedGroups;
    readonly ParsedPattern pattern;
    /// <summary>The translations, by <see cref="Variant"/>: sticky or not, backreferences under <c>i</c> exact or not.</summary>
    readonly Translation[] translations = new Translation[4];
    /// <summary>Characters on which .NET's case-insensitive backreference may differ from JavaScript's; null when the
    /// translation is exact for every input.</summary>
    readonly SearchValues<char> caseGuard;
    readonly bool fullUnicode;
    readonly LiteralPrefilter prefilter;

    RegExpProgram(string source, string flags)
    {
        Source = source;
        FlagsText = flags;
        Flags = RegExpFlagsParser.Parse(flags);
        pattern = PatternParser.Parse(source, Flags);
        GroupCount = pattern.GroupCount;
        GroupNames = pattern.GroupNames;
        HasNamedGroups = GroupNames.Any(n => n is not null);
        fullUnicode = (Flags & (RegExpFlags.Unicode | RegExpFlags.UnicodeSets)) != 0;
        if (pattern.IgnoreCaseBackreference && !pattern.IgnoreCaseVaries)
            caseGuard = CaseGuard.For(fullUnicode);
        prefilter = LiteralPrefilter.For(pattern, fullUnicode);
    }

    /// <summary>The program of <paramref name="source"/> with <paramref name="flags"/>, shared; a
    /// <see cref="RegExpSyntaxException"/> for an invalid one.</summary>
    public static RegExpProgram For(string source, string flags)
    {
        if (cache.TryGetValue((source, flags), out var program))
            return program;
        program = new RegExpProgram(source, flags);
        if (cache.Count >= CacheLimit)
            cache.Clear();
        cache.TryAdd((source, flags), program);
        return program;
    }

    /// <summary>The .NET pattern a match uses (for tests and diagnostics).</summary>
    public string NetPattern(bool sticky = false) => Get(sticky, exact: false).Pattern;

    /// <summary>
    /// The match at or after <paramref name="start"/> (at it, when <paramref name="sticky"/>): each group's start and end
    /// index, -1 for a group that did not participate; null when nothing matches. Lookbehinds see the input before
    /// <paramref name="start"/>.
    /// </summary>
    public int[] Exec(string input, int start, bool sticky)
    {
        string subject = input;
        bool exact = false;
        if (caseGuard is not null && CaseGuard.Trips(input, caseGuard))
        {
            subject = CaseGuard.Canonical(input, fullUnicode);
            exact = true;
        }
        if (prefilter is not null && !sticky && (start = prefilter.Skip(subject, start)) < 0)
            return null;
        var regex = Get(sticky, exact).Regex(input.Length - start);
        if (GroupCount == 0)
        {
            // No Match object: a ValueMatch is all a pattern without groups needs.
            foreach (var m in regex.EnumerateMatches(subject, start))
                return [m.Index, m.Index + m.Length];
            return null;
        }
        var match = regex.Match(subject, start);
        if (!match.Success)
            return null;
        var captures = new int[2 * (GroupCount + 1)];
        captures[0] = match.Index;
        captures[1] = match.Index + match.Length;
        var groups = match.Groups;
        for (int i = 1; i <= GroupCount; i++)
        {
            var g = groups[i];
            captures[2 * i] = g.Success ? g.Index : -1;
            captures[2 * i + 1] = g.Success ? g.Index + g.Length : -1;
        }
        return captures;
    }

    /// <summary>Whether anything matches at or after <paramref name="start"/>: <see cref="Exec"/> without the captures.</summary>
    public bool IsMatch(string input, int start, bool sticky)
    {
        bool exact = caseGuard is not null && CaseGuard.Trips(input, caseGuard);
        string subject = exact ? CaseGuard.Canonical(input, fullUnicode) : input;
        if (prefilter is not null && !sticky && (start = prefilter.Skip(subject, start)) < 0)
            return false;
        return Get(sticky, exact).Regex(input.Length - start).IsMatch(subject.AsSpan(), start);
    }

    Translation Get(bool sticky, bool exact)
    {
        int variant = (sticky ? 1 : 0) | (exact ? 2 : 0);
        return translations[variant] ??= new Translation(NetPatternEmitter.Emit(pattern, sticky, exact));
    }

    /// <summary>One .NET pattern, interpreted until hot, then compiled.</summary>
    sealed class Translation(string pattern)
    {
        public readonly string Pattern = pattern;
        Regex interpreted, compiled;
        int uses;

        public Regex Regex(int inputLength)
        {
            if (compiled is not null)
                return compiled;
            if (CompileAfter >= 0 && (++uses > CompileAfter || inputLength >= CompileForLength))
                return compiled = new Regex(Pattern, RegexOptions.CultureInvariant | RegexOptions.Compiled, System.Text.RegularExpressions.Regex.InfiniteMatchTimeout);
            return interpreted ??= new Regex(Pattern, RegexOptions.CultureInvariant, System.Text.RegularExpressions.Regex.InfiniteMatchTimeout);
        }
    }
}

/// <summary>
/// Exact case-insensitive backreferences. .NET compares <c>(?i:\N)</c> with its own case table, which differs from
/// Canonicalize (§22.2.2.7.3) on some non-ASCII characters and on astral ones. An input holding any of them is matched
/// in a copy whose characters are replaced by their case class's representative, with backreferences compared exactly:
/// every set of the pattern is closed under case, so it matches the copy where it matches the input, and the
/// representatives keep each character's length, so the indexes are the input's.
/// </summary>
static class CaseGuard
{
    static SearchValues<char> nonUnicode, unicode;
    [ThreadStatic] static string lastInput, lastCanonical;
    [ThreadStatic] static bool lastUnicode;
    [ThreadStatic] static string checkedInput;
    [ThreadStatic] static SearchValues<char> checkedGuard;
    [ThreadStatic] static bool checkedResult;

    public static SearchValues<char> For(bool fullUnicode) => fullUnicode ? unicode ??= Build(true) : nonUnicode ??= Build(false);

    /// <summary>Non-ASCII characters in a case class of the mode, or with a .NET case mapping; under full Unicode the
    /// surrogates too (astral case pairs).</summary>
    static SearchValues<char> Build(bool fullUnicode)
    {
        var classes = UnicodeTables.Instance.Classes(fullUnicode);
        var chars = new List<char>();
        for (int c = 0x80; c <= 0xFFFF; c++)
        {
            bool surrogate = c is >= 0xD800 and <= 0xDFFF;
            if (surrogate ? fullUnicode : classes.ClassOf(c) is not null || char.ToUpperInvariant((char)c) != c || char.ToLowerInvariant((char)c) != c)
                chars.Add((char)c);
        }
        return SearchValues.Create(chars.ToArray());
    }

    /// <summary>Whether the input holds a guarded character; remembered for the last input, as a global regex's loop
    /// asks again for every match.</summary>
    public static bool Trips(string input, SearchValues<char> guard)
    {
        if (!ReferenceEquals(input, checkedInput) || guard != checkedGuard)
        {
            checkedResult = input.AsSpan().ContainsAny(guard);
            checkedInput = input;
            checkedGuard = guard;
        }
        return checkedResult;
    }

    public static string Canonical(string input, bool fullUnicode)
    {
        if (ReferenceEquals(input, lastInput) && lastUnicode == fullUnicode)
            return lastCanonical;
        var classes = UnicodeTables.Instance.Classes(fullUnicode);
        var sb = new StringBuilder(input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            int c = input[i];
            int width = 1;
            if (fullUnicode && char.IsHighSurrogate(input[i]) && i + 1 < input.Length && char.IsLowSurrogate(input[i + 1]))
            {
                c = char.ConvertToUtf32(input[i], input[i + 1]);
                width = 2;
            }
            int representative = classes.ClassOf(c)?[0] ?? c;
            if ((representative > 0xFFFF ? 2 : 1) != width)
                representative = c;
            if (representative > 0xFFFF)
                sb.Append(char.ConvertFromUtf32(representative));
            else
                sb.Append((char)representative);
            i += width - 1;
        }
        lastInput = input;
        lastUnicode = fullUnicode;
        return lastCanonical = sb.ToString();
    }
}
