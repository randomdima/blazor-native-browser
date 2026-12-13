using System.Globalization;
using System.Runtime.CompilerServices;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// Reflected attributes (HTML §2.6.1): an IDL attribute read from and written to a content attribute. A name that is one
/// of the engine's constant atoms (shared by every atom table, Browser-Requirements WR43) is read by atom; any other by
/// its name in the element's document.
/// </summary>
public static class Reflection
{
    private static readonly AtomTable Seed = new AtomTable();
    private static readonly int Constants = Seed.Count;

    /// <summary>The constant atom of <paramref name="name"/>, or -1: read once into each binding's static field.</summary>
    public static int Constant(string name)
    {
        lock (Seed)
        {
            int atom = Seed.Find(name);
            return atom >= 0 && atom < Constants ? atom : -1;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string Get(Element e, int atom, string name) => atom >= 0 ? e.GetAttribute(atom) : e.GetAttribute(name);

    private static void Set(Element e, int atom, string name, string value)
    {
        if (atom >= 0)
            Mutations.SetAttribute(e, atom, value);
        else
            Mutations.SetAttribute(e, name, value);
        FormControlsImpl.AttributeChanged(e, name);
    }

    private static void Remove(Element e, int atom, string name)
    {
        if (atom >= 0)
            Mutations.RemoveAttribute(e, atom);
        else
            Mutations.RemoveAttribute(e, name);
        FormControlsImpl.AttributeChanged(e, name);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string GetString(Element e, int atom, string name) => Get(e, atom, name) ?? "";

    public static void SetString(Element e, int atom, string name, string value) => Set(e, atom, name, value);

    public static string GetNullable(Element e, int atom, string name) => Get(e, atom, name);

    public static void SetNullable(Element e, int atom, string name, string value)
    {
        if (value == null)
            Remove(e, atom, name);
        else
            Set(e, atom, name, value);
    }

    public static bool Has(Element e, int atom, string name) => Get(e, atom, name) != null;

    public static void SetBool(Element e, int atom, string name, bool on)
    {
        if (on)
            Set(e, atom, name, "");
        else
            Remove(e, atom, name);
    }

    /// <summary>A long (§2.6.1): the rules for parsing integers, else the default.</summary>
    public static int GetLong(Element e, int atom, string name, int fallback) => Parsing.Integer(Get(e, atom, name)) ?? fallback;

    public static void SetLong(Element e, int atom, string name, int value) => Set(e, atom, name, value.ToString(CultureInfo.InvariantCulture));

    public static uint GetUnsignedLong(Element e, int atom, string name, uint fallback, bool positive)
    {
        int? value = Parsing.Integer(Get(e, atom, name));
        return value is int v && v >= (positive ? 1 : 0) ? (uint)v : fallback;
    }

    public static void SetUnsignedLong(Element e, int atom, string name, uint value, uint fallback, bool positive)
    {
        if (value > int.MaxValue || positive && value == 0)
            value = fallback;
        Set(e, atom, name, value.ToString(CultureInfo.InvariantCulture));
    }

    public static double GetDouble(Element e, int atom, string name, double fallback)
        => double.TryParse(Get(e, atom, name), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? d : fallback;

    public static void SetDouble(Element e, int atom, string name, double value) => Set(e, atom, name, BlazorNative.Browser.JavaScript.Conversions.NumberToString(value));

    /// <summary>A URL reflected ([ReflectURL]): the attribute resolved against the document's base URL, else as written.</summary>
    public static string GetUrl(DomRealm dom, Element e, int atom, string name)
    {
        string value = Get(e, atom, name);
        if (value == null)
            return "";
        return Uri.TryCreate(dom.BaseUrl(e.Document), value.Trim(), out Uri url) ? url.AbsoluteUri : value;
    }
}

/// <summary>HTML's microsyntaxes the bindings read (§2.3.4).</summary>
public static class Parsing
{
    /// <summary>The rules for parsing integers: leading white space, a sign, digits; null when there are none.</summary>
    public static int? Integer(string s)
    {
        if (s == null)
            return null;
        int i = 0;
        while (i < s.Length && Ascii.IsSpace(s[i]))
            i++;
        bool negative = false;
        if (i < s.Length && (s[i] == '-' || s[i] == '+'))
            negative = s[i++] == '-';
        long value = 0;
        int start = i;
        while (i < s.Length && s[i] is >= '0' and <= '9')
        {
            value = value * 10 + (s[i++] - '0');
            if (value > int.MaxValue + 1L)
                return null;
        }
        if (i == start)
            return null;
        value = negative ? -value : value;
        return value is >= int.MinValue and <= int.MaxValue ? (int)value : null;
    }
}

/// <summary>Infra's ASCII helpers (§4.5, §4.6): white space and case mapping of ASCII letters only.</summary>
public static class Ascii
{
    public static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\f' or '\r';

    /// <summary>ASCII whitespace (Infra §4.6), for trimming.</summary>
    public static readonly char[] WhiteSpace = [' ', '\t', '\n', '\f', '\r'];

    public static string Lower(string s)
    {
        foreach (char c in s)
        {
            if (c is >= 'A' and <= 'Z')
                return string.Create(s.Length, s, static (span, source) =>
                {
                    for (int i = 0; i < source.Length; i++)
                        span[i] = source[i] is >= 'A' and <= 'Z' ? (char)(source[i] + 32) : source[i];
                });
        }
        return s;
    }

    public static string Upper(string s)
    {
        foreach (char c in s)
        {
            if (c is >= 'a' and <= 'z')
                return string.Create(s.Length, s, static (span, source) =>
                {
                    for (int i = 0; i < source.Length; i++)
                        span[i] = source[i] is >= 'a' and <= 'z' ? (char)(source[i] - 32) : source[i];
                });
        }
        return s;
    }

    /// <summary>The tokens of an ordered set (§4.10): split on ASCII white space, repeats dropped.</summary>
    public static List<string> Tokens(string value)
    {
        var tokens = new List<string>();
        if (value == null)
            return tokens;
        foreach (string token in value.Split((char[])[' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!tokens.Contains(token))
                tokens.Add(token);
        }
        return tokens;
    }
}
