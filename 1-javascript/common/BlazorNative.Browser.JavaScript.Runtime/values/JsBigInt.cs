using System.Globalization;
using System.Numerics;

namespace BlazorNative.Browser.JavaScript;

/// <summary>A BigInt value (ECMA-262 §6.1.6.2): an arbitrary-precision integer, immutable, compared by value.</summary>
public sealed class JsBigInt
{
    public readonly BigInteger Value;

    public JsBigInt(BigInteger value) => Value = value;

    public static readonly JsBigInt Zero = new(BigInteger.Zero), One = new(BigInteger.One);

    public static JsValue Of(BigInteger v) => new(v.IsZero ? Zero : v.IsOne ? One : new JsBigInt(v));

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);

    public string ToString(int radix)
    {
        if (radix == 10)
            return ToString();
        if (Value.IsZero)
            return "0";
        var v = BigInteger.Abs(Value);
        var digits = new System.Text.StringBuilder();
        while (!v.IsZero)
        {
            int d = (int)(v % radix);
            digits.Insert(0, (char)(d < 10 ? '0' + d : 'a' + d - 10));
            v /= radix;
        }
        return Value.Sign < 0 ? "-" + digits : digits.ToString();
    }

    /// <summary>StringToBigInt (§7.1.14): the StringIntegerLiteral grammar (whitespace, decimal with a sign, or 0x/0o/0b
    /// without one); null when the text is not one.</summary>
    public static JsBigInt Parse(string text)
    {
        var s = Conversions.TrimJs(text);
        if (s.Length == 0)
            return Zero;
        int radix = 10, start = 0;
        bool negative = false;
        if (s.Length > 2 && s[0] == '0' && (s[1] | 0x20) is 'x' or 'o' or 'b')
        {
            radix = (s[1] | 0x20) switch { 'x' => 16, 'o' => 8, _ => 2 };
            start = 2;
        }
        else if (s[0] is '+' or '-')
        {
            negative = s[0] == '-';
            start = 1;
        }
        if (start == s.Length)
            return null;
        var value = BigInteger.Zero;
        for (int i = start; i < s.Length; i++)
        {
            int d = s[i] switch
            {
                >= '0' and <= '9' => s[i] - '0',
                >= 'a' and <= 'z' => s[i] - 'a' + 10,
                >= 'A' and <= 'Z' => s[i] - 'A' + 10,
                _ => 99,
            };
            if (d >= radix)
                return null;
            value = value * radix + d;
        }
        return new JsBigInt(negative ? -value : value);
    }

    /// <summary>The Number nearest a BigInt (Number(bigint)).</summary>
    public double ToDouble() => (double)Value;

    /// <summary>BigInt.asIntN(64, x): the value as a signed 64-bit integer.</summary>
    public long ToInt64() => (long)(ulong)(Value & ulong.MaxValue);

    /// <summary>BigInt.asUintN(64, x): the value as an unsigned 64-bit integer.</summary>
    public ulong ToUInt64() => (ulong)(Value & ulong.MaxValue);
}
