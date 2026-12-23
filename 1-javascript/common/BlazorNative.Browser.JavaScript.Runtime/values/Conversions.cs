using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>The type conversions of ECMA-262 §7.1.</summary>
public static class Conversions
{
    static readonly string[] SmallIntegers = Enumerable.Range(0, 1024).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray();

    /// <summary>The strings of one Latin-1 character: indexing, <c>charAt</c>, <c>split("")</c> and one-character slices
    /// give the same string each time instead of a new one.</summary>
    static readonly string[] OneCharStrings = Enumerable.Range(0, 256).Select(c => ((char)c).ToString()).ToArray();

    /// <summary>The string of the one character <paramref name="c"/>, shared for Latin-1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string CharToString(char c) => c < OneCharStrings.Length ? OneCharStrings[c] : c.ToString();

    /// <summary><paramref name="s"/>'s characters from <paramref name="start"/>: one character shared, as <see cref="CharToString"/>.</summary>
    public static string Substring(string s, int start, int length) => length == 1 ? CharToString(s[start]) : s.Substring(start, length);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool ToBoolean(JsValue v)
    {
        object o = v.O;
        if (o is null)
            return !(v.D == 0 || double.IsNaN(v.D));
        if (ReferenceEquals(o, Tag.True))
            return true;
        if (ReferenceEquals(o, Tag.False) || ReferenceEquals(o, Tag.Undefined) || ReferenceEquals(o, Tag.Null))
            return false;
        if (o is string s)
            return s.Length != 0;
        if (o is JsBigInt b)
            return !b.Value.IsZero;
        // An [[IsHTMLDDA]] object (Annex B §B.3.6) is the one falsy object; the rest of the references are symbols.
        return o is JsSymbol || !System.Runtime.CompilerServices.Unsafe.As<JsObject>(o).Shape.HtmlDda;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ToNumber(JsValue v) => v.O is null ? v.D : ToNumberSlow(v);

    public static double ToNumberSlow(JsValue v)
    {
        switch (v.O)
        {
            case null: return v.D;
            case string s: return StringToNumber(s);
            case JsSymbol: throw JsException.TypeError("Cannot convert a Symbol value to a number");
            case JsBigInt: throw JsException.TypeError("Cannot convert a BigInt value to a number");
            case JsObject: return ToNumber(ToPrimitive(v, PreferredType.Number));
        }
        if (ReferenceEquals(v.O, Tag.True))
            return 1;
        if (ReferenceEquals(v.O, Tag.False) || ReferenceEquals(v.O, Tag.Null))
            return 0;
        return double.NaN;
    }

    /// <summary>ToNumeric (§7.1.3): a Number or a BigInt.</summary>
    public static JsValue ToNumeric(JsValue v)
    {
        if (v.O is null or JsBigInt)
            return v;
        var p = ToPrimitive(v, PreferredType.Number);
        return p.O is JsBigInt ? p : new JsValue(ToNumber(p));
    }

    /// <summary>ToBigInt (§7.1.13).</summary>
    public static JsBigInt ToBigInt(JsValue v)
    {
        var p = ToPrimitive(v, PreferredType.Number);
        return p.O switch
        {
            JsBigInt b => b,
            string s => JsBigInt.Parse(s) ?? throw JsException.SyntaxError($"Cannot convert {s} to a BigInt"),
            null => throw JsException.TypeError($"Cannot convert {NumberToString(p.D)} to a BigInt"),
            JsSymbol => throw JsException.TypeError("Cannot convert a Symbol value to a BigInt"),
            _ when ReferenceEquals(p.O, Tag.True) => JsBigInt.One,
            _ when ReferenceEquals(p.O, Tag.False) => JsBigInt.Zero,
            _ => throw JsException.TypeError($"Cannot convert {ToDisplayString(p)} to a BigInt"),
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string ToString(JsValue v) => v.O as string ?? ToStringSlow(v);

    public static string ToStringSlow(JsValue v)
    {
        switch (v.O)
        {
            case null: return NumberToString(v.D);
            case string s: return s;
            case JsSymbol: throw JsException.TypeError("Cannot convert a Symbol value to a string");
            case JsBigInt b: return b.ToString();
            case JsObject: return ToString(ToPrimitive(v, PreferredType.String));
            case Tag t: return t.Name;
        }
        throw new InvalidOperationException("not a JavaScript value: " + v.O.GetType());
    }

    /// <summary>A description for messages that never runs script.</summary>
    public static string ToDisplayString(JsValue v) => v.O switch
    {
        null => NumberToString(v.D),
        string s => s,
        JsSymbol sym => sym.ToString(),
        JsBigInt b => b + "n",
        ProxyFunction => "function",
        JsFunction f => $"function {(f.TryGetOwnSlot("name", out var n, out _) && n.IsString ? n.AsString : "")}",
        JsArray => "[object Array]",
        JsObject => "[object Object]",
        _ => v.O.ToString(),
    };

    public enum PreferredType { Default, Number, String }

    public static JsValue ToPrimitive(JsValue v, PreferredType hint = PreferredType.Default)
    {
        if (v.O is not JsObject o)
            return v;
        var exotic = Operators.GetMethod(v, JsSymbol.ToPrimitive);
        if (exotic is not null)
        {
            string h = hint switch { PreferredType.Number => "number", PreferredType.String => "string", _ => "default" };
            var result = exotic.Call1(v, new JsValue(h));
            if (result.IsObject)
                throw JsException.TypeError("Cannot convert object to primitive value");
            return result;
        }
        return OrdinaryToPrimitive(o, hint == PreferredType.String ? PreferredType.String : PreferredType.Number);
    }

    public static JsValue OrdinaryToPrimitive(JsObject o, PreferredType hint)
    {
        string first = hint == PreferredType.String ? "toString" : "valueOf";
        string second = hint == PreferredType.String ? "valueOf" : "toString";
        foreach (string name in (ReadOnlySpan<string>)[first, second])
        {
            if (o.Get(name).O is JsFunction f && f.IsCallable)
            {
                var result = f.Call0(new JsValue(o));
                if (!result.IsObject)
                    return result;
            }
        }
        throw JsException.TypeError("Cannot convert object to primitive value");
    }

    /// <summary>ToPropertyKey: a string or a <see cref="JsSymbol"/>.</summary>
    public static object ToPropertyKey(JsValue v)
    {
        if (v.O is string s)
            return s;
        if (v.O is null)
            return NumberToString(v.D);
        var key = ToPrimitive(v, PreferredType.String);
        return key.O as JsSymbol ?? (object)ToString(key);
    }

    public static JsObject ToObject(JsValue v)
    {
        if (v.O is JsObject o)
            return o;
        if (v.IsNullish)
            throw JsException.TypeError($"Cannot convert {(v.IsNull ? "null" : "undefined")} to object");
        return Realm.Current.Wrap(v);
    }

    public static int ToInt32(JsValue v)
    {
        double d = v.O is null ? v.D : ToNumberSlow(v);
        return DoubleToInt32(d);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int DoubleToInt32(double d)
    {
        if (d >= int.MinValue && d <= int.MaxValue)
            return (int)d;
        return DoubleToInt32Slow(d);
    }

    static int DoubleToInt32Slow(double d)
    {
        if (double.IsNaN(d) || double.IsInfinity(d))
            return 0;
        double t = Math.Truncate(d) % 4294967296.0;
        if (t < 0)
            t += 4294967296.0;
        return (int)(uint)t;
    }

    public static uint ToUint32(JsValue v) => (uint)ToInt32(v);

    public static double ToIntegerOrInfinity(JsValue v)
    {
        double d = ToNumber(v);
        if (double.IsNaN(d) || d == 0)
            return 0;
        return double.IsInfinity(d) ? d : Math.Truncate(d) + 0.0;
    }

    /// <summary>ToIndex (§7.1.22): an integer in [0, 2^53 − 1], else a RangeError.</summary>
    public static double ToIndex(JsValue v)
    {
        double i = ToIntegerOrInfinity(v);
        if (i < 0 || i > 9007199254740991.0)
            throw JsException.RangeError("Invalid index: " + ToDisplayString(v));
        return i;
    }

    /// <summary>CanonicalNumericIndexString (§7.1.21): the Number a canonical numeric string names (<c>"-0"</c> included);
    /// false for any other key.</summary>
    public static bool TryCanonicalNumericIndex(object key, out double index)
    {
        if (key is not string s)
        {
            index = 0;
            return false;
        }
        if (TryGetArrayIndex(s, out uint i))
        {
            index = i;
            return true;
        }
        if (s == "-0")
        {
            index = -0.0;
            return true;
        }
        index = double.NaN;
        if (s.Length == 0 || !(char.IsAsciiDigit(s[0]) || s[0] is '-' or 'I' or 'N'))
            return false;
        index = StringToNumber(s);
        return NumberToString(index) == s;
    }

    public static double ToLength(JsValue v)
    {
        double len = ToIntegerOrInfinity(v);
        if (len <= 0)
            return 0;
        return Math.Min(len, 9007199254740991.0);
    }

    // ---- array indices

    /// <summary>Whether <paramref name="s"/> is an array index: the canonical form of an integer below 2^32 − 1.</summary>
    public static bool TryGetArrayIndex(string s, out uint index)
    {
        index = 0;
        int n = s.Length;
        if (n == 0 || n > 10)
            return false;
        char c0 = s[0];
        if (c0 < '0' || c0 > '9' || c0 == '0' && n > 1)
            return false;
        ulong value = 0;
        for (int i = 0; i < n; i++)
        {
            char c = s[i];
            if (c < '0' || c > '9')
                return false;
            value = value * 10 + (uint)(c - '0');
        }
        if (value >= uint.MaxValue)
            return false;
        index = (uint)value;
        return true;
    }

    public static string IndexToString(uint i) => i < (uint)SmallIntegers.Length ? SmallIntegers[i] : i.ToString(CultureInfo.InvariantCulture);

    // ---- numbers to strings

    /// <summary>Number::toString(10) (§6.1.6.1.20): the shortest round-trip digits in JavaScript's notation.</summary>
    public static string NumberToString(double d)
    {
        if (d >= 0 && d < SmallIntegers.Length && (int)d == d && !(d == 0 && double.IsNegative(d)))
            return SmallIntegers[(int)d];
        if (double.IsNaN(d))
            return "NaN";
        if (d == 0)
            return "0";
        if (double.IsInfinity(d))
            return d > 0 ? "Infinity" : "-Infinity";
        if (d != Math.Floor(d))
        {
            // .NET's "R" is the shortest round-trip form too, the same text where it is plain (it writes exponents below
            // 0.0001 and from 1e15, which the general path formats as JavaScript does).
            string shortest = d.ToString("R", CultureInfo.InvariantCulture);
            if (shortest.AsSpan().IndexOf('E') < 0)
                return shortest;
        }
        else if (Math.Abs(d) < 9007199254740992.0)
            return ((long)d).ToString(CultureInfo.InvariantCulture);
        if (d < 0)
            return "-" + NumberToString(-d);
        var (digits, n) = ShortestDigits(d);
        return FormatDecimal(digits, n);
    }

    /// <summary>The shortest digits that round-trip <paramref name="d"/> (positive, finite), and the exponent <c>n</c> with
    /// the value being 0.digits × 10^n.</summary>
    public static (string Digits, int N) ShortestDigits(double d)
    {
        string shortest = d.ToString("R", CultureInfo.InvariantCulture);
        // "R" gives either plain decimal or d.dddE±x: both normalised to digits and exponent.
        int e = shortest.IndexOfAny(['E', 'e']);
        string mantissa = e < 0 ? shortest : shortest[..e];
        int exponent = e < 0 ? 0 : int.Parse(shortest[(e + 1)..], CultureInfo.InvariantCulture);
        int dot = mantissa.IndexOf('.');
        string intPart = dot < 0 ? mantissa : mantissa[..dot];
        string fracPart = dot < 0 ? "" : mantissa[(dot + 1)..];
        string all = intPart + fracPart;
        int n = intPart.Length + exponent;
        int lead = 0;
        while (lead < all.Length - 1 && all[lead] == '0')
        {
            lead++;
            n--;
        }
        all = all[lead..].TrimEnd('0');
        if (all.Length == 0)
            all = "0";
        return (all, n);
    }

    static string FormatDecimal(string digits, int n)
    {
        int k = digits.Length;
        if (k <= n && n <= 21)
            return digits + new string('0', n - k);
        if (0 < n && n <= 21)
            return digits[..n] + "." + digits[n..];
        if (-6 < n && n <= 0)
            return "0." + new string('0', -n) + digits;
        int e = n - 1;
        string exp = (e >= 0 ? "+" : "-") + Math.Abs(e).ToString(CultureInfo.InvariantCulture);
        return k == 1 ? digits + "e" + exp : digits[0] + "." + digits[1..] + "e" + exp;
    }

    // ---- strings to numbers

    /// <summary>WhiteSpace and LineTerminator (§12.2, §12.3): the fixed characters and Unicode's Space_Separator (Zs).</summary>
    static readonly SearchValues<char> WhiteSpace = SearchValues.Create(
        "\t\v\f \u00A0\uFEFF\n\r\u2028\u2029\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u202F\u205F\u3000");

    public static bool IsWhiteSpaceOrLineTerminator(char c) => WhiteSpace.Contains(c);

    public static string TrimJs(string s)
    {
        int start = s.AsSpan().IndexOfAnyExcept(WhiteSpace);
        if (start < 0)
            return "";
        int end = s.AsSpan().LastIndexOfAnyExcept(WhiteSpace) + 1;
        return start == 0 && end == s.Length ? s : s[start..end];
    }

    /// <summary>StringToNumber (§7.1.4.1.1): the StringNumericLiteral grammar, NaN otherwise.</summary>
    public static double StringToNumber(string input)
    {
        if (input.Length is > 0 and <= 9)
        {
            // Decimal digits alone (an index, a count, an attribute's number): read directly.
            int value = 0, k = 0;
            for (; k < input.Length && char.IsAsciiDigit(input[k]); k++)
                value = value * 10 + (input[k] - '0');
            if (k == input.Length)
                return value;
        }
        string s = TrimJs(input);
        if (s.Length == 0)
            return 0;
        if (s.Length > 2 && s[0] == '0')
        {
            int radix = s[1] switch { 'x' or 'X' => 16, 'o' or 'O' => 8, 'b' or 'B' => 2, _ => 0 };
            if (radix != 0)
                return ParseIntegerDigits(s, 2, radix);
        }
        int i = 0;
        if (s[0] is '+' or '-')
            i = 1;
        if (string.CompareOrdinal(s, i, "Infinity", 0, 8) == 0 && s.Length == i + 8)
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
            i++;
            if (i < s.Length && s[i] is '+' or '-')
                i++;
            int expDigits = 0;
            while (i < s.Length && char.IsAsciiDigit(s[i]))
            {
                i++;
                expDigits++;
            }
            if (expDigits == 0)
                return double.NaN;
        }
        if (i != s.Length)
            return double.NaN;
        return double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    /// <summary>Digits in <paramref name="radix"/> from <paramref name="start"/> to the end; NaN if any is not a digit.</summary>
    static double ParseIntegerDigits(string s, int start, int radix)
    {
        if (start >= s.Length)
            return double.NaN;
        System.Numerics.BigInteger value = 0;
        for (int i = start; i < s.Length; i++)
        {
            int digit = DigitValue(s[i]);
            if (digit < 0 || digit >= radix)
                return double.NaN;
            value = value * radix + digit;
        }
        return (double)value;
    }

    public static int DigitValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'z' => c - 'a' + 10,
        >= 'A' and <= 'Z' => c - 'A' + 10,
        _ => -1,
    };
}
