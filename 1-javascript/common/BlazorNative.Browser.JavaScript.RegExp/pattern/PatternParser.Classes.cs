using System.Text;

namespace BlazorNative.Browser.JavaScript.RegularExpressions;

/// <summary>Character classes: ClassRanges (with Annex B outside the <c>u</c> mode) and the <c>v</c> mode's
/// ClassSetExpression with nested classes, set operations and strings.</summary>
sealed partial class PatternParser
{
    // ---- [ClassRanges] (§22.2.1, §B.1.2)

    Node ClassRanges()
    {
        bool negated = Eat('^');
        var acc = CodePointSet.Empty;
        while (true)
        {
            if (!More)
                throw Error("Unterminated character class");
            if (Eat(']'))
                break;
            var (aSet, a) = ClassAtom();
            if (Peek() == '-' && Peek(1) != ']' && Peek(1) != -1)
            {
                pos++;
                var (bSet, b) = ClassAtom();
                if (aSet is not null || bSet is not null)
                {
                    if (unicode)
                        throw Error("Invalid character class");
                    // Annex B: a class escape at either end makes the '-' a literal.
                    acc = acc.Union(aSet ?? CodePointSet.Of(a)).Union(CodePointSet.Of('-')).Union(bSet ?? CodePointSet.Of(b));
                    continue;
                }
                if (a > b)
                    throw Error("Range out of order in character class");
                acc = acc.Union(CodePointSet.Range(a, b));
                continue;
            }
            acc = acc.Union(aSet ?? CodePointSet.Of(a));
        }
        var closed = ignoreCase ? tables.Classes(unicode).Closure(acc) : acc;
        return new SetNode(negated ? closed.Complement(max) : closed);
    }

    (CodePointSet Set, int Char) ClassAtom()
    {
        if (!Eat('\\'))
            return (null, NextSourceCharacter());
        if (!More)
            throw Error("\\ at end of pattern");
        int c = Peek();
        if (c == 'b')
        {
            pos++;
            return (null, 8);
        }
        if (unicode && c == '-')
        {
            pos++;
            return (null, '-');
        }
        if (TryClassEscape(out var set, out var strings))
        {
            if (strings is not null)
                throw Error("Invalid property name in character class");
            return (set, 0);
        }
        if (!unicode)
        {
            if (c == 'c')
            {
                int n = Peek(1);
                // Annex B ClassControlLetter: digits and '_' too.
                if (n is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')
                {
                    pos += 2;
                    return (null, n % 32);
                }
                return (null, '\\');
            }
            if (c is >= '1' and <= '9')
            {
                if (c >= '8')
                {
                    pos++;
                    return (null, c);
                }
                return (null, LegacyOctal());
            }
        }
        else if (c is >= '1' and <= '9')
            throw Error("Invalid class escape");
        return (null, CharacterEscape(inClass: true));
    }

    // ---- [ClassSetExpression], the v mode (§22.2.1, §22.2.2.9)

    /// <summary>A v-mode class's value: its characters and its strings (sequences other than one character).</summary>
    sealed class ClassValue
    {
        public CodePointSet Chars = CodePointSet.Empty;
        public HashSet<string> Strings = new(StringComparer.Ordinal);
        public bool MayContainStrings => Strings.Count > 0;
    }

    CodePointSet foldedOut;

    /// <summary>The characters simple case folding changes: outside AllCharacters under <c>v</c> and <c>i</c>.</summary>
    CodePointSet FoldedOut => foldedOut ??= FoldedOutOf(tables);

    static CodePointSet FoldedOutOf(UnicodeTables t)
    {
        var members = t.Classes(true).Members;
        var list = new List<(int, int)>();
        foreach (var (lo, hi) in members.Ranges)
            for (int c = lo; c <= hi; c++)
                if (t.Canonicalize(c, true) != c)
                    list.Add((c, c));
        return CodePointSet.FromRanges(list);
    }

    /// <summary>MaybeSimpleCaseFolding (§22.2.2.9.3) under <c>v</c> and <c>i</c>.</summary>
    CodePointSet Fold(CodePointSet s) => ignoreCase ? tables.Classes(true).Closure(s).Subtract(FoldedOut) : s;

    string Fold(string s)
    {
        if (!ignoreCase)
            return s;
        var sb = new StringBuilder(s.Length);
        foreach (var rune in s.EnumerateRunes())
            sb.Append(char.ConvertFromUtf32(tables.Canonicalize(rune.Value, true)));
        return sb.ToString();
    }

    /// <summary>CharacterComplement (§22.2.2.9.5): against AllCharacters, which <c>v</c> with <c>i</c> narrows.</summary>
    CodePointSet ComplementV(CodePointSet s) =>
        (ignoreCase ? CodePointSet.Range(0, max).Subtract(FoldedOut) : CodePointSet.Range(0, max)).Subtract(s);

    Node ClassSet()
    {
        bool negated = Eat('^');
        var value = ClassSetExpression();
        if (negated && value.MayContainStrings)
            throw Error("Negated character class may contain strings");
        var chars = negated ? ComplementV(value.Chars) : value.Chars;
        var final = ignoreCase ? tables.Classes(true).Closure(chars) : chars;
        if (!value.MayContainStrings)
            return new SetNode(final);
        var strings = value.Strings
            .Select(s => s.EnumerateRunes().Select(r => ignoreCase ? tables.Classes(true).Closure(CodePointSet.Of(r.Value)) : CodePointSet.Of(r.Value)).ToList())
            .OrderByDescending(s => s.Count)
            .ToList();
        return new StringsNode(strings, final);
    }

    /// <summary>A property of strings outside a class: as the class <c>[\p{…}]</c>.</summary>
    Node StringsLeaf(CodePointSet singles, int[][] sequences)
    {
        var value = new ClassValue { Chars = singles };
        AddSequences(value, sequences);
        var strings = value.Strings
            .Select(s => s.EnumerateRunes().Select(r => ignoreCase ? tables.Classes(true).Closure(CodePointSet.Of(r.Value)) : CodePointSet.Of(r.Value)).ToList())
            .OrderByDescending(s => s.Count)
            .ToList();
        return new StringsNode(strings, ignoreCase ? tables.Classes(true).Closure(value.Chars) : value.Chars);
    }

    void AddSequences(ClassValue value, int[][] sequences)
    {
        var singles = new List<(int, int)>();
        foreach (int[] seq in sequences)
        {
            if (seq.Length == 1)
                singles.Add((seq[0], seq[0]));
            else
                value.Strings.Add(Fold(string.Concat(seq.Select(char.ConvertFromUtf32))));
        }
        value.Chars = value.Chars.Union(Fold(CodePointSet.FromRanges(singles)));
    }

    ClassValue ClassSetExpression()
    {
        if (Eat(']'))
            return new ClassValue();
        var first = ClassSetOperand(out bool firstIsRange);
        if (LookingAt("&&") || LookingAt("--"))
        {
            if (firstIsRange)
                throw Error("Invalid set operation in character class");
            string op = src.Substring(pos, 2);
            var acc = first;
            while (Eat(op))
            {
                if (op == "&&" && LookingAt("&"))
                    throw Error("Invalid set operation in character class");
                var rhs = ClassSetOperand(out bool isRange);
                if (isRange)
                    throw Error("Invalid set operation in character class");
                if (op == "&&")
                {
                    acc.Chars = acc.Chars.Intersect(rhs.Chars);
                    acc.Strings.IntersectWith(rhs.Strings);
                }
                else
                {
                    acc.Chars = acc.Chars.Subtract(rhs.Chars);
                    acc.Strings.ExceptWith(rhs.Strings);
                }
            }
            if (!Eat(']'))
                throw Error("Invalid set operation in character class");
            return acc;
        }
        var union = first;
        while (!Eat(']'))
        {
            if (!More)
                throw Error("Unterminated character class");
            if (LookingAt("&&") || LookingAt("--"))
                throw Error("Invalid set operation in character class");
            var next = ClassSetOperand(out _);
            union.Chars = union.Chars.Union(next.Chars);
            union.Strings.UnionWith(next.Strings);
        }
        return union;
    }

    /// <summary>ClassSetOperand or ClassSetRange; <paramref name="isRange"/> for a range, which no set operation takes.</summary>
    ClassValue ClassSetOperand(out bool isRange)
    {
        isRange = false;
        if (!More)
            throw Error("Unterminated character class");
        if (Eat('['))
        {
            bool negated = Eat('^');
            var inner = ClassSetExpression();
            if (negated)
            {
                if (inner.MayContainStrings)
                    throw Error("Negated character class may contain strings");
                inner.Chars = ComplementV(inner.Chars);
            }
            return inner;
        }
        if (Eat("\\q{"))
        {
            var value = new ClassValue();
            var current = new StringBuilder();
            while (true)
            {
                if (!More)
                    throw Error("Unterminated class string disjunction");
                if (Eat('}'))
                    break;
                if (Eat('|'))
                {
                    AddClassString(value, current.ToString());
                    current.Clear();
                    continue;
                }
                current.Append(char.ConvertFromUtf32(ClassSetCharacter()));
            }
            AddClassString(value, current.ToString());
            return value;
        }
        if (Peek() == '\\' && pos + 1 < src.Length)
        {
            pos++;
            if (TryClassEscape(out var set, out var strings))
            {
                var value = new ClassValue { Chars = Fold(set) };
                if (strings is not null)
                    AddSequences(value, strings);
                return value;
            }
            pos--;
        }
        int a = ClassSetCharacter();
        if (Peek() == '-' && Peek(1) != '-')
        {
            pos++;
            int b = ClassSetCharacter();
            if (a > b)
                throw Error("Range out of order in character class");
            isRange = true;
            return new ClassValue { Chars = Fold(CodePointSet.Range(a, b)) };
        }
        return new ClassValue { Chars = Fold(CodePointSet.Of(a)) };
    }

    void AddClassString(ClassValue value, string s)
    {
        s = Fold(s);
        int runes = 0;
        int single = 0;
        foreach (var r in s.EnumerateRunes())
        {
            runes++;
            single = r.Value;
        }
        if (runes == 1)
            value.Chars = value.Chars.Union(CodePointSet.Of(single));
        else
            value.Strings.Add(s);
    }

    const string ReservedDoublePunctuators = "&!#$%*+,.:;<=>?@^`~";

    /// <summary>ClassSetCharacter: a character, an escape, or an escaped reserved punctuator.</summary>
    int ClassSetCharacter()
    {
        if (!More)
            throw Error("Unterminated character class");
        int c = Peek();
        if (c == '\\')
        {
            pos++;
            if (!More)
                throw Error("\\ at end of pattern");
            int e = Peek();
            if (e == 'b')
            {
                pos++;
                return 8;
            }
            if ("&-!#%,:;<=>@`~".Contains((char)e))
            {
                pos++;
                return e;
            }
            return CharacterEscape(inClass: true);
        }
        if ("()[]{}/-|".Contains((char)c))
            throw Error("Invalid character in character class");
        if (ReservedDoublePunctuators.Contains((char)c) && Peek(1) == c)
            throw Error("Invalid set operation in character class");
        return NextSourceCharacter();
    }
}
