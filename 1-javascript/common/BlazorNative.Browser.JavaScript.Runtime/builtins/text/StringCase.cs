using System.Globalization;
using System.Text;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Full Unicode case mapping for <c>toUpperCase</c> and <c>toLowerCase</c> (ECMA-262 §22.1.3.28 and .30): .NET's
/// invariant mapping is the simple one-to-one mapping, so the unconditional one-to-many mappings of SpecialCasing.txt and
/// the Final_Sigma condition are added here (Unicode §3.13, Default Case Algorithms).</summary>
static class StringCase
{
    /// <summary>SpecialCasing.txt's unconditional upper-case mappings that differ from the simple ones: code, then the
    /// mapping, in UTF-16 hex.</summary>
    const string SpecialUpperData =
        "00DF:00530053 FB00:00460046 FB01:00460049 FB02:0046004C FB03:004600460049 FB04:00460046004C FB05:00530054 " +
        "FB06:00530054 0587:05350552 FB13:05440546 FB14:05440535 FB15:0544053B FB16:054E0546 FB17:0544053D " +
        "0149:02BC004E 0390:039903080301 03B0:03A503080301 01F0:004A030C 1E96:00480331 1E97:00540308 1E98:0057030A " +
        "1E99:0059030A 1E9A:004102BE 1F50:03A50313 1F52:03A503130300 1F54:03A503130301 1F56:03A503130342 " +
        "1FB6:03910342 1FC6:03970342 1FD2:039903080300 1FD3:039903080301 1FD6:03990342 1FD7:039903080342 " +
        "1FE2:03A503080300 1FE3:03A503080301 1FE4:03A10313 1FE6:03A50342 1FE7:03A503080342 1FF6:03A90342 " +
        "1F80:1F080399 1F81:1F090399 1F82:1F0A0399 1F83:1F0B0399 1F84:1F0C0399 1F85:1F0D0399 1F86:1F0E0399 " +
        "1F87:1F0F0399 1F88:1F080399 1F89:1F090399 1F8A:1F0A0399 1F8B:1F0B0399 1F8C:1F0C0399 1F8D:1F0D0399 " +
        "1F8E:1F0E0399 1F8F:1F0F0399 1F90:1F280399 1F91:1F290399 1F92:1F2A0399 1F93:1F2B0399 1F94:1F2C0399 " +
        "1F95:1F2D0399 1F96:1F2E0399 1F97:1F2F0399 1F98:1F280399 1F99:1F290399 1F9A:1F2A0399 1F9B:1F2B0399 " +
        "1F9C:1F2C0399 1F9D:1F2D0399 1F9E:1F2E0399 1F9F:1F2F0399 1FA0:1F680399 1FA1:1F690399 1FA2:1F6A0399 " +
        "1FA3:1F6B0399 1FA4:1F6C0399 1FA5:1F6D0399 1FA6:1F6E0399 1FA7:1F6F0399 1FA8:1F680399 1FA9:1F690399 " +
        "1FAA:1F6A0399 1FAB:1F6B0399 1FAC:1F6C0399 1FAD:1F6D0399 1FAE:1F6E0399 1FAF:1F6F0399 1FB3:03910399 " +
        "1FBC:03910399 1FC3:03970399 1FCC:03970399 1FF3:03A90399 1FFC:03A90399 1FB2:1FBA0399 1FB4:03860399 " +
        "1FC2:1FCA0399 1FC4:03890399 1FF2:1FFA0399 1FF4:038F0399 1FB7:039103420399 1FC7:039703420399 " +
        "1FF7:03A903420399 ";

    static readonly Dictionary<char, string> SpecialUpper = ParseSpecialUpper();

    static Dictionary<char, string> ParseSpecialUpper()
    {
        var table = new Dictionary<char, string>();
        foreach (string entry in SpecialUpperData.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var mapping = new StringBuilder();
            for (int i = 5; i < entry.Length; i += 4)
                mapping.Append((char)int.Parse(entry.AsSpan(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            table[(char)int.Parse(entry.AsSpan(0, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture)] = mapping.ToString();
        }
        return table;
    }

    public static string ToUpper(string s)
    {
        string upper = s.ToUpperInvariant();
        int i = 0;
        while (i < s.Length && !SpecialUpper.ContainsKey(s[i]))
            i++;
        if (i == s.Length)
            return upper;
        // The simple mapping keeps lengths, so upper[k] is s[k] mapped.
        var sb = new StringBuilder(s.Length + 8);
        sb.Append(upper, 0, i);
        for (; i < s.Length; i++)
        {
            if (SpecialUpper.TryGetValue(s[i], out var mapping))
                sb.Append(mapping);
            else
                sb.Append(upper[i]);
        }
        return sb.ToString();
    }

    public static string ToLower(string s)
    {
        string lower = s.ToLowerInvariant();
        if (s.AsSpan().IndexOfAny('İ', 'Σ') < 0)
            return lower;
        var sb = new StringBuilder(s.Length + 4);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == 'İ')
                sb.Append("i̇");
            else if (c == 'Σ')
                sb.Append(IsFinalSigma(s, i) ? 'ς' : 'σ');
            else
                sb.Append(lower[i]);
        }
        return sb.ToString();
    }

    /// <summary>Final_Sigma: a cased letter and any case-ignorables before, no case-ignorables then a cased letter after.</summary>
    static bool IsFinalSigma(string s, int at)
    {
        int i = at;
        int cp = 0;
        while (i > 0)
        {
            cp = CodePointBefore(s, i, out int width);
            i -= width;
            if (!IsCaseIgnorable(cp))
                break;
            cp = -1;
        }
        if (cp < 0 || i == at || !IsCased(cp))
            return false;
        for (int j = at + 1; j < s.Length;)
        {
            int next = CodePointAt(s, j, out int width);
            j += width;
            if (!IsCaseIgnorable(next))
                return !IsCased(next);
        }
        return true;
    }

    static int CodePointBefore(string s, int i, out int width)
    {
        if (i >= 2 && char.IsLowSurrogate(s[i - 1]) && char.IsHighSurrogate(s[i - 2]))
        {
            width = 2;
            return char.ConvertToUtf32(s[i - 2], s[i - 1]);
        }
        width = 1;
        return s[i - 1];
    }

    static int CodePointAt(string s, int i, out int width)
    {
        if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
        {
            width = 2;
            return char.ConvertToUtf32(s[i], s[i + 1]);
        }
        width = 1;
        return s[i];
    }

    /// <summary>Cased: Lu, Ll, Lt, Other_Uppercase or Other_Lowercase (approximated by the letters and symbols that have a case mapping).</summary>
    static bool IsCased(int cp)
    {
        var category = CharUnicodeInfo.GetUnicodeCategory(cp);
        if (category is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter)
            return true;
        // Other_Lowercase and Other_Uppercase: ordinal indicators, modifier letters, YPOGEGRAMMENI, Roman numerals, circled letters.
        return cp is 0xAA or 0xBA or >= 0x2B0 and <= 0x2B8 or 0x2C0 or 0x2C1 or >= 0x2E0 and <= 0x2E4 or 0x345 or 0x37A
            or >= 0x1D2C and <= 0x1D6A or 0x1D78 or >= 0x1D9B and <= 0x1DBF or 0x2071 or 0x207F or >= 0x2090 and <= 0x209C
            or >= 0x2160 and <= 0x217F or >= 0x24B6 and <= 0x24E9 or >= 0x2C7C and <= 0x2C7D or >= 0xA69C and <= 0xA69D
            or 0xA770 or >= 0xA7F8 and <= 0xA7F9 or >= 0xAB5C and <= 0xAB5F;
    }

    /// <summary>Case_Ignorable: Mn, Me, Cf, Lm, Sk, and Word_Break's MidLetter, MidNumLet and Single_Quote.</summary>
    static bool IsCaseIgnorable(int cp)
    {
        if (cp is '\'' or '.' or ':' or '^' or '`' or 0xA8 or 0xAD or 0xAF or 0xB4 or 0xB7 or 0xB8 or 0x387 or 0x5F4
            or 0x2018 or 0x2019 or 0x2024 or 0x2027 or 0xFE13 or 0xFE52 or 0xFE55 or 0xFF07 or 0xFF0E or 0xFF1A)
            return true;
        return CharUnicodeInfo.GetUnicodeCategory(cp) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark
            or UnicodeCategory.Format or UnicodeCategory.ModifierLetter or UnicodeCategory.ModifierSymbol;
    }
}
