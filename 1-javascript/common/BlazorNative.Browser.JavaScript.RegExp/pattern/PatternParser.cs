using System.Text;

namespace BlazorNative.Browser.JavaScript.RegularExpressions;

/// <summary>A pattern parsed: its tree, its groups and what the matcher must know about it.</summary>
sealed class ParsedPattern
{
    public Node Root;
    public RegExpFlags Flags;
    public int GroupCount;
    /// <summary>Each group's name by number (index 0 unused), null for an unnamed group.</summary>
    public string[] GroupNames;
    /// <summary>A backreference compared case-insensitively: .NET's case table is not JavaScript's (Browser-Plan §3.6).</summary>
    public bool IgnoreCaseBackreference;
    /// <summary>Modifiers turn <c>i</c> on or off in part of the pattern.</summary>
    public bool IgnoreCaseVaries;
}

/// <summary>
/// The parser of ECMAScript patterns (ECMA-262 §22.2.1, ES2025, with Annex B §B.1.2 outside the <c>u</c> and <c>v</c>
/// modes): the validator of every pattern, literal or constructed, and the front of the translation. Character sets come
/// out final (class escapes, properties, case closure under <c>i</c>, v-mode set operations), so the emitter only spells
/// them.
/// </summary>
sealed partial class PatternParser
{
    readonly string src;
    int pos;
    readonly bool unicode, unicodeSets;
    bool ignoreCase, multiline, dotAll;
    readonly int max;
    readonly UnicodeTables tables = UnicodeTables.Instance;
    readonly ParsedPattern result;
    readonly List<(string Name, int Index)> namedGroups = [];
    /// <summary>Each named group's place: the alternatives (disjunction, index) it is inside, outermost first.</summary>
    readonly List<(string Name, (int, int)[] Path)> namePaths = [];
    readonly List<(int Disjunction, int Alternative)> path = [];
    int disjunctions;
    int nextGroup;
    bool hasNamedGroups;

    PatternParser(string src, RegExpFlags flags)
    {
        this.src = src;
        unicodeSets = (flags & RegExpFlags.UnicodeSets) != 0;
        unicode = unicodeSets || (flags & RegExpFlags.Unicode) != 0;
        ignoreCase = (flags & RegExpFlags.IgnoreCase) != 0;
        multiline = (flags & RegExpFlags.Multiline) != 0;
        dotAll = (flags & RegExpFlags.DotAll) != 0;
        max = unicode ? CodePointSet.MaxCodePoint : 0xFFFF;
        result = new ParsedPattern { Flags = flags };
    }

    public static ParsedPattern Parse(string source, RegExpFlags flags)
    {
        var p = new PatternParser(source, flags);
        p.PreScan();
        var root = p.Disjunction();
        if (p.pos < source.Length)
            throw p.Error(source[p.pos] == ')' ? "Unmatched ')'" : "Unexpected character");
        p.CheckDuplicateNames();
        p.result.Root = root;
        p.result.GroupNames = new string[p.result.GroupCount + 1];
        foreach (var (name, index) in p.namedGroups)
            p.result.GroupNames[index] = name;
        return p.result;
    }

    RegExpSyntaxException Error(string message) => new($"Invalid regular expression: /{src}/: {message}");

    bool More => pos < src.Length;
    int Peek(int offset = 0) => pos + offset < src.Length ? src[pos + offset] : -1;

    bool Eat(char c)
    {
        if (Peek() != c)
            return false;
        pos++;
        return true;
    }

    bool Eat(string s)
    {
        if (!LookingAt(s))
            return false;
        pos += s.Length;
        return true;
    }

    bool LookingAt(string s) => string.CompareOrdinal(src, pos, s, 0, s.Length) == 0;

    /// <summary>The source character at the cursor: a code point in the <c>u</c> and <c>v</c> modes, else a code unit.</summary>
    int NextSourceCharacter()
    {
        char c = src[pos++];
        if (unicode && char.IsHighSurrogate(c) && pos < src.Length && char.IsLowSurrogate(src[pos]))
            return char.ConvertToUtf32(c, src[pos++]);
        return c;
    }

    /// <summary>The groups' count and names before the parse: a backreference may come before its group, and Annex B
    /// reads <c>\N</c> and <c>\k</c> by them.</summary>
    void PreScan()
    {
        int p = 0, depth = 0;
        bool inClass = false;
        while (p < src.Length)
        {
            char c = src[p];
            if (c == '\\')
            {
                p += 2;
                continue;
            }
            if (inClass)
            {
                if (c == '[' && unicodeSets)
                    depth++;
                else if (c == ']')
                {
                    if (depth > 0)
                        depth--;
                    else
                        inClass = false;
                }
                p++;
                continue;
            }
            if (c == '[')
            {
                inClass = true;
                depth = 0;
            }
            else if (c == '(')
            {
                if (p + 1 < src.Length && src[p + 1] == '?')
                {
                    if (p + 3 < src.Length && src[p + 2] == '<' && src[p + 3] is not ('=' or '!'))
                    {
                        result.GroupCount++;
                        hasNamedGroups = true;
                        int save = pos;
                        pos = p + 3;
                        try
                        {
                            namedGroups.Add((GroupName(), result.GroupCount));
                        }
                        catch (RegExpSyntaxException)
                        {
                            // reported by the parse itself
                        }
                        pos = save;
                    }
                }
                else
                    result.GroupCount++;
            }
            p++;
        }
    }

    /// <summary>Two groups may share a name only when they cannot both participate: they are in different alternatives
    /// of one disjunction (ES2025, §22.2.1.1).</summary>
    void CheckDuplicateNames()
    {
        for (int i = 0; i < namePaths.Count; i++)
            for (int j = 0; j < i; j++)
            {
                if (namePaths[i].Name != namePaths[j].Name)
                    continue;
                var a = namePaths[i].Path;
                var b = namePaths[j].Path;
                int k = 0;
                while (k < a.Length && k < b.Length && a[k] == b[k])
                    k++;
                bool exclusive = k < a.Length && k < b.Length && a[k].Item1 == b[k].Item1;
                if (!exclusive)
                    throw Error("Duplicate capture group name");
            }
    }

    // ---- the grammar (§22.2.1)

    Node Disjunction()
    {
        int id = disjunctions++;
        path.Add((id, 0));
        var alternatives = new List<Node> { Alternative() };
        while (Eat('|'))
        {
            path[^1] = (id, alternatives.Count);
            alternatives.Add(Alternative());
        }
        path.RemoveAt(path.Count - 1);
        return alternatives.Count == 1 ? alternatives[0] : new AlternationNode(alternatives);
    }

    Node Alternative()
    {
        var items = new List<Node>();
        while (More && Peek() != '|' && Peek() != ')')
            items.Add(Term());
        return items.Count switch { 0 => EmptyNode.Instance, 1 => items[0], _ => new SequenceNode(items) };
    }

    Node Term()
    {
        if (Eat('^'))
            return NoQuantifier(new AssertionNode(multiline ? AssertionKind.LineStart : AssertionKind.InputStart));
        if (Eat('$'))
            return NoQuantifier(new AssertionNode(multiline ? AssertionKind.LineEnd : AssertionKind.InputEnd));
        if (Eat("\\b"))
            return NoQuantifier(new AssertionNode(AssertionKind.WordBoundary, WordCharacters()));
        if (Eat("\\B"))
            return NoQuantifier(new AssertionNode(AssertionKind.NotWordBoundary, WordCharacters()));
        if (Eat("(?=") || Eat("(?!"))
        {
            bool negative = src[pos - 1] == '!';
            var look = new LookaroundNode(false, negative, GroupBody());
            // Annex B: a lookahead is quantifiable outside the u and v modes (QuantifiableAssertion).
            return unicode ? NoQuantifier(look) : Quantified(look);
        }
        if (Eat("(?<=") || Eat("(?<!"))
        {
            bool negative = src[pos - 1] == '!';
            return NoQuantifier(new LookaroundNode(true, negative, GroupBody()));
        }
        return Quantified(Atom());
    }

    Node GroupBody()
    {
        var body = Disjunction();
        if (!Eat(')'))
            throw Error("Unterminated group");
        return body;
    }

    Node NoQuantifier(Node n)
    {
        if (QuantifierAhead())
            throw Error("Nothing to repeat");
        return n;
    }

    bool QuantifierAhead()
    {
        int c = Peek();
        if (c is '*' or '+' or '?')
            return true;
        if (c != '{')
            return false;
        int save = pos;
        bool ok = TryBraceQuantifier(out _, out _);
        pos = save;
        return ok || unicode;
    }

    bool TryBraceQuantifier(out long min, out long max)
    {
        min = max = 0;
        int save = pos;
        if (!Eat('{') || !Digits(out min))
        {
            pos = save;
            return false;
        }
        max = min;
        if (Eat(','))
        {
            if (Peek() == '}')
                max = -1;
            else if (!Digits(out max))
            {
                pos = save;
                return false;
            }
        }
        if (!Eat('}'))
        {
            pos = save;
            return false;
        }
        return true;
    }

    /// <summary>Decimal digits, saturating: a bound past 2^53 behaves as one at 2^53.</summary>
    bool Digits(out long value)
    {
        value = 0;
        int start = pos;
        while (Peek() is >= '0' and <= '9')
            value = Math.Min(value * 10 + (src[pos++] - '0'), 1L << 53);
        return pos > start;
    }

    Node Quantified(Node atom)
    {
        long min, max;
        switch (Peek())
        {
            case '*':
                pos++;
                (min, max) = (0, -1);
                break;
            case '+':
                pos++;
                (min, max) = (1, -1);
                break;
            case '?':
                pos++;
                (min, max) = (0, 1);
                break;
            case '{':
                if (!TryBraceQuantifier(out min, out max))
                {
                    if (unicode)
                        throw Error("Incomplete quantifier");
                    return atom;
                }
                if (max != -1 && max < min)
                    throw Error("numbers out of order in {} quantifier");
                break;
            default:
                return atom;
        }
        bool greedy = !Eat('?');
        return new QuantifierNode(atom, min, max, greedy);
    }

    Node Atom()
    {
        int c = Peek();
        switch (c)
        {
            case '.':
                pos++;
                return Leaf(dotAll ? CodePointSet.Range(0, max) : CodePointSet.Range(0, max).Subtract(LineTerminators));
            case '(':
                pos++;
                return Group();
            case '[':
                pos++;
                return unicodeSets ? ClassSet() : ClassRanges();
            case '\\':
                pos++;
                return AtomEscape();
            case '*' or '+' or '?':
                throw Error("Nothing to repeat");
            case '{':
                if (unicode)
                    throw Error("Lone quantifier brackets");
                if (QuantifierAhead())
                    throw Error("Nothing to repeat");
                pos++;
                return Character('{');
            case ']' or '}':
                if (unicode)
                    throw Error("Lone quantifier brackets");
                pos++;
                return Character(c);
            case ')':
                throw Error("Unmatched ')'");
            default:
                return Character(NextSourceCharacter());
        }
    }

    Node Group()
    {
        if (Eat("?:"))
            return new GroupNode(0, GroupBody());
        if (Peek() != '?')
        {
            int index = ++nextGroup;
            return new GroupNode(index, GroupBody());
        }
        if (Peek(1) == '<')
        {
            pos += 2;
            string name = GroupName();
            int index = ++nextGroup;
            namePaths.Add((name, [.. path]));
            return new GroupNode(index, GroupBody());
        }
        pos++;
        return ModifiedGroup();
    }

    /// <summary><c>(?ims-ims:…)</c>, RegExp modifiers (ES2025): flags turned on or off inside the group, which the parser
    /// applies to what it builds there.</summary>
    Node ModifiedGroup()
    {
        string add = ModifierFlags(), remove = "";
        bool dash = Eat('-');
        if (dash)
            remove = ModifierFlags();
        if (!Eat(':'))
            throw Error("Invalid group");
        if (dash && add.Length == 0 && remove.Length == 0)
            throw Error("Invalid regular expression modifiers");
        foreach (char f in remove)
            if (add.Contains(f))
                throw Error("Repeated flag in regular expression modifiers");
        var (i, m, s) = (ignoreCase, multiline, dotAll);
        foreach (char f in add)
            Set(f, true);
        foreach (char f in remove)
            Set(f, false);
        if (ignoreCase != i)
            result.IgnoreCaseVaries = true;
        var body = GroupBody();
        (ignoreCase, multiline, dotAll) = (i, m, s);
        return new GroupNode(0, body);

        void Set(char f, bool on)
        {
            if (f == 'i')
                ignoreCase = on;
            else if (f == 'm')
                multiline = on;
            else
                dotAll = on;
        }
    }

    string ModifierFlags()
    {
        int start = pos;
        while (Peek() is 'i' or 'm' or 's')
        {
            if (src.AsSpan(start, pos - start).Contains((char)Peek()))
                throw Error("Repeated flag in regular expression modifiers");
            pos++;
        }
        if (Peek() is >= 'a' and <= 'z' or >= 'A' and <= 'Z')
            throw Error("Invalid regular expression modifiers");
        return src[start..pos];
    }

    static readonly CodePointSet LineTerminators = CodePointSet.FromChars("\n\r\u2028\u2029");
    static readonly CodePointSet Digit = CodePointSet.Range('0', '9');
    static readonly CodePointSet WordBasic = CodePointSet.FromRanges([('a', 'z'), ('A', 'Z'), ('0', '9'), ('_', '_')]);
    CodePointSet space;

    /// <summary>WhiteSpace and LineTerminator (§12.2, §12.3): every Zs character and the listed ones.</summary>
    CodePointSet Space => space ??= tables.Property("gc:Zs").Union(CodePointSet.FromChars("\t\n\v\f\r\u2028\u2029\ufeff"));

    /// <summary>WordCharacters (§22.2.2.9.4): with <c>u</c> and <c>i</c>, the characters whose case folding is a basic
    /// word character too (U+017F, U+212A).</summary>
    CodePointSet WordCharacters() => unicode && ignoreCase ? tables.Classes(true).Closure(WordBasic) : WordBasic;

    /// <summary>A character matcher's final set outside a class: its case closure under <c>i</c>.</summary>
    Node Leaf(CodePointSet s) => new SetNode(ignoreCase ? tables.Classes(unicode).Closure(s) : s);

    Node Character(int c) => Leaf(CodePointSet.Of(c));

    Node AtomEscape()
    {
        if (!More)
            throw Error("\\ at end of pattern");
        int c = Peek();
        if (c is >= '1' and <= '9')
        {
            int save = pos;
            Digits(out long n);
            if (n <= result.GroupCount)
                return Backreference([(int)n]);
            if (unicode)
                throw Error("Invalid escape");
            pos = save;
            if (c >= '8')
            {
                pos++;
                return Character(c);
            }
            return Character(LegacyOctal());
        }
        if (c == 'k' && (unicode || hasNamedGroups))
        {
            pos++;
            if (!Eat('<'))
                throw Error("Invalid named reference");
            string name = GroupName();
            int[] groups = [.. namedGroups.Where(g => g.Name == name).Select(g => g.Index)];
            if (groups.Length == 0)
                throw Error("Invalid named capture referenced");
            return Backreference(groups);
        }
        if (TryClassEscape(out var set, out var strings))
        {
            if (strings is not null)
                return StringsLeaf(set, strings);
            return Leaf(set);
        }
        if (c == 'c' && Peek(1) is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z'))
        {
            if (unicode)
                throw Error("Invalid unicode escape");
            // Annex B: '\' is a literal, and 'c' the next atom.
            return Character('\\');
        }
        return Character(CharacterEscape(inClass: false));
    }

    Node Backreference(int[] groups)
    {
        if (ignoreCase)
            result.IgnoreCaseBackreference = true;
        return new BackreferenceNode(groups, ignoreCase);
    }

    int LegacyOctal()
    {
        int v = src[pos++] - '0';
        if (Peek() is >= '0' and <= '7')
        {
            v = v * 8 + (src[pos++] - '0');
            if (v < 32 && Peek() is >= '0' and <= '7')
                v = v * 8 + (src[pos++] - '0');
        }
        return v;
    }

    /// <summary>CharacterClassEscape after the backslash: <c>\d \D \s \S \w \W</c> and, in the <c>u</c> and <c>v</c>
    /// modes, <c>\p{…}</c> and <c>\P{…}</c>; the set before case closure, and a property of strings' sequences.</summary>
    bool TryClassEscape(out CodePointSet set, out int[][] strings)
    {
        set = null;
        strings = null;
        int c = Peek();
        switch (c)
        {
            case 'd':
                pos++;
                set = Digit;
                return true;
            case 'D':
                pos++;
                set = Complement(Digit);
                return true;
            case 's':
                pos++;
                set = Space;
                return true;
            case 'S':
                pos++;
                set = Complement(Space);
                return true;
            case 'w':
                pos++;
                set = WordCharacters();
                return true;
            case 'W':
                pos++;
                set = Complement(WordCharacters());
                return true;
            case 'p' or 'P' when unicode:
                pos++;
                set = PropertyEscape(c == 'P', out strings);
                return true;
        }
        return false;
    }

    /// <summary>CharacterComplement of a class escape's set (§22.2.2.9.5); under <c>v</c> and <c>i</c> against the
    /// characters case folding keeps, the set folded first.</summary>
    CodePointSet Complement(CodePointSet positive) => unicodeSets ? ComplementV(Fold(positive)) : positive.Complement(max);

    /// <summary><c>\p{…}</c> after the <c>p</c> (§22.2.2.9's UnicodeMatchProperty and UnicodeMatchPropertyValue: names
    /// are matched exactly, by the aliases the specification allows).</summary>
    CodePointSet PropertyEscape(bool negated, out int[][] strings)
    {
        strings = null;
        if (!Eat('{'))
            throw Error("Invalid property name");
        int end = src.IndexOf('}', pos);
        if (end < 0)
            throw Error("Invalid property name");
        string text = src[pos..end];
        pos = end + 1;
        int eq = text.IndexOf('=');
        CodePointSet set;
        if (eq >= 0)
        {
            string name = text[..eq], value = text[(eq + 1)..];
            string prefix = name switch
            {
                "General_Category" or "gc" => "gc:",
                "Script" or "sc" => "sc:",
                "Script_Extensions" or "scx" => "scx:",
                _ => null,
            };
            set = prefix is null || value.Length == 0 ? null : tables.Property(prefix + value);
        }
        else
        {
            set = tables.Property("gc:" + text) ?? tables.Property("bin:" + text);
            if (set is null && unicodeSets && tables.StringProperty(text) is { } sequences)
            {
                if (negated)
                    throw Error("Invalid property name");
                strings = sequences;
                return CodePointSet.Empty;
            }
        }
        if (set is null)
            throw Error("Invalid property name");
        return negated ? Complement(set) : set;
    }

    /// <summary>CharacterEscape (and IdentityEscape) after the backslash: the character's value.</summary>
    int CharacterEscape(bool inClass)
    {
        int c = src[pos];
        switch (c)
        {
            case 'f':
                pos++;
                return '\f';
            case 'n':
                pos++;
                return '\n';
            case 'r':
                pos++;
                return '\r';
            case 't':
                pos++;
                return '\t';
            case 'v':
                pos++;
                return '\v';
            case 'c':
                if (Peek(1) is >= 'a' and <= 'z' or >= 'A' and <= 'Z')
                {
                    pos += 2;
                    return src[pos - 1] % 32;
                }
                throw Error("Invalid unicode escape");
            case '0':
                if (Peek(1) is not (>= '0' and <= '9'))
                {
                    pos++;
                    return 0;
                }
                if (unicode)
                    throw Error("Invalid decimal escape");
                return LegacyOctal();
            case 'x':
                pos++;
                if (IsHex(Peek()) && IsHex(Peek(1)))
                {
                    int v = HexValue(src[pos]) * 16 + HexValue(src[pos + 1]);
                    pos += 2;
                    return v;
                }
                if (unicode)
                    throw Error("Invalid escape");
                return 'x';
            case 'u':
                pos++;
                if (TryUnicodeEscape(unicode, out int cp))
                    return cp;
                if (unicode)
                    throw Error("Invalid Unicode escape");
                return 'u';
        }
        if (unicode)
        {
            if (@"^$\.*+?()[]{}|/".Contains((char)c) || inClass && c == '-')
            {
                pos++;
                return c;
            }
            throw Error("Invalid escape");
        }
        if (c == 'k' && hasNamedGroups)
            throw Error("Invalid named reference");
        return NextSourceCharacter();
    }

    static bool IsHex(int c) => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';

    static int HexValue(int c) => c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;

    /// <summary>After <c>\u</c>: <c>\uXXXX</c>, and with <paramref name="full"/> <c>\u{…}</c> and an escaped surrogate
    /// pair taken as one code point.</summary>
    bool TryUnicodeEscape(bool full, out int cp)
    {
        cp = 0;
        if (full && Peek() == '{')
        {
            int p = pos + 1;
            long v = 0;
            while (p < src.Length && IsHex(src[p]))
                v = Math.Min(v * 16 + HexValue(src[p++]), 0x110000);
            if (p == pos + 1 || p >= src.Length || src[p] != '}' || v > CodePointSet.MaxCodePoint)
                throw Error("Invalid Unicode escape");
            pos = p + 1;
            cp = (int)v;
            return true;
        }
        if (!Hex4(pos, out cp))
            return false;
        pos += 4;
        if (full && char.IsHighSurrogate((char)cp) && LookingAt("\\u") && Hex4(pos + 2, out int low) && char.IsLowSurrogate((char)low))
        {
            pos += 6;
            cp = char.ConvertToUtf32((char)cp, (char)low);
        }
        return true;
    }

    bool Hex4(int at, out int value)
    {
        value = 0;
        if (at + 4 > src.Length)
            return false;
        for (int i = at; i < at + 4; i++)
        {
            if (!IsHex(src[i]))
                return false;
            value = value * 16 + HexValue(src[i]);
        }
        return true;
    }

    /// <summary>GroupName after <c>&lt;</c>, through the closing <c>&gt;</c>: an identifier, escapes allowed in any mode.</summary>
    string GroupName()
    {
        var sb = new StringBuilder();
        while (true)
        {
            if (!More)
                throw Error("Invalid capture group name");
            if (Eat('>'))
                break;
            int cp;
            if (Eat('\\'))
            {
                if (!Eat('u') || !TryUnicodeEscape(true, out cp))
                    throw Error("Invalid capture group name");
            }
            else
            {
                char ch = src[pos++];
                cp = ch;
                if (char.IsHighSurrogate(ch) && More && char.IsLowSurrogate(src[pos]))
                    cp = char.ConvertToUtf32(ch, src[pos++]);
            }
            if (!(sb.Length == 0 ? tables.IsIdStart(cp) : tables.IsIdContinue(cp)))
                throw Error("Invalid capture group name");
            sb.Append(char.ConvertFromUtf32(cp));
        }
        if (sb.Length == 0)
            throw Error("Invalid capture group name");
        return sb.ToString();
    }
}
