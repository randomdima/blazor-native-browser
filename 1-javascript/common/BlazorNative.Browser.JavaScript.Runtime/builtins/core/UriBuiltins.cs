using System.Text;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>The URI handling functions (ECMA-262 §19.2.6): Encode and Decode over UTF-8.</summary>
static class UriBuiltins
{
    const string Unreserved = "-_.!~*'()";
    const string Reserved = ";/?:@&=+$,#";

    public static void Install(Realm r)
    {
        var g = r.GlobalObject;
        r.Method(g, "encodeURI", 1, (_, a) => Encode(Conversions.ToString(Arg(a, 0)), Reserved));
        r.Method(g, "encodeURIComponent", 1, (_, a) => Encode(Conversions.ToString(Arg(a, 0)), ""));
        r.Method(g, "decodeURI", 1, (_, a) => Decode(Conversions.ToString(Arg(a, 0)), Reserved));
        r.Method(g, "decodeURIComponent", 1, (_, a) => Decode(Conversions.ToString(Arg(a, 0)), ""));
    }

    static string Encode(string s, string extraUnescaped)
    {
        var sb = new StringBuilder(s.Length);
        Span<byte> utf8 = stackalloc byte[4];
        for (int k = 0; k < s.Length; k++)
        {
            char c = s[k];
            if (char.IsAsciiLetterOrDigit(c) || Unreserved.Contains(c) || extraUnescaped.Contains(c))
            {
                sb.Append(c);
                continue;
            }
            int cp = c;
            if (char.IsSurrogate(c))
            {
                if (!char.IsHighSurrogate(c) || k + 1 >= s.Length || !char.IsLowSurrogate(s[k + 1]))
                    throw JsException.URIError("URI malformed");
                cp = char.ConvertToUtf32(c, s[++k]);
            }
            int n = new Rune(cp).EncodeToUtf8(utf8);
            for (int i = 0; i < n; i++)
                sb.Append('%').Append("0123456789ABCDEF"[utf8[i] >> 4]).Append("0123456789ABCDEF"[utf8[i] & 15]);
        }
        return sb.ToString();
    }

    static string Decode(string s, string preserveEscaped)
    {
        var sb = new StringBuilder(s.Length);
        Span<byte> octets = stackalloc byte[4];
        for (int k = 0; k < s.Length; k++)
        {
            char c = s[k];
            if (c != '%')
            {
                sb.Append(c);
                continue;
            }
            int start = k;
            int b = Octet(s, k);
            k += 2;
            if (b < 0x80)
            {
                if (preserveEscaped.Contains((char)b))
                    sb.Append(s, start, 3);
                else
                    sb.Append((char)b);
                continue;
            }
            int n = b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : b >= 0xC0 ? 2 : 1;
            if (n == 1 || b >= 0xF8)
                throw JsException.URIError("URI malformed");
            octets[0] = (byte)b;
            for (int j = 1; j < n; j++)
            {
                k++;
                if (k >= s.Length || s[k] != '%')
                    throw JsException.URIError("URI malformed");
                octets[j] = (byte)Octet(s, k);
                k += 2;
            }
            if (Rune.DecodeFromUtf8(octets[..n], out var rune, out int consumed) != System.Buffers.OperationStatus.Done || consumed != n)
                throw JsException.URIError("URI malformed");
            sb.Append(rune.ToString());
        }
        return sb.ToString();
    }

    /// <summary>The byte of the escape <c>%XX</c> at <paramref name="k"/>.</summary>
    static int Octet(string s, int k)
    {
        int b = k + 2 < s.Length ? AnnexB.Hex(s, k + 1, 2) : -1;
        return b >= 0 ? b : throw JsException.URIError("URI malformed");
    }
}
