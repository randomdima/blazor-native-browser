using System.Globalization;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>The global object's own value properties and functions (ECMA-262 §19.1, §19.2).</summary>
static class GlobalBuiltins
{
    public static void Install(Realm r)
    {
        var g = r.GlobalObject;
        g.AddProperty("globalThis", new JsValue(g), PropertyFlags.Hidden);
        g.AddProperty("NaN", double.NaN, PropertyFlags.None);
        g.AddProperty("Infinity", double.PositiveInfinity, PropertyFlags.None);
        g.AddProperty("undefined", JsValue.Undefined, PropertyFlags.None);
        r.Method(g, "isNaN", 1, (_, a) => double.IsNaN(Conversions.ToNumber(Arg(a, 0))));
        r.Method(g, "isFinite", 1, (_, a) => double.IsFinite(Conversions.ToNumber(Arg(a, 0))));
        var parseFloat = r.Method(g, "parseFloat", 1, (_, a) => ParseFloat(Conversions.ToString(Arg(a, 0))));
        var parseInt = r.Method(g, "parseInt", 2, (_, a) => ParseInt(Conversions.ToString(Arg(a, 0)), Arg(a, 1)));
        r.NumberConstructor.AddProperty("parseFloat", new JsValue(parseFloat), PropertyFlags.Hidden);
        r.NumberConstructor.AddProperty("parseInt", new JsValue(parseInt), PropertyFlags.Hidden);
    }

    static double ParseInt(string input, JsValue radixArg)
    {
        string s = Conversions.TrimJs(input);
        int i = 0;
        bool negative = false;
        if (i < s.Length && s[i] is '+' or '-')
        {
            negative = s[i] == '-';
            i++;
        }
        int radix = Conversions.ToInt32(radixArg);
        bool stripPrefix = true;
        if (radix != 0)
        {
            if (radix < 2 || radix > 36)
                return double.NaN;
            if (radix != 16)
                stripPrefix = false;
        }
        else
            radix = 10;
        if (stripPrefix && i + 1 < s.Length && s[i] == '0' && s[i + 1] is 'x' or 'X')
        {
            i += 2;
            radix = 16;
        }
        int start = i;
        while (i < s.Length && Conversions.DigitValue(s[i]) is int d and >= 0 && d < radix)
            i++;
        if (i == start)
            return double.NaN;
        double value;
        if (radix == 10)
            value = double.Parse(s.AsSpan(start, i - start), NumberStyles.None, CultureInfo.InvariantCulture);
        else
        {
            System.Numerics.BigInteger big = 0;
            for (int k = start; k < i; k++)
                big = big * radix + Conversions.DigitValue(s[k]);
            value = (double)big;
        }
        return negative ? -value : value;
    }

    static double ParseFloat(string input)
    {
        string s = Conversions.TrimJs(input);
        int i = 0;
        if (i < s.Length && s[i] is '+' or '-')
            i++;
        if (string.CompareOrdinal(s, i, "Infinity", 0, 8) == 0)
            return s[0] == '-' ? double.NegativeInfinity : double.PositiveInfinity;
        int digits = 0;
        while (i < s.Length && char.IsAsciiDigit(s[i]))
        {
            i++;
            digits++;
        }
        if (i < s.Length && s[i] == '.')
        {
            i++;
            while (i < s.Length && char.IsAsciiDigit(s[i]))
            {
                i++;
                digits++;
            }
        }
        if (digits == 0)
            return double.NaN;
        if (i < s.Length && s[i] is 'e' or 'E')
        {
            int mark = i++;
            if (i < s.Length && s[i] is '+' or '-')
                i++;
            if (i < s.Length && char.IsAsciiDigit(s[i]))
                while (i < s.Length && char.IsAsciiDigit(s[i]))
                    i++;
            else
                i = mark;
        }
        return double.Parse(s.AsSpan(0, i), NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
