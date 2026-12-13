// Ported from whatwg-url (lib/url-state-machine.js, lib/url-miscellaneous.js), MIT, Copyright (c) Sebastian Mayr; the
// notice is in THIRD-PARTY-NOTICES.md.
using System.Globalization;
using System.Text;

namespace BlazorNative.Browser.Web.Url;

/// <summary>
/// Hosts (URL Standard §3): a domain or opaque host (a <see cref="string"/>), an IPv4 address (a <see cref="uint"/>) or an
/// IPv6 address (eight <see cref="ushort"/>s); parsed and serialized.
/// </summary>
public static class Hosts
{
    /// <summary>The domain to ASCII step (§3.5) through .NET's <see cref="IdnMapping"/> (UTS 46 by ICU where available).</summary>
    private static readonly IdnMapping Idn = new IdnMapping { AllowUnassigned = true, UseStd3AsciiRules = false };

    /// <summary>The host parser (§3.5); null for failure. <paramref name="opaque"/> for a URL that is not special.</summary>
    public static object Parse(string input, bool opaque)
    {
        if (input.StartsWith('['))
            return input.EndsWith(']') ? ParseIPv6(PercentEncoding.CodePoints(input[1..^1])) : null;
        if (opaque)
            return ParseOpaque(input);
        string domain = PercentEncoding.Utf8DecodeWithoutBom(PercentEncoding.DecodeString(input));
        string ascii = DomainToAscii(domain);
        if (ascii == null)
            return null;
        return EndsInANumber(ascii) ? ParseIPv4(ascii) : ascii;
    }

    private static string DomainToAscii(string domain)
    {
        string result;
        if (domain.All(char.IsAscii))
            result = domain.ToLowerInvariant();
        else
        {
            try
            {
                result = Idn.GetAscii(domain);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
        if (result.Length == 0 || result.Any(c => IsForbiddenHost(c) || c <= 0x1F || c == '%' || c == 0x7F))
            return null;
        return result;
    }

    internal static bool IsForbiddenHost(int c) => c is 0 or 0x09 or 0x0A or 0x0D or ' ' or '#' or '/' or ':' or '<' or '>' or '?' or '@' or '[' or '\\' or ']' or '^' or '|';

    private static object ParseOpaque(string input)
    {
        int[] codePoints = PercentEncoding.CodePoints(input);
        if (codePoints.Any(IsForbiddenHost))
            return null;
        var output = new StringBuilder();
        foreach (int c in codePoints)
            PercentEncoding.Append(output, c, PercentEncodeSet.C0Control);
        return output.ToString();
    }

    private static bool EndsInANumber(string input)
    {
        List<string> parts = [.. input.Split('.')];
        if (parts[^1].Length == 0)
        {
            if (parts.Count == 1)
                return false;
            parts.RemoveAt(parts.Count - 1);
        }
        string last = parts[^1];
        return last.Length > 0 && last.All(char.IsAsciiDigit) || ParseIPv4Number(last) != null;
    }

    private static double? ParseIPv4Number(string input)
    {
        if (input.Length == 0)
            return null;
        int radix = 10;
        if (input.Length >= 2 && input[0] == '0' && (input[1] | 0x20) == 'x')
        {
            input = input[2..];
            radix = 16;
        }
        else if (input.Length >= 2 && input[0] == '0')
        {
            input = input[1..];
            radix = 8;
        }
        if (input.Length == 0)
            return 0;
        double value = 0;
        foreach (char c in input)
        {
            int digit = radix == 16 && PercentEncoding.IsAsciiHex(c) ? (c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10)
                : PercentEncoding.IsAsciiDigit(c) && c - '0' < radix ? c - '0' : -1;
            if (digit < 0)
                return null;
            value = value * radix + digit;
        }
        return value;
    }

    private static object ParseIPv4(string input)
    {
        List<string> parts = [.. input.Split('.')];
        if (parts[^1].Length == 0 && parts.Count > 1)
            parts.RemoveAt(parts.Count - 1);
        if (parts.Count > 4)
            return null;
        var numbers = new List<double>();
        foreach (string part in parts)
        {
            if (ParseIPv4Number(part) is not double n)
                return null;
            numbers.Add(n);
        }
        for (int i = 0; i < numbers.Count - 1; i++)
        {
            if (numbers[i] > 255)
                return null;
        }
        if (numbers[^1] >= Math.Pow(256, 5 - numbers.Count))
            return null;
        double ipv4 = numbers[^1];
        for (int i = 0; i < numbers.Count - 1; i++)
            ipv4 += numbers[i] * Math.Pow(256, 3 - i);
        return (uint)ipv4;
    }

    private static object ParseIPv6(int[] input)
    {
        var address = new ushort[8];
        int pieceIndex = 0, pointer = 0;
        int? compress = null;
        int At(int i) => i < input.Length ? input[i] : -1;
        if (At(pointer) == ':')
        {
            if (At(pointer + 1) != ':')
                return null;
            pointer += 2;
            compress = ++pieceIndex;
        }
        while (At(pointer) != -1)
        {
            if (pieceIndex == 8)
                return null;
            if (At(pointer) == ':')
            {
                if (compress != null)
                    return null;
                pointer++;
                compress = ++pieceIndex;
                continue;
            }
            int value = 0, length = 0;
            while (length < 4 && PercentEncoding.IsAsciiHex(At(pointer)))
            {
                int c = At(pointer);
                value = value * 16 + (c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10);
                pointer++;
                length++;
            }
            if (At(pointer) == '.')
            {
                if (length == 0)
                    return null;
                pointer -= length;
                if (pieceIndex > 6)
                    return null;
                int numbersSeen = 0;
                while (At(pointer) != -1)
                {
                    int? piece = null;
                    if (numbersSeen > 0)
                    {
                        if (At(pointer) == '.' && numbersSeen < 4)
                            pointer++;
                        else
                            return null;
                    }
                    if (!PercentEncoding.IsAsciiDigit(At(pointer)))
                        return null;
                    while (PercentEncoding.IsAsciiDigit(At(pointer)))
                    {
                        int number = At(pointer) - '0';
                        if (piece == null)
                            piece = number;
                        else if (piece == 0)
                            return null;
                        else
                            piece = piece * 10 + number;
                        if (piece > 255)
                            return null;
                        pointer++;
                    }
                    address[pieceIndex] = (ushort)(address[pieceIndex] * 0x100 + piece.Value);
                    numbersSeen++;
                    if (numbersSeen is 2 or 4)
                        pieceIndex++;
                }
                if (numbersSeen != 4)
                    return null;
                break;
            }
            if (At(pointer) == ':')
            {
                pointer++;
                if (At(pointer) == -1)
                    return null;
            }
            else if (At(pointer) != -1)
                return null;
            address[pieceIndex++] = (ushort)value;
        }
        if (compress is int start)
        {
            int swaps = pieceIndex - start;
            pieceIndex = 7;
            while (pieceIndex != 0 && swaps > 0)
            {
                (address[start + swaps - 1], address[pieceIndex]) = (address[pieceIndex], address[start + swaps - 1]);
                pieceIndex--;
                swaps--;
            }
        }
        else if (pieceIndex != 8)
            return null;
        return address;
    }

    /// <summary>The host serializer (§3.6).</summary>
    public static string Serialize(object host) => host switch
    {
        uint ipv4 => $"{ipv4 >> 24}.{(ipv4 >> 16) & 255}.{(ipv4 >> 8) & 255}.{ipv4 & 255}",
        ushort[] ipv6 => "[" + SerializeIPv6(ipv6) + "]",
        _ => (string)host,
    };

    private static string SerializeIPv6(ushort[] address)
    {
        int? compress = null;
        int longest = 1;
        for (int i = 0; i < 8;)
        {
            if (address[i] != 0)
            {
                i++;
                continue;
            }
            int start = i;
            while (i < 8 && address[i] == 0)
                i++;
            if (i - start > longest)
                (compress, longest) = (start, i - start);
        }
        var output = new StringBuilder();
        bool ignore0 = false;
        for (int i = 0; i < 8; i++)
        {
            if (ignore0 && address[i] == 0)
                continue;
            ignore0 = false;
            if (compress == i)
            {
                output.Append(i == 0 ? "::" : ":");
                ignore0 = true;
                continue;
            }
            output.Append(address[i].ToString("x", CultureInfo.InvariantCulture));
            if (i != 7)
                output.Append(':');
        }
        return output.ToString();
    }
}
