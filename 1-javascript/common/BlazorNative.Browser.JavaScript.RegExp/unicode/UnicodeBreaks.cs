using System.Globalization;

namespace BlazorNative.Browser.JavaScript.RegularExpressions;

/// <summary>What a text is split at (Intl.Segmenter).</summary>
public enum BreakGranularity : byte
{
    Grapheme,
    Word,
    Sentence,
}

/// <summary>
/// Text boundaries by Unicode's default rules (UAX #29, no tailoring and no dictionaries), over UTF-16 indexes: extended
/// grapheme clusters from the BCL's text elements, words and sentences from the rules over the UCD's Word_Break and
/// Sentence_Break properties (<see cref="UnicodeTables"/>). A boundary never splits a surrogate pair.
/// </summary>
/// <remarks>
/// Word and sentence boundaries are decided per position, from the characters around it (UAX #29's rules are a
/// pairwise decision with bounded context, the ignored Extend and Format runs skipped), so a boundary before an index
/// is found by stepping back, with no scan from the text's start. Grapheme clusters have no such rule in the BCL: a
/// boundary before an index is found by stepping back to a position between two printable ASCII characters, always a
/// boundary (GB999), and walking text elements forward from there.
/// </remarks>
public static class UnicodeBreaks
{
    // Word_Break and Sentence_Break values, in ucd-tables.cs's order.
    const byte WOther = 0, WCR = 1, WLF = 2, WNewline = 3, WExtend = 4, WZWJ = 5, WRI = 6, WFormat = 7, WKatakana = 8,
        WHebrew = 9, WALetter = 10, WSingleQuote = 11, WDoubleQuote = 12, WMidNumLet = 13, WMidLetter = 14, WMidNum = 15,
        WNumeric = 16, WExtendNumLet = 17, WWSegSpace = 18;
    const byte SOther = 0, SCR = 1, SLF = 2, SExtend = 3, SSep = 4, SFormat = 5, SSp = 6, SLower = 7, SUpper = 8,
        SOLetter = 9, SNumeric = 10, SATerm = 11, SSContinue = 12, SSTerm = 13, SClose = 14;

    static BreakProperty word, sentence;
    static CodePointSet extendedPictographic;

    static BreakProperty Word => word ??= UnicodeTables.Instance.Breaks("Word_Break");
    static BreakProperty Sentence => sentence ??= UnicodeTables.Instance.Breaks("Sentence_Break");
    static CodePointSet ExtPict => extendedPictographic ??= UnicodeTables.Instance.Property("bin:Extended_Pictographic");

    /// <summary>The first boundary after <paramref name="index"/> (a boundary or not); the text's length at its end.</summary>
    public static int Next(string text, int index, BreakGranularity granularity)
    {
        if (index >= text.Length)
            return text.Length;
        if (granularity == BreakGranularity.Grapheme)
        {
            int at = Previous(text, index, granularity);
            while (true)
            {
                at += StringInfo.GetNextTextElementLength(text, at);
                if (at > index)
                    return at;
            }
        }
        int p = index + 1;
        while (p < text.Length && !IsBoundary(text, p, granularity))
            p++;
        return p;
    }

    /// <summary>The last boundary at or before <paramref name="index"/>: 0 at the text's start.</summary>
    public static int Previous(string text, int index, BreakGranularity granularity)
    {
        if (index <= 0)
            return 0;
        if (index >= text.Length)
            return text.Length;
        if (granularity != BreakGranularity.Grapheme)
        {
            while (index > 0 && !IsBoundary(text, index, granularity))
                index--;
            return index;
        }
        int anchor = index;
        while (anchor > 0 && !(IsPrintableAscii(text[anchor - 1]) && IsPrintableAscii(text[anchor])))
            anchor--;
        int last = anchor;
        while (true)
        {
            int next = last + StringInfo.GetNextTextElementLength(text, last);
            if (next > index || next == last)
                return last;
            last = next;
        }

        static bool IsPrintableAscii(char c) => c is >= ' ' and <= '~';
    }

    /// <summary>Whether <paramref name="index"/> is a boundary: the text's ends always are.</summary>
    public static bool IsBoundary(string text, int index, BreakGranularity granularity)
    {
        if (index <= 0 || index >= text.Length)
            return true;
        if (char.IsHighSurrogate(text[index - 1]) && char.IsLowSurrogate(text[index]))
            return false;
        return granularity switch
        {
            BreakGranularity.Word => IsWordBoundary(text, index),
            BreakGranularity.Sentence => IsSentenceBoundary(text, index),
            _ => Previous(text, index, granularity) == index,
        };
    }

    /// <summary>Whether a word segment is a word (ICU's rule status other than none): it holds a letter or a number.</summary>
    public static bool IsWordLike(string text, int start, int end)
    {
        for (int i = start; i < end; i += char.IsSurrogatePair(text, i) ? 2 : 1)
        {
            switch (CharUnicodeInfo.GetUnicodeCategory(At(text, i)))
            {
                case UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
                    or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber
                    or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber:
                    return true;
            }
        }
        return false;
    }

    static int At(string text, int i) => char.IsSurrogatePair(text, i) ? char.ConvertToUtf32(text[i], text[i + 1]) : text[i];

    /// <summary>The start of the code point that ends just before <paramref name="i"/>.</summary>
    static int Before(string text, int i) => i >= 2 && char.IsLowSurrogate(text[i - 1]) && char.IsHighSurrogate(text[i - 2]) ? i - 2 : i - 1;

    static int After(string text, int i) => i + (char.IsSurrogatePair(text, i) ? 2 : 1);

    // ---- words (UAX #29 §4.1.1)

    static bool IsWordIgnored(byte w) => w is WExtend or WFormat or WZWJ;

    static bool IsAHLetter(byte w) => w is WALetter or WHebrew;

    static bool IsMidLetterQ(byte w) => w is WMidLetter or WMidNumLet or WSingleQuote;

    static bool IsMidNumQ(byte w) => w is WMidNum or WMidNumLet or WSingleQuote;

    /// <summary>
    /// The effective unit ending before <paramref name="end"/> under WB4: the character before a run of Extend, Format
    /// and ZWJ, which it absorbs; the run itself (as Extend) where nothing absorbs it (the text's start, a line break).
    /// Returns the unit's start and its value; -1 at the text's start.
    /// </summary>
    static (int Start, byte Value) WordUnitBefore(string text, int end)
    {
        if (end <= 0)
            return (-1, WOther);
        int i = Before(text, end);
        byte w = Word.Of(At(text, i));
        if (!IsWordIgnored(w))
            return (i, w);
        int run = i;
        while (run > 0)
        {
            int j = Before(text, run);
            byte v = Word.Of(At(text, j));
            if (IsWordIgnored(v))
            {
                run = j;
                continue;
            }
            return v is WCR or WLF or WNewline ? (run, WExtend) : (j, v);
        }
        return (0, WExtend);
    }

    /// <summary>The effective unit starting at <paramref name="start"/> (its trailing Extend, Format and ZWJ skipped): its value and the index after it.</summary>
    static (byte Value, int End) WordUnitAt(string text, int start)
    {
        if (start >= text.Length)
            return (WOther, -1);
        byte w = Word.Of(At(text, start));
        int end = After(text, start);
        if (w is WCR or WLF or WNewline)
            return (w, end);
        while (end < text.Length && IsWordIgnored(Word.Of(At(text, end))))
            end = After(text, end);
        return (w, end);
    }

    static bool IsWordBoundary(string text, int p)
    {
        int bi = Before(text, p);
        int bc = At(text, bi), ac = At(text, p);
        byte b = Word.Of(bc), a = Word.Of(ac);
        if (b == WCR && a == WLF)
            return false;                                                    // WB3
        if (b is WCR or WLF or WNewline || a is WCR or WLF or WNewline)
            return true;                                                     // WB3a, WB3b
        if (b == WZWJ && ExtPict.Contains(ac))
            return false;                                                    // WB3c
        if (b == WWSegSpace && a == WWSegSpace)
            return false;                                                    // WB3d
        if (IsWordIgnored(a))
            return false;                                                    // WB4
        var (prevStart, prev) = WordUnitBefore(text, p);
        var (after, afterEnd) = WordUnitAt(text, p);
        byte next = WordUnitAt(text, afterEnd).Value;
        byte prevPrev = WordUnitBefore(text, prevStart).Value;
        if (IsAHLetter(prev) && IsAHLetter(after))
            return false;                                                    // WB5
        if (IsAHLetter(prev) && IsMidLetterQ(after) && IsAHLetter(next))
            return false;                                                    // WB6
        if (IsAHLetter(prevPrev) && IsMidLetterQ(prev) && IsAHLetter(after))
            return false;                                                    // WB7
        if (prev == WHebrew && after == WSingleQuote)
            return false;                                                    // WB7a
        if (prev == WHebrew && after == WDoubleQuote && next == WHebrew)
            return false;                                                    // WB7b
        if (prevPrev == WHebrew && prev == WDoubleQuote && after == WHebrew)
            return false;                                                    // WB7c
        if ((prev == WNumeric || IsAHLetter(prev)) && after == WNumeric || prev == WNumeric && IsAHLetter(after))
            return false;                                                    // WB8, WB9, WB10
        if (prevPrev == WNumeric && IsMidNumQ(prev) && after == WNumeric)
            return false;                                                    // WB11
        if (prev == WNumeric && IsMidNumQ(after) && next == WNumeric)
            return false;                                                    // WB12
        if (prev == WKatakana && after == WKatakana)
            return false;                                                    // WB13
        if ((IsAHLetter(prev) || prev is WNumeric or WKatakana or WExtendNumLet) && after == WExtendNumLet)
            return false;                                                    // WB13a
        if (prev == WExtendNumLet && (IsAHLetter(after) || after is WNumeric or WKatakana))
            return false;                                                    // WB13b
        if (prev == WRI && after == WRI)
        {
            // WB15, WB16: regional indicators pair up from the run's start.
            int count = 0;
            for (var (s, v) = (prevStart, prev); v == WRI; (s, v) = WordUnitBefore(text, s))
                count++;
            return count % 2 == 0;
        }
        return true;                                                         // WB999
    }

    // ---- sentences (UAX #29 §5.1)

    static bool IsParaSep(byte s) => s is SSep or SCR or SLF;

    static bool IsSATerm(byte s) => s is SSTerm or SATerm;

    /// <summary>The effective unit ending before <paramref name="end"/> under SB5 (Extend and Format absorbed), as <see cref="WordUnitBefore"/>.</summary>
    static (int Start, byte Value) SentenceUnitBefore(string text, int end)
    {
        if (end <= 0)
            return (-1, SOther);
        int i = Before(text, end);
        byte s = Sentence.Of(At(text, i));
        if (s is not (SExtend or SFormat))
            return (i, s);
        int run = i;
        while (run > 0)
        {
            int j = Before(text, run);
            byte v = Sentence.Of(At(text, j));
            if (v is SExtend or SFormat)
            {
                run = j;
                continue;
            }
            return IsParaSep(v) ? (run, SExtend) : (j, v);
        }
        return (0, SExtend);
    }

    static bool IsSentenceBoundary(string text, int p)
    {
        byte b = Sentence.Of(At(text, Before(text, p))), a = Sentence.Of(At(text, p));
        if (b == SCR && a == SLF)
            return false;                                                    // SB3
        if (IsParaSep(b))
            return true;                                                     // SB4
        if (a is SExtend or SFormat)
            return false;                                                    // SB5
        var (prevStart, prev) = SentenceUnitBefore(text, p);
        if (prev == SATerm && a == SNumeric)
            return false;                                                    // SB6
        if (prev == SATerm && a == SUpper && SentenceUnitBefore(text, prevStart).Value is SUpper or SLower)
            return false;                                                    // SB7
        // SATerm Close* Sp* before the position.
        var (start, value) = (prevStart, prev);
        bool spaces = false;
        while (value == SSp)
        {
            spaces = true;
            (start, value) = SentenceUnitBefore(text, start);
        }
        while (value == SClose)
            (start, value) = SentenceUnitBefore(text, start);
        if (!IsSATerm(value))
            return false;                                                    // SB998
        if (value == SATerm)
        {
            // SB8: ATerm Close* Sp* × ( ¬(OLetter | Upper | Lower | ParaSep | SATerm) )* Lower
            for (int i = p; i < text.Length; i = After(text, i))
            {
                byte s = Sentence.Of(At(text, i));
                if (s == SLower)
                    return false;
                if (s is SOLetter or SUpper || IsParaSep(s) || IsSATerm(s))
                    break;
            }
        }
        if (a is SSContinue || IsSATerm(a))
            return false;                                                    // SB8a
        if (!spaces && (a is SClose or SSp || IsParaSep(a)))
            return false;                                                    // SB9
        if (a == SSp || IsParaSep(a))
            return false;                                                    // SB10
        return true;                                                         // SB11
    }
}
