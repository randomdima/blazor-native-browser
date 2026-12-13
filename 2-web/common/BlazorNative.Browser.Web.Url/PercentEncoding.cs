// Ported from whatwg-url (lib/percent-encoding.js, lib/urlencoded.js, lib/infra.js), MIT, Copyright (c) Sebastian Mayr;
// the notice is in THIRD-PARTY-NOTICES.md.
using System.Text;

namespace BlazorNative.Browser.Web.Url;

/// <summary>The URL Standard's percent-encode sets (§1.3), each a predicate over a UTF-8 byte.</summary>
public enum PercentEncodeSet
{
    C0Control,
    Fragment,
    Query,
    SpecialQuery,
    Path,
    Userinfo,
    Component,

    /// <summary>The application/x-www-form-urlencoded percent-encode set.</summary>
    UrlEncoded,
}

/// <summary>Percent-encoding and -decoding (URL Standard §1.3), over UTF-8.</summary>
public static class PercentEncoding
{
    internal static bool IsAsciiDigit(int c) => c is >= '0' and <= '9';
    internal static bool IsAsciiAlpha(int c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
    internal static bool IsAsciiAlphanumeric(int c) => IsAsciiDigit(c) || IsAsciiAlpha(c);
    internal static bool IsAsciiHex(int c) => IsAsciiDigit(c) || c is >= 'A' and <= 'F' or >= 'a' and <= 'f';
    internal static bool IsNoncharacter(int c) => c is >= 0xFDD0 and <= 0xFDEF || (c & 0xFFFE) == 0xFFFE && c <= 0x10FFFF;

    /// <summary>Whether <paramref name="b"/> (a byte of the UTF-8 encoding) is in <paramref name="set"/>.</summary>
    public static bool InSet(int b, PercentEncodeSet set)
    {
        if (b <= 0x1F || b > 0x7E)
            return true;
        switch (set)
        {
            case PercentEncodeSet.C0Control:
                return false;
            case PercentEncodeSet.Fragment:
                return b is ' ' or '"' or '<' or '>' or '`';
        }
        bool query = b is ' ' or '"' or '#' or '<' or '>';
        if (set == PercentEncodeSet.Query)
            return query;
        if (set == PercentEncodeSet.SpecialQuery)
            return query || b == '\'';
        bool path = query || b is '?' or '`' or '{' or '}' or '^';
        if (set == PercentEncodeSet.Path)
            return path;
        bool userinfo = path || b is '/' or ':' or ';' or '=' or '@' or '[' or '\\' or ']' or '|';
        if (set == PercentEncodeSet.Userinfo)
            return userinfo;
        bool component = userinfo || b is '$' or '%' or '&' or '+' or ',';
        if (set == PercentEncodeSet.Component)
            return component;
        return component || b is '!' or '\'' or '(' or ')' or '~';
    }

    /// <summary>"UTF-8 percent-encode" a code point (§1.3).</summary>
    public static void Append(StringBuilder output, int codePoint, PercentEncodeSet set)
    {
        Span<byte> bytes = stackalloc byte[4];
        int n = Utf8(codePoint, bytes);
        for (int i = 0; i < n; i++)
        {
            if (InSet(bytes[i], set))
                output.Append('%').Append(Hex[bytes[i] >> 4]).Append(Hex[bytes[i] & 15]);
            else
                output.Append((char)bytes[i]);
        }
    }

    private const string Hex = "0123456789ABCDEF";

    /// <summary>A lone surrogate is encoded as U+FFFD, as the standard's UTF-8 encode does.</summary>
    private static int Utf8(int c, Span<byte> bytes)
    {
        if (c is >= 0xD800 and <= 0xDFFF)
            c = 0xFFFD;
        return new Rune(c).EncodeToUtf8(bytes);
    }

    /// <summary>"String UTF-8 percent-encode" (§1.3), a space as <c>+</c> with <paramref name="spaceAsPlus"/>.</summary>
    public static string Encode(string input, PercentEncodeSet set, bool spaceAsPlus = false)
    {
        var output = new StringBuilder(input.Length);
        foreach (int c in CodePoints(input))
        {
            if (spaceAsPlus && c == ' ')
                output.Append('+');
            else
                Append(output, c, set);
        }
        return output.ToString();
    }

    /// <summary>"Percent-decode" a byte sequence (§1.3).</summary>
    public static byte[] DecodeBytes(ReadOnlySpan<byte> input)
    {
        var output = new byte[input.Length];
        int n = 0;
        for (int i = 0; i < input.Length; i++)
        {
            byte b = input[i];
            if (b == '%' && i + 2 < input.Length && IsAsciiHex(input[i + 1]) && IsAsciiHex(input[i + 2]))
            {
                output[n++] = (byte)(HexValue(input[i + 1]) * 16 + HexValue(input[i + 2]));
                i += 2;
            }
            else
                output[n++] = b;
        }
        return output[..n];
    }

    private static int HexValue(int c) => c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;

    /// <summary>"String percent-decode" (§1.3): the string's UTF-8 bytes percent-decoded.</summary>
    public static byte[] DecodeString(string input) => DecodeBytes(Encoding.UTF8.GetBytes(input));

    /// <summary>"UTF-8 decode without BOM" (Encoding Standard §6): invalid bytes as U+FFFD.</summary>
    public static string Utf8DecodeWithoutBom(ReadOnlySpan<byte> bytes) => Utf8NoBom.GetString(bytes);

    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    /// <summary>A string's code points; a lone surrogate is a code point of its own.</summary>
    public static int[] CodePoints(string s)
    {
        var list = new List<int>(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                list.Add(char.ConvertToUtf32(c, s[i + 1]));
                i++;
            }
            else
                list.Add(c);
        }
        return [.. list];
    }

    internal static string FromCodePoint(int c) => c is >= 0xD800 and <= 0xDFFF ? ((char)c).ToString() : char.ConvertFromUtf32(c);
}

/// <summary>application/x-www-form-urlencoded (URL Standard §5): its parser and serializer, UTF-8 only.</summary>
public static class UrlEncoded
{
    /// <summary>The application/x-www-form-urlencoded parser (§5.1) over a string's UTF-8 bytes.</summary>
    public static List<KeyValuePair<string, string>> Parse(string input)
    {
        var output = new List<KeyValuePair<string, string>>();
        byte[] bytes = Encoding.UTF8.GetBytes(input);
        int start = 0;
        while (start <= bytes.Length)
        {
            int end = Array.IndexOf(bytes, (byte)'&', start);
            if (end < 0)
                end = bytes.Length;
            if (end > start)
            {
                Span<byte> sequence = bytes.AsSpan(start, end - start).ToArray();
                sequence.Replace((byte)'+', (byte)' ');
                int equal = sequence.IndexOf((byte)'=');
                ReadOnlySpan<byte> name = equal >= 0 ? sequence[..equal] : sequence;
                ReadOnlySpan<byte> value = equal >= 0 ? sequence[(equal + 1)..] : [];
                output.Add(new KeyValuePair<string, string>(
                    PercentEncoding.Utf8DecodeWithoutBom(PercentEncoding.DecodeBytes(name)),
                    PercentEncoding.Utf8DecodeWithoutBom(PercentEncoding.DecodeBytes(value))));
            }
            start = end + 1;
        }
        return output;
    }

    /// <summary>The application/x-www-form-urlencoded serializer (§5.2).</summary>
    public static string Serialize(IEnumerable<KeyValuePair<string, string>> tuples)
    {
        var output = new StringBuilder();
        foreach ((string name, string value) in tuples)
        {
            if (output.Length > 0)
                output.Append('&');
            output.Append(PercentEncoding.Encode(name, PercentEncodeSet.UrlEncoded, spaceAsPlus: true)).Append('=')
                .Append(PercentEncoding.Encode(value, PercentEncodeSet.UrlEncoded, spaceAsPlus: true));
        }
        return output.ToString();
    }
}
