using System.Globalization;
using System.Numerics;
using System.Text;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Number, Number.prototype, Boolean and Boolean.prototype (ECMA-262 §21.1, §20.3). Digits for toFixed,
/// toExponential and toPrecision come from the double's exact value (BigInteger), rounding half up as the spec says.</summary>
static class NumberBuiltins
{
    /// <summary>Number(value)'s conversion of a numeric: a BigInt to the nearest Number.</summary>
    static double NumericToNumber(JsValue n) => n.O is JsBigInt b ? b.ToDouble() : n.D;

    public static void Install(Realm r)
    {
        var proto = r.NumberPrototype = new PrimitiveObject(Shape.Root(r.ObjectPrototype, 0), 0.0);
        var ctor = r.NumberConstructor = r.Constructor("Number", 1, proto,
            (_, a) => a.Length == 0 ? 0.0 : NumericToNumber(Conversions.ToNumeric(a[0])),
            (a, nt) =>
            {
                double n = a.Length == 0 ? 0.0 : NumericToNumber(Conversions.ToNumeric(a[0]));
                var p = nt == r.NumberConstructor ? r.NumberPrototype : PrototypeFrom(nt, r, static realm => realm.NumberPrototype);
                return new PrimitiveObject(Shape.Root(p, 0), n);
            });
        ctor.AddProperty("MAX_VALUE", double.MaxValue, PropertyFlags.None);
        ctor.AddProperty("MIN_VALUE", double.Epsilon, PropertyFlags.None);
        ctor.AddProperty("NaN", double.NaN, PropertyFlags.None);
        ctor.AddProperty("NEGATIVE_INFINITY", double.NegativeInfinity, PropertyFlags.None);
        ctor.AddProperty("POSITIVE_INFINITY", double.PositiveInfinity, PropertyFlags.None);
        ctor.AddProperty("MAX_SAFE_INTEGER", 9007199254740991.0, PropertyFlags.None);
        ctor.AddProperty("MIN_SAFE_INTEGER", -9007199254740991.0, PropertyFlags.None);
        ctor.AddProperty("EPSILON", Math.Pow(2, -52), PropertyFlags.None);
        r.Method(ctor, "isFinite", 1, (_, a) => Arg(a, 0).IsNumber && double.IsFinite(a[0].D));
        r.Method(ctor, "isNaN", 1, (_, a) => Arg(a, 0).IsNumber && double.IsNaN(a[0].D));
        r.Method(ctor, "isInteger", 1, (_, a) => Arg(a, 0).IsNumber && double.IsFinite(a[0].D) && Math.Truncate(a[0].D) == a[0].D);
        r.Method(ctor, "isSafeInteger", 1, (_, a) => Arg(a, 0).IsNumber && double.IsFinite(a[0].D) && Math.Truncate(a[0].D) == a[0].D && Math.Abs(a[0].D) <= 9007199254740991.0);

        r.Method(proto, "valueOf", 0, (t, _) => ThisNumber(t, "valueOf"));
        r.Method(proto, "toString", 1, (t, a) =>
        {
            double x = ThisNumber(t, "toString");
            double radix = Arg(a, 0).IsUndefined ? 10 : Conversions.ToIntegerOrInfinity(a[0]);
            if (radix < 2 || radix > 36)
                throw JsException.RangeError("toString() radix must be between 2 and 36");
            return radix == 10 ? Conversions.NumberToString(x) : ToRadixString(x, (int)radix);
        });
        r.Method(proto, "toLocaleString", 0, (t, a) =>
        {
            double x = ThisNumber(t, "toLocaleString");
            return Intl.Join(IntlNumberFormat.Create(r, Arg(a, 0), Arg(a, 1), null).FormatToParts(x));
        });
        r.Method(proto, "toFixed", 1, (t, a) =>
        {
            double x = ThisNumber(t, "toFixed");
            double f = Conversions.ToIntegerOrInfinity(Arg(a, 0));
            if (f < 0 || f > 100 || double.IsInfinity(f))
                throw JsException.RangeError("toFixed() digits argument must be between 0 and 100");
            if (!double.IsFinite(x))
                return Conversions.NumberToString(x);
            if (Math.Abs(x) >= 1e21)
                return Conversions.NumberToString(x);
            return ToFixed(x, (int)f);
        });
        r.Method(proto, "toExponential", 1, (t, a) =>
        {
            double x = ThisNumber(t, "toExponential");
            double f = Conversions.ToIntegerOrInfinity(Arg(a, 0));
            if (!double.IsFinite(x))
                return Conversions.NumberToString(x);
            if (f < 0 || f > 100 || double.IsInfinity(f))
                throw JsException.RangeError("toExponential() argument must be between 0 and 100");
            string sign = x < 0 ? "-" : "";
            x = Math.Abs(x);
            string digits;
            int e;
            if (x == 0)
            {
                digits = new string('0', (int)f + 1);
                e = 0;
            }
            else if (Arg(a, 0).IsUndefined)
            {
                var (d, n) = Conversions.ShortestDigits(x);
                digits = d;
                e = n - 1;
            }
            else
                (digits, e) = ExactDigits(x, (int)f + 1);
            string m = digits.Length == 1 ? digits : digits[0] + "." + digits[1..];
            return sign + m + "e" + (e >= 0 ? "+" : "-") + Math.Abs(e).ToString(CultureInfo.InvariantCulture);
        });
        r.Method(proto, "toPrecision", 1, (t, a) =>
        {
            double x = ThisNumber(t, "toPrecision");
            if (Arg(a, 0).IsUndefined)
                return Conversions.NumberToString(x);
            double p = Conversions.ToIntegerOrInfinity(a[0]);
            if (!double.IsFinite(x))
                return Conversions.NumberToString(x);
            if (p < 1 || p > 100)
                throw JsException.RangeError("toPrecision() argument must be between 1 and 100");
            int precision = (int)p;
            string sign = x < 0 ? "-" : "";
            x = Math.Abs(x);
            string digits;
            int e;
            if (x == 0)
            {
                digits = new string('0', precision);
                e = 0;
            }
            else
                (digits, e) = ExactDigits(x, precision);
            if (e < -6 || e >= precision)
            {
                string m = digits.Length == 1 ? digits : digits[0] + "." + digits[1..];
                return sign + m + "e" + (e >= 0 ? "+" : "-") + Math.Abs(e).ToString(CultureInfo.InvariantCulture);
            }
            if (e == precision - 1)
                return sign + digits;
            if (e >= 0)
                return sign + digits[..(e + 1)] + "." + digits[(e + 1)..];
            return sign + "0." + new string('0', -(e + 1)) + digits;
        });

        var boolProto = r.BooleanPrototype = new PrimitiveObject(Shape.Root(r.ObjectPrototype, 0), JsValue.False);
        r.BooleanConstructor = r.Constructor("Boolean", 1, boolProto,
            (_, a) => Conversions.ToBoolean(Arg(a, 0)),
            (a, nt) =>
            {
                var p = nt == r.BooleanConstructor ? r.BooleanPrototype : PrototypeFrom(nt, r, static realm => realm.BooleanPrototype);
                return new PrimitiveObject(Shape.Root(p, 0), Conversions.ToBoolean(Arg(a, 0)));
            });
        r.Method(boolProto, "toString", 0, (t, _) => ThisBoolean(t, "toString") ? "true" : "false");
        r.Method(boolProto, "valueOf", 0, (t, _) => ThisBoolean(t, "valueOf"));
    }

    static double ThisNumber(JsValue t, string method) => t.O switch
    {
        null => t.D,
        PrimitiveObject { Primitive.O: null } p => p.Primitive.D,
        _ => throw JsException.TypeError($"Number.prototype.{method} requires that 'this' be a Number"),
    };

    static bool ThisBoolean(JsValue t, string method)
    {
        if (t.IsBoolean)
            return ReferenceEquals(t.O, Tag.True);
        if (t.O is PrimitiveObject { Primitive.IsBoolean: true } p)
            return ReferenceEquals(p.Primitive.O, Tag.True);
        throw JsException.TypeError($"Boolean.prototype.{method} requires that 'this' be a Boolean");
    }

    /// <summary>The exact value of a finite, non-negative double as numerator / 2^shift.</summary>
    static (BigInteger Num, int Shift) Exact(double x)
    {
        long bits = BitConverter.DoubleToInt64Bits(x);
        int exp = (int)((bits >> 52) & 0x7FF);
        long mantissa = bits & 0xFFFFFFFFFFFFFL;
        if (exp == 0)
            exp = 1;
        else
            mantissa |= 1L << 52;
        int e = exp - 1075;
        return e >= 0 ? (new BigInteger(mantissa) << e, 0) : (new BigInteger(mantissa), -e);
    }

    /// <summary>round-half-up(num / den).</summary>
    static BigInteger RoundDiv(BigInteger num, BigInteger den) => (2 * num + den) / (2 * den);

    static string ToFixed(double x, int f)
    {
        string sign = x < 0 ? "-" : "";
        var (num, shift) = Exact(Math.Abs(x));
        BigInteger n = RoundDiv(num * BigInteger.Pow(10, f), BigInteger.One << shift);
        string m = n.ToString(CultureInfo.InvariantCulture);
        if (f != 0)
        {
            if (m.Length <= f)
                m = new string('0', f + 1 - m.Length) + m;
            m = m[..^f] + "." + m[^f..];
        }
        return sign + m;
    }

    /// <summary>The <paramref name="precision"/> digits n and exponent e with n × 10^(e − precision + 1) closest to
    /// <paramref name="x"/> (positive), the larger n on a tie.</summary>
    static (string Digits, int E) ExactDigits(double x, int precision)
    {
        var (num, shift) = Exact(x);
        BigInteger den = BigInteger.One << shift;
        // e exactly: 10^e <= x < 10^(e+1); Log10 of a double can round across a power of ten.
        int e = (int)Math.Floor(Math.Log10(x));
        bool Below(int power) => power >= 0 ? num < den * BigInteger.Pow(10, power) : num * BigInteger.Pow(10, -power) < den;
        while (Below(e))
            e--;
        while (!Below(e + 1))
            e++;
        int scale = e - precision + 1;
        BigInteger n = scale >= 0 ? RoundDiv(num, den * BigInteger.Pow(10, scale)) : RoundDiv(num * BigInteger.Pow(10, -scale), den);
        string digits = n.ToString(CultureInfo.InvariantCulture);
        // Rounding up to 10^precision carries into the next power.
        return digits.Length > precision ? (digits[..precision], e + 1) : (digits, e);
    }

    /// <summary>Number::toString with a radix other than 10: the integer part exactly, the fraction to the precision
    /// that distinguishes the double from its neighbours.</summary>
    static string ToRadixString(double x, int radix)
    {
        if (double.IsNaN(x))
            return "NaN";
        if (double.IsInfinity(x))
            return x > 0 ? "Infinity" : "-Infinity";
        if (x == 0)
            return "0";
        bool negative = x < 0;
        x = Math.Abs(x);
        double integer = Math.Floor(x);
        double fraction = x - integer;
        const string chars = "0123456789abcdefghijklmnopqrstuvwxyz";
        var sb = new StringBuilder();
        if (integer == 0)
            sb.Append('0');
        else
        {
            var (num, shift) = Exact(integer);
            BigInteger value = num >> shift;
            var digits = new StringBuilder();
            while (value > 0)
            {
                digits.Insert(0, chars[(int)(value % radix)]);
                value /= radix;
            }
            sb.Append(digits);
        }
        if (fraction > 0)
        {
            sb.Append('.');
            double delta = Math.Max(0.5 * (Math.BitIncrement(x) - x), double.Epsilon);
            var frac = new StringBuilder();
            do
            {
                fraction *= radix;
                delta *= radix;
                int digit = (int)fraction;
                frac.Append(chars[digit]);
                fraction -= digit;
                if (fraction > 0.5 || fraction == 0.5 && (digit & 1) == 1)
                {
                    if (fraction + delta > 1)
                    {
                        // Round up, propagating carries.
                        int i = frac.Length - 1;
                        while (true)
                        {
                            int d = chars.IndexOf(frac[i]) + 1;
                            if (d < radix)
                            {
                                frac[i] = chars[d];
                                break;
                            }
                            frac.Length = i;
                            if (--i < 0)
                                break;
                        }
                        break;
                    }
                }
            }
            while (fraction >= delta && frac.Length < 1100);
            sb.Append(frac);
            if (sb[^1] == '.')
                sb.Length--;
        }
        return (negative ? "-" : "") + sb;
    }
}
