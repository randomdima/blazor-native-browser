using Acornima;
using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// A plain function (<c>function</c> declaration or expression) whose body the pre-parse skipped (Browser-Plan §4.1, step
/// 1): its source range, the lazy functions directly inside its body, and every identifier its text contains, a
/// superset of the names it uses from enclosing functions (those names are compiled as captured).
/// </summary>
sealed class LazyFunction
{
    public int Start;
    /// <summary>The body's <c>{</c> and <c>}</c>.</summary>
    public int BodyOpen, BodyClose;
    public readonly List<LazyFunction> Children = [];
    /// <summary>The scan's identifiers, and the range of them its text holds (its children's included).</summary>
    internal LazyNames Record;
    internal int NamesStart, NamesEnd;

    /// <summary>The thread's marks of the names a <see cref="VisitNames"/> met, by the visit's number: nothing to clear
    /// between visits, which tens of thousands of skipped functions in a bundle's chunks make.</summary>
    [ThreadStatic] static Dictionary<string, int> seenAt, assignedAt;
    [ThreadStatic] static int visits;

    /// <summary>
    /// Every identifier its text holds, once each in source order (from the scan's record, when its parent is analysed),
    /// with whether one of its tokens may be assigned (before an assignment operator, beside <c>++</c>/<c>--</c>, before
    /// <c>in</c>/<c>of</c>): a function declaration named so is not called directly.
    /// </summary>
    /// <remarks>A hash set built per function and kept with it, grown from empty, was a third of the page's thread's array
    /// copies in YouTube's load, and one set cleared per function the next largest cost there (Youtube-Plan YT18).</remarks>
    public void VisitNames(Action<string, bool> visit)
    {
        if (seenAt is null || seenAt.Count > MaxMarkedNames || visits == int.MaxValue)
            (seenAt, assignedAt, visits) = (new(StringComparer.Ordinal), new(StringComparer.Ordinal), 0);
        int number = ++visits;
        for (int i = NamesStart; i < NamesEnd; i++)
            if (Record.IsAssigned(i))
                assignedAt[Record.Name(i)] = number;
        for (int i = NamesStart; i < NamesEnd; i++)
        {
            string name = Record.Name(i);
            ref int seen = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(seenAt, name, out _);
            if (seen == number)
                continue;
            seen = number;
            visit(name, assignedAt.TryGetValue(name, out int assigned) && assigned == number);
        }
    }

    /// <summary>Distinct names the marks keep before they start again (a thread analyses page after page).</summary>
    const int MaxMarkedNames = 1 << 18;

    /// <summary>Its body holds <c>import.meta</c>, or a lazy child's does: parsed alone (an expression, a script's
    /// goal) it would not parse, so in a module it is not skipped.</summary>
    public bool UsesImportMeta;

    public int End => BodyClose + 1;
    public override string ToString() => $"lazy [{Start}, {End})";
}

/// <summary>
/// The identifiers a scan met inside functions, in source order, each marked when its token may be assigned: a function's
/// are a range of them, so no function's set is built until its parent is analysed.
/// </summary>
/// <remarks>Each function's set was a hash set merged into its parent's at its end, every identifier added once per
/// enclosing function: about half of the scan of YouTube's 9.6 MB app script, whose functions all sit in one wrapper
/// (Youtube-Plan YT18). A record lives as long as any function it covers is not parsed, which for a bundle is the page's
/// life, so the scan's lists are compacted at its end into an index per entry and a bit per mark (Memory-Plan ME2:
/// YouTube's 20 MiB became about 7).</remarks>
sealed class LazyNames
{
    List<string> scanned = [];
    List<bool> marks = [];
    /// <summary>After <see cref="Compact"/>: each entry's index in <see cref="distinct"/>, and its mark as a bit.</summary>
    int[] entries;
    string[] distinct;
    ulong[] assigned;

    /// <summary>Entries so far, while the scan adds them.</summary>
    public int Count => scanned.Count;

    public void Add(string name, bool assigned)
    {
        scanned.Add(name);
        marks.Add(assigned);
    }

    /// <summary>Marks the entry at <paramref name="i"/> assigned, while the scan adds them.</summary>
    public void MarkAssigned(int i) => marks[i] = true;

    public string Name(int i) => distinct[entries[i]];

    public bool IsAssigned(int i) => (assigned[i >> 6] & 1UL << i) != 0;

    /// <summary>Ends the scan: the lists become the compact form the analyses read.</summary>
    /// <remarks>The tokenizer gives one string per distinct identifier text, so they are told apart by reference.</remarks>
    public void Compact()
    {
        entries = new int[scanned.Count];
        assigned = new ulong[(scanned.Count + 63) >> 6];
        var ids = new Dictionary<string, int>(ReferenceEqualityComparer.Instance);
        var names = new List<string>();
        for (int i = 0; i < scanned.Count; i++)
        {
            ref int id = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(ids, scanned[i], out bool exists);
            if (!exists)
            {
                id = names.Count;
                names.Add(scanned[i]);
            }
            entries[i] = id;
            if (marks[i])
                assigned[i >> 6] |= 1UL << i;
        }
        distinct = [.. names];
        scanned = null;
        marks = null;
    }
}

/// <summary>Source with the bodies of some lazy functions cut out, and the map back to the original positions.</summary>
sealed class Skeleton
{
    /// <summary>What the parse reads; null once parsed (<see cref="Parsed"/>), as positions need only the cuts.</summary>
    public string Text;
    /// <summary>Original position of skeleton position 0.</summary>
    public int Origin;
    /// <summary>Skeleton positions at which text was removed, ascending, and how much.</summary>
    public readonly List<(int At, int Length)> Cuts = [];
    /// <summary>The lazy function whose body starts (its <c>{</c>) at a skeleton position.</summary>
    public readonly Dictionary<int, LazyFunction> ByBodyOpen = [];

    /// <summary>The text cut at or before each of <see cref="Cuts"/>, summed: a bundle's skeleton has thousands of cuts,
    /// and every call site's position is mapped (ErrorStacks).</summary>
    int[] cutBefore;

    public int ToOriginal(int position)
    {
        if (cutBefore?.Length != Cuts.Count)
        {
            cutBefore = new int[Cuts.Count];
            for (int i = 0, sum = 0; i < cutBefore.Length; i++)
                cutBefore[i] = sum += Cuts[i].Length;
        }
        int lo = 0, hi = Cuts.Count - 1, last = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (Cuts[mid].At <= position)
            {
                last = mid;
                lo = mid + 1;
            }
            else
                hi = mid - 1;
        }
        return position + (last < 0 ? 0 : cutBefore[last]) + Origin;
    }

    /// <summary>After its parse and analysis: lets go of the text and of the lazy functions by position, which only they
    /// read (Memory-Plan ME2: YouTube's skeletons were 18 MiB).</summary>
    public void Parsed()
    {
        Text = null;
        ByBodyOpen.Clear();
        ByBodyOpen.TrimExcess();
    }

    public LazyFunction LazyOf(IFunction f) => f.Body is BlockStatement body && ByBodyOpen.TryGetValue(body.Start, out var lazy) ? lazy : null;
}

/// <summary>
/// The lazy pre-parse: Acornima's tokenizer over the whole source (no tree), finding the plain functions whose bodies can
/// be skipped. A function is skipped only where the tokens cannot be a method named <c>function</c>; functions inside a
/// parameter list stay with their function. The skeleton of a region (the script, or one function at its first call)
/// is its text with its lazy children's bodies cut, parsed by Acornima as usual.
/// </summary>
/// <remarks>Early errors inside a skipped body are reported when the function is first called, not when the script is
/// loaded (Tech-Debt J1).</remarks>
static class PreParser
{
#pragma warning disable CS0618 // Skip: patterns are JS5's (Browser-Plan §3.6), not Acornima's .NET conversion
    static readonly TokenizerOptions Options = new()
    {
        EcmaVersion = EcmaVersion.Latest,
        RegExpParseMode = RegExpParseMode.Skip,
        Tolerant = true,
    };
#pragma warning restore CS0618

    enum Header { None, AfterFunction, AfterStar, AfterName, InParameters, AfterParameters }

    /// <summary>The top-level lazy functions of <paramref name="source"/>, each with its lazy children; empty if the
    /// tokens do not balance (the parse then reports the error).</summary>
    public static List<LazyFunction> Scan(string source)
    {
        var top = new List<LazyFunction>();
        var tokenizer = new Tokenizer(source, Options);
        var context = new TokenizerContext(false, false, false);
        // Per open brace: the lazy function whose body it opens, or null.
        var braces = new Stack<LazyFunction>();
        var open = new Stack<LazyFunction>();
        var state = Header.None;
        LazyFunction candidate = null;
        int parameterDepth = 0;
        var record = new LazyNames();
        // The record's entry of the token before, when it was an identifier recorded.
        int prevRecorded = -1;
        string prev = null;
        bool prevIsName = false, prevIsUpdate = false, ambiguous = false;
        int prevStart = 0, prevEnd = 0;
        while (true)
        {
            Token t;
            try
            {
                t = tokenizer.GetToken(context);
            }
            catch (ParseErrorException)
            {
                return [];
            }
            if (t.Kind == TokenKind.EOF)
                break;
            string punct = t.Kind == TokenKind.Punctuator ? (string)t.Value : null;
            bool isName = t.Kind is TokenKind.Identifier or TokenKind.Keyword;
            var owner = candidate ?? (open.Count > 0 ? open.Peek() : null);
            // A private name a skipped body uses is captured from its class like any name (the class scope declares `#m`).
            // (Acornima gives `#m` as an identifier token starting at its `#`.)
            if (prevRecorded >= 0 && (punct is not null && IsAssignment(punct) || t.Kind is TokenKind.Keyword or TokenKind.Identifier && (string)t.Value is "in" or "of"))
                record.MarkAssigned(prevRecorded);
            prevRecorded = -1;
            if (t.Kind == TokenKind.Identifier && owner is not null)
            {
                if (source[t.Start] == '#')
                    record.Add("#" + (string)t.Value, false);
                record.Add((string)t.Value, prevIsUpdate);
                prevRecorded = record.Count - 1;
            }
            if (punct == "." && prev == "import" && open.Count > 0)
                open.Peek().UsesImportMeta = true;
            prevIsUpdate = punct is "++" or "--";

            switch (state)
            {
                case Header.AfterFunction when punct == "*":
                    state = Header.AfterStar;
                    goto Next;
                case Header.AfterFunction or Header.AfterStar when isName:
                    state = Header.AfterName;
                    goto Next;
                case Header.AfterFunction or Header.AfterStar when punct == "(" && ambiguous:
                    // `function (` after these tokens may be a method named `function`: left to the parse.
                    candidate = null;
                    state = Header.None;
                    break;
                case Header.AfterFunction or Header.AfterStar or Header.AfterName when punct == "(":
                    state = Header.InParameters;
                    parameterDepth = 1;
                    goto Next;
                case Header.InParameters:
                    if (punct is "(")
                        parameterDepth++;
                    else if (punct is ")" && --parameterDepth == 0)
                    {
                        state = Header.AfterParameters;
                        goto Next;
                    }
                    break;
                case Header.AfterParameters when punct == "{":
                    candidate.BodyOpen = t.Start;
                    braces.Push(candidate);
                    if (open.Count > 0)
                        open.Peek().Children.Add(candidate);
                    else
                        top.Add(candidate);
                    open.Push(candidate);
                    candidate = null;
                    state = Header.None;
                    goto Next;
                case not Header.None:
                    // Not a plain function after all: its tokens are the enclosing function's (within its range).
                    candidate = null;
                    state = Header.None;
                    break;
            }

            if (state == Header.None && t.Kind == TokenKind.Keyword && (string)t.Value == "function" && prev is not ("." or "?."))
            {
                ambiguous = prevIsName ? prev is "static" or "get" or "set" or "async" : prev is "{" or "," or "}" or ";";
                // `async function` starts at `async` (no line break between them), so the re-parse sees an async function.
                bool isAsync = prev == "async" && prevIsName && source.AsSpan(prevEnd, t.Start - prevEnd).IndexOfAny('\n', '\r') < 0;
                candidate = new LazyFunction { Start = isAsync ? prevStart : t.Start, Record = record, NamesStart = record.Count };
                state = Header.AfterFunction;
                goto Next;
            }
            if (punct is "{" or "${")
                braces.Push(null);
            else if (punct == "}" && braces.Count > 0 && braces.Pop() is { } closed)
            {
                closed.BodyClose = t.Start;
                closed.NamesEnd = record.Count;
                open.Pop();
                if (open.Count > 0)
                    open.Peek().UsesImportMeta |= closed.UsesImportMeta;
            }
        Next:
            prev = punct ?? t.Value as string;
            prevIsName = isName;
            prevStart = t.Start;
            prevEnd = t.End;
        }
        record.Compact();
        return open.Count == 0 && braces.Count == 0 ? top : [];
    }

    /// <summary>For a module: <paramref name="lazy"/> without the functions that use <c>import.meta</c>, their own lazy
    /// children skipped in their place.</summary>
    public static List<LazyFunction> ForModule(List<LazyFunction> lazy)
    {
        if (!lazy.Exists(f => f.UsesImportMeta))
            return lazy;
        var kept = new List<LazyFunction>();
        foreach (var f in lazy)
        {
            if (f.UsesImportMeta)
                kept.AddRange(ForModule(f.Children));
            else
                kept.Add(f);
        }
        return kept;
    }

    /// <summary>Whether the body opening at <paramref name="bodyOpen"/> starts with a directive prologue holding
    /// <c>"use strict"</c> (a string literal statement, before any other statement; escapes make it no directive).</summary>
    public static bool HasUseStrict(string source, int bodyOpen)
    {
        int i = SkipTrivia(source, bodyOpen + 1);
        while (i < source.Length && source[i] is '"' or '\'')
        {
            char quote = source[i];
            int end = i + 1;
            while (end < source.Length && source[end] != quote && source[end] != '\\' && source[end] != '\n')
                end++;
            if (end >= source.Length || source[end] != quote)
                return false;
            bool strict = source.AsSpan(i + 1, end - i - 1) is "use strict";
            int next = SkipTrivia(source, end + 1);
            bool lineBreak = source.AsSpan(end + 1, next - end - 1).IndexOfAny('\n', '\r') >= 0;
            if (next < source.Length && source[next] == ';')
                next = SkipTrivia(source, next + 1);
            else if (!lineBreak && (next >= source.Length || source[next] != '}'))
                return false;
            if (strict)
                return true;
            i = next;
        }
        return false;
    }

    static int SkipTrivia(string source, int i)
    {
        while (i < source.Length)
        {
            if (char.IsWhiteSpace(source[i]))
                i++;
            else if (source[i] == '/' && i + 1 < source.Length && source[i + 1] == '/')
                while (i < source.Length && source[i] != '\n')
                    i++;
            else if (source[i] == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                int close = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = close < 0 ? source.Length : close + 2;
            }
            else
                break;
        }
        return i;
    }

    static bool IsAssignment(string punct) => punct is "=" or "+=" or "-=" or "*=" or "/=" or "%=" or "**=" or "<<=" or ">>=" or ">>>="
        or "&=" or "|=" or "^=" or "&&=" or "||=" or "??=" or "++" or "--";

    /// <summary>The text of [<paramref name="start"/>, <paramref name="end"/>) with the bodies of <paramref name="lazy"/> cut to <c>{}</c>.</summary>
    public static Skeleton Build(string source, int start, int end, List<LazyFunction> lazy)
    {
        var skeleton = new Skeleton { Origin = start };
        if (lazy.Count == 0)
        {
            skeleton.Text = start == 0 && end == source.Length ? source : source[start..end];
            return skeleton;
        }
        var sb = new System.Text.StringBuilder(end - start);
        int at = start;
        foreach (var f in lazy)
        {
            sb.Append(source, at, f.BodyOpen + 1 - at);
            skeleton.ByBodyOpen[sb.Length - 1] = f;
            skeleton.Cuts.Add((sb.Length, f.BodyClose - f.BodyOpen - 1));
            at = f.BodyClose;
        }
        sb.Append(source, at, end - at);
        skeleton.Text = sb.ToString();
        return skeleton;
    }
}
