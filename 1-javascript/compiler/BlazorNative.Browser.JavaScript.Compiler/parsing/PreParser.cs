using Acornima;
using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>What a skipped function's text is, for its parse alone.</summary>
enum LazyKind : byte
{
    /// <summary>A <c>function</c> declaration or expression, from <c>function</c> (or <c>async</c>).</summary>
    Function,
    /// <summary>An arrow with a block body, from its parameters (or <c>async</c>).</summary>
    Arrow,
    /// <summary>A method, getter or setter of an object literal or class, from its modifiers and name (not <c>static</c>).</summary>
    Method,
}

/// <summary>
/// A function whose body the pre-parse skipped (Browser-Plan §4.1, step 1): its source range, the lazy functions
/// directly inside its body, and every identifier its text contains (with <c>this</c>, <c>super</c> and
/// <c>new.target</c>, which an arrow takes from its enclosing function), a superset of the names it uses from enclosing
/// functions (those names are compiled as captured).
/// </summary>
sealed class LazyFunction
{
    public LazyKind Kind;
    /// <summary>A method of a class body (set by the analysis of its class): parsed alone inside a class, for its
    /// private names.</summary>
    public bool InClass;
    public int Start;
    /// <summary>The body's <c>{</c> and <c>}</c>.</summary>
    public int BodyOpen, BodyClose;
    public OnDemandList<LazyFunction> Children;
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
    public OnDemandList<(int At, int Length)> Cuts;
    /// <summary>The lazy function whose body starts (its <c>{</c>) at a skeleton position; null for none, and once parsed.</summary>
    public Dictionary<int, LazyFunction> ByBodyOpen;

    /// <summary>The text cut at or before each of <see cref="Cuts"/>, summed: a bundle's skeleton has thousands of cuts,
    /// and every call site's position is mapped (ErrorStacks).</summary>
    int[] cutBefore;

    public int ToOriginal(int position)
    {
        if (Cuts.Count == 0)
            return position + Origin;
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
        ByBodyOpen = null;
    }

    public LazyFunction LazyOf(IFunction f) => f.Body is BlockStatement body ? ByBodyOpen?.GetValueOrDefault(body.Start) : null;
}

/// <summary>
/// The lazy pre-parse: Acornima's tokenizer over the whole source (no tree), finding the functions whose bodies can be
/// skipped (<see cref="Scan"/>: plain functions, arrows with block bodies, methods). The skeleton of a region (the
/// script, or one function at its first call) is its text with its lazy children's bodies cut, parsed by Acornima as
/// usual; a method's is parsed inside an object literal or class of its own.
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

    /// <summary>A token as the scan keeps the last few: its kind, its punctuator or name, its range, and the record's
    /// count before it.</summary>
    readonly record struct Seen(TokenKind Kind, string Text, int Start, int End, int Record)
    {
        public bool Is(string punct) => Kind == TokenKind.Punctuator && Text == punct;
        public bool IsName(string name) => Kind == TokenKind.Identifier && Text == name;
    }

    /// <summary>An open parenthesis: where an arrow whose parameters it holds starts (at an <c>async</c> before it), and
    /// where a method whose parameters it holds starts (-1 when the tokens before it cannot head a method).</summary>
    readonly record struct Paren(int ArrowStart, int ArrowRecord, int MethodStart, int MethodRecord);

    /// <summary>Statement keywords followed by a parenthesis and a block: <c>if (x) {</c> is no method.</summary>
    static bool HeadsStatement(string keyword) => keyword is "if" or "for" or "while" or "switch" or "catch" or "with" or "function";

    /// <summary>
    /// The top-level lazy functions of <paramref name="source"/>, each with its lazy children; empty if the tokens do not
    /// balance (the parse then reports the error). Skipped are block bodies of plain functions, of arrows (<c>=&gt; {</c>,
    /// from their parameters on) and of methods, getters and setters (Memory-Plan ME7): a method is a name, after
    /// <c>{</c>, <c>,</c>, <c>;</c>, <c>}</c> or <c>static</c> and its modifiers, then its parameters and <c>{</c> on
    /// the same line, which in a valid script nothing but a method is, a statement's head (<see cref="HeadsStatement"/>)
    /// apart. Functions inside a plain function's parameter list stay with it; an arrow's or method's parameters are
    /// only known as such at their end, so functions in them are skipped as their enclosing function's children and
    /// parsed whole with them later.
    /// </summary>
    public static List<LazyFunction> Scan(string source)
    {
        var top = new List<LazyFunction>();
        var tokenizer = new Tokenizer(source, Options);
        var context = new TokenizerContext(false, false, false);
        // Per open brace: the lazy function whose body it opens, or null.
        var braces = new Stack<LazyFunction>();
        var open = new Stack<LazyFunction>();
        var parens = new Stack<Paren>();
        Paren closedParen = default;
        var state = Header.None;
        LazyFunction candidate = null;
        int parameterDepth = 0;
        var record = new LazyNames();
        // The record's entry of the token before, when it was an identifier recorded.
        int prevRecorded = -1;
        // The last four tokens, the latest at `count - 1`.
        var ring = new Seen[4];
        int count = 4;
        bool prevIsUpdate = false, ambiguous = false;
        // An arrow's parameters followed by `=>`, waiting for its body's `{`.
        int arrowStart = -1, arrowRecord = 0;
        // Arrow bodies open: inside one, `this` and `super` are recorded.
        int openArrows = 0;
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
            ref readonly Seen prev = ref ring[(count - 1) & 3], prev2 = ref ring[(count - 2) & 3], prev3 = ref ring[(count - 3) & 3], prev4 = ref ring[count & 3];
            string punct = t.Kind == TokenKind.Punctuator ? (string)t.Value : null;
            bool isName = t.Kind is TokenKind.Identifier or TokenKind.Keyword;
            var seen = new Seen(t.Kind, punct ?? (isName ? (string)t.Value : null), t.Start, t.End, record.Count);
            if (prevRecorded >= 0 && (punct is not null && IsAssignment(punct) || isName && seen.Text is "in" or "of"))
                record.MarkAssigned(prevRecorded);
            prevRecorded = -1;
            if (t.Kind == TokenKind.Identifier)
            {
                // A private name a skipped body uses is captured from its class like any name (the class scope declares
                // `#m`). (Acornima gives `#m` as an identifier token starting at its `#`.)
                if (source[t.Start] == '#')
                    record.Add("#" + seen.Text, false);
                record.Add(seen.Text, prevIsUpdate);
                prevRecorded = record.Count - 1;
                if (seen.Text == "target" && prev.Is(".") && prev2.Kind == TokenKind.Keyword && prev2.Text == "new")
                    record.Add("new.target", false);
            }
            else if (openArrows > 0 && t.Kind == TokenKind.Keyword && seen.Text is "this" or "super")
                // What an arrow takes from its enclosing function (in its parameters: OpenArrow).
                record.Add(seen.Text, false);
            if (punct == "." && prev.Kind == TokenKind.Keyword && prev.Text == "import" && open.Count > 0)
                open.Peek().UsesImportMeta = true;
            prevIsUpdate = punct is "++" or "--";

            if (punct == "(")
                parens.Push(OpenParen(source, t.Start, in prev, in prev2, in prev3, in prev4, record.Count));
            else if (punct == ")" && parens.Count > 0)
                closedParen = parens.Pop();
            bool free = state == Header.None && candidate is null;
            if (arrowStart >= 0)
            {
                int at = arrowStart;
                arrowStart = -1;
                if (punct == "{" && free)
                {
                    // Its parameters were scanned before it was known for an arrow: what they take from its enclosing
                    // function is found in their text (a superset: `thisArg` counts).
                    var parameters = source.AsSpan(at, t.Start - at);
                    foreach (string taken in (ReadOnlySpan<string>)["this", "super"])
                        if (parameters.Contains(taken, StringComparison.Ordinal))
                            record.Add(taken, false);
                    Open(new LazyFunction { Kind = LazyKind.Arrow, Start = at, BodyOpen = t.Start, Record = record, NamesStart = arrowRecord });
                    openArrows++;
                    goto Next;
                }
            }
            if (punct == "=>" && free)
            {
                if (prev.Is(")"))
                    (arrowStart, arrowRecord) = (closedParen.ArrowStart, closedParen.ArrowRecord);
                else if (prev.Kind == TokenKind.Identifier)
                    (arrowStart, arrowRecord) = prev2.IsName("async") && OnOneLine(source, prev2.End, prev.Start) ? (prev2.Start, prev2.Record) : (prev.Start, prev.Record);
                goto Next;
            }
            if (punct == "{" && free && prev.Is(")") && closedParen.MethodStart >= 0 && OnOneLine(source, prev.End, t.Start))
            {
                Open(new LazyFunction { Kind = LazyKind.Method, Start = closedParen.MethodStart, BodyOpen = t.Start, Record = record, NamesStart = closedParen.MethodRecord });
                goto Next;
            }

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
                    Open(candidate);
                    candidate = null;
                    state = Header.None;
                    goto Next;
                case not Header.None:
                    // Not a plain function after all: its tokens are the enclosing function's (within its range).
                    candidate = null;
                    state = Header.None;
                    break;
            }

            if (state == Header.None && t.Kind == TokenKind.Keyword && seen.Text == "function" && !prev.Is(".") && !prev.Is("?."))
            {
                bool prevIsName = prev.Kind is TokenKind.Identifier or TokenKind.Keyword;
                ambiguous = prevIsName ? prev.Text is "static" or "get" or "set" or "async" : prev.Kind == TokenKind.Punctuator && prev.Text is "{" or "," or "}" or ";";
                // `async function` starts at `async` (no line break between them), so the re-parse sees an async function.
                bool isAsync = prev.Text == "async" && prevIsName && OnOneLine(source, prev.End, t.Start);
                candidate = new LazyFunction { Start = isAsync ? prev.Start : t.Start, Record = record, NamesStart = record.Count };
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
                if (closed.Kind == LazyKind.Arrow)
                    openArrows--;
                if (open.Count > 0)
                    open.Peek().UsesImportMeta |= closed.UsesImportMeta;
            }
        Next:
            ring[count++ & 3] = seen;
        }
        record.Compact();
        return open.Count == 0 && braces.Count == 0 ? top : [];

        void Open(LazyFunction f)
        {
            braces.Push(f);
            if (open.Count > 0)
                open.Peek().Children.Add(f);
            else
                top.Add(f);
            open.Push(f);
        }
    }

    /// <summary>The <see cref="Paren"/> of a <c>(</c> at <paramref name="at"/>, from the tokens before it.</summary>
    static Paren OpenParen(string source, int at, in Seen prev, in Seen prev2, in Seen prev3, in Seen prev4, int record)
    {
        var (arrowStart, arrowRecord) = prev.IsName("async") && OnOneLine(source, prev.End, at) ? (prev.Start, prev.Record) : (at, record);
        // A method's name: an identifier, a private name or a keyword (`delete`, `return`), never `constructor`.
        bool named = prev.Kind == TokenKind.Identifier && prev.Text != "constructor" || prev.Kind == TokenKind.Keyword && !HeadsStatement(prev.Text);
        if (!named)
            return new Paren(arrowStart, arrowRecord, -1, 0);
        var head = prev;
        Seen before = prev2, earlier = prev3, earliest = prev4;
        if (before.Is("*"))
        {
            head = before;
            (before, earlier) = (earlier, earliest);
        }
        // `async` before a method on its line, `get` and `set` before a name.
        if (before.Kind == TokenKind.Identifier && (before.Text == "async" || before.Text is "get" or "set" && head.Kind != TokenKind.Punctuator)
            && OnOneLine(source, before.End, head.Start))
        {
            head = before;
            before = earlier;
        }
        bool member = before.Kind == TokenKind.Punctuator ? before.Text is "{" or "," or ";" or "}" : before.Kind is TokenKind.Identifier or TokenKind.Keyword && before.Text == "static";
        return member ? new Paren(arrowStart, arrowRecord, head.Start, head.Record) : new Paren(arrowStart, arrowRecord, -1, 0);
    }

    static readonly System.Buffers.SearchValues<char> LineTerminators = System.Buffers.SearchValues.Create("\n\r\u2028\u2029");

    static bool OnOneLine(string source, int from, int to) => source.AsSpan(from, to - from).IndexOfAny(LineTerminators) < 0;

    /// <summary>Whether cutting <paramref name="lazy"/> hides an arrow's or method's body from a script's or module's
    /// parse, and with it the early errors that parse reports at load.</summary>
    public static bool HidesEarlyErrors(List<LazyFunction> lazy) => lazy.Exists(f => f.Kind != LazyKind.Function);

    /// <summary>
    /// The plain functions among <paramref name="lazy"/> and, through the others, their descendants: a skeleton cutting
    /// only these is what the load parsed before arrows and methods were skipped (Memory-Plan ME7). Parsed and dropped
    /// at a script's or module's load, it keeps their early errors reported there, as test262 and ECMA-262 require;
    /// plain functions' stay at their first call (Tech-Debt J1), and so do those of the arrows and methods inside them.
    /// </summary>
    public static List<LazyFunction> PlainFunctions(List<LazyFunction> lazy)
    {
        var plain = new List<LazyFunction>();
        Collect(lazy);
        return plain;

        void Collect(IEnumerable<LazyFunction> list)
        {
            foreach (var f in list)
            {
                if (f.Kind == LazyKind.Function)
                    plain.Add(f);
                else
                    Collect(f.Children);
            }
        }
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
                kept.AddRange(ForModule([.. f.Children]));
            else
                kept.Add(f);
        }
        return kept;
    }

    /// <summary>Whether the body opening at <paramref name="bodyOpen"/> starts with a directive prologue holding
    /// <c>"use strict"</c> (a string literal statement, before any other statement; escapes make it no directive).</summary>
    public static bool HasUseStrict(ScriptSource source, int bodyOpen)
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
            bool strict = end - i - 1 == "use strict".Length && source.Substring(i + 1, end - i - 1) == "use strict";
            int next = SkipTrivia(source, end + 1);
            bool lineBreak = source.Substring(end + 1, next - end - 1).AsSpan().ContainsAny('\n', '\r');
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

    static int SkipTrivia(ScriptSource source, int i)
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
                for (i += 2; i < source.Length && !(source[i] == '*' && i + 1 < source.Length && source[i + 1] == '/'); i++)
                {
                }
                i = Math.Min(i + 2, source.Length);
            }
            else
                break;
        }
        return i;
    }

    static bool IsAssignment(string punct) => punct is "=" or "+=" or "-=" or "*=" or "/=" or "%=" or "**=" or "<<=" or ">>=" or ">>>="
        or "&=" or "|=" or "^=" or "&&=" or "||=" or "??=" or "++" or "--";

    /// <summary><paramref name="text"/>, the source's from <paramref name="start"/> on, with the bodies of <paramref name="lazy"/>
    /// cut to <c>{}</c>, between <paramref name="prefix"/> and <paramref name="suffix"/> (a method's object or class).</summary>
    public static Skeleton Build(string text, int start, List<LazyFunction> lazy, string prefix = "", string suffix = "")
    {
        var skeleton = new Skeleton { Origin = start - prefix.Length };
        if (lazy.Count == 0)
        {
            skeleton.Text = string.Concat(prefix, text, suffix);
            return skeleton;
        }
        var sb = new System.Text.StringBuilder(text.Length + prefix.Length + suffix.Length);
        sb.Append(prefix);
        skeleton.ByBodyOpen = new(lazy.Count);
        int at = 0;
        foreach (var f in lazy)
        {
            sb.Append(text, at, f.BodyOpen - start + 1 - at);
            skeleton.ByBodyOpen[sb.Length - 1] = f;
            skeleton.Cuts.Add((sb.Length, f.BodyClose - f.BodyOpen - 1));
            at = f.BodyClose - start;
        }
        sb.Append(text, at, text.Length - at);
        sb.Append(suffix);
        skeleton.Text = sb.ToString();
        return skeleton;
    }
}
