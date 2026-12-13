using System.Globalization;
using System.Numerics;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>A number's digits after Intl's rounding: the integer and fraction digit strings and the sign.</summary>
readonly record struct IntlDigits(bool Negative, string Integer, string Fraction, int Exponent);

/// <summary>
/// The digit options Intl.NumberFormat and Intl.PluralRules share (SetNumberFormatDigitOptions, ECMA-402 §15.1.3) and
/// the rounding they define, done on the number's exact decimal expansion (a double's binary value written out), half
/// away from zero.
/// </summary>
sealed class IntlDigitOptions
{
    public int MinimumIntegerDigits = 1;
    public int? MinimumFractionDigits, MaximumFractionDigits, MinimumSignificantDigits, MaximumSignificantDigits;

    public static IntlDigitOptions Read(JsObject o, int defaultMinFraction, int defaultMaxFraction, bool compact)
    {
        var d = new IntlDigitOptions { MinimumIntegerDigits = Intl.GetNumberOption(o, "minimumIntegerDigits", 1, 21, 1).Value };
        JsValue Get(string p) => o is null ? JsValue.Undefined : o.Get(p);
        var mnfd = Get("minimumFractionDigits");
        var mxfd = Get("maximumFractionDigits");
        var mnsd = Get("minimumSignificantDigits");
        var mxsd = Get("maximumSignificantDigits");
        bool hasSd = !mnsd.IsUndefined || !mxsd.IsUndefined;
        bool hasFd = !mnfd.IsUndefined || !mxfd.IsUndefined;
        if (hasSd)
        {
            d.MinimumSignificantDigits = Intl.DefaultNumberOption(mnsd, 1, 21, 1, "minimumSignificantDigits");
            d.MaximumSignificantDigits = Intl.DefaultNumberOption(mxsd, d.MinimumSignificantDigits.Value, 21, 21, "maximumSignificantDigits");
        }
        else if (hasFd || !compact)
        {
            if (hasFd)
            {
                int? min = Intl.DefaultNumberOption(mnfd, 0, 100, null, "minimumFractionDigits");
                int? max = Intl.DefaultNumberOption(mxfd, 0, 100, null, "maximumFractionDigits");
                if (min is null)
                    min = Math.Min(defaultMinFraction, max.Value);
                else if (max is null)
                    max = Math.Max(defaultMaxFraction, min.Value);
                else if (min > max)
                    throw JsException.RangeError("maximumFractionDigits value is out of range.");
                d.MinimumFractionDigits = min;
                d.MaximumFractionDigits = max;
            }
            else
            {
                d.MinimumFractionDigits = defaultMinFraction;
                d.MaximumFractionDigits = defaultMaxFraction;
            }
        }
        return d;
    }

    /// <summary>The exact decimal expansion of a finite, non-negative double: digits × 10^−scale.</summary>
    public static (BigInteger Digits, int Scale) Exact(double d)
    {
        long bits = BitConverter.DoubleToInt64Bits(d);
        int exp = (int)((bits >> 52) & 0x7FF);
        long mantissa = bits & 0xFFFFFFFFFFFFFL;
        if (exp == 0)
            exp = 1;
        else
            mantissa |= 1L << 52;
        exp -= 1075;
        return exp >= 0 ? (new BigInteger(mantissa) << exp, 0) : (new BigInteger(mantissa) * BigInteger.Pow(5, -exp), -exp);
    }

    /// <summary>The digits of |x| (finite) after rounding, with <paramref name="exponent"/> powers of ten taken out.</summary>
    public IntlDigits Format(BigInteger digits, int scale, bool negative, int exponent = 0)
    {
        scale += exponent;
        if (MaximumSignificantDigits is int maxSd)
        {
            int n = digits.IsZero ? 1 : digits.ToString(CultureInfo.InvariantCulture).Length;
            if (n > maxSd)
            {
                (digits, scale) = (RoundDrop(digits, n - maxSd), scale - (n - maxSd));
                n = digits.ToString(CultureInfo.InvariantCulture).Length;
            }
            int minSd = MinimumSignificantDigits ?? 1;
            // Trailing zeros beyond the minimum significant digits go (only those right of the point).
            while (scale > 0 && n > minSd && digits % 10 == 0 && !digits.IsZero)
            {
                digits /= 10;
                scale--;
                n--;
            }
            if (digits.IsZero)
            {
                scale = Math.Max(0, minSd - 1);
                n = 1;
            }
            if (n < minSd)
            {
                digits *= BigInteger.Pow(10, minSd - n);
                scale += minSd - n;
            }
        }
        else
        {
            int maxFd = MaximumFractionDigits ?? 0, minFd = MinimumFractionDigits ?? 0;
            if (scale > maxFd)
            {
                digits = RoundDrop(digits, scale - maxFd);
                scale = maxFd;
            }
            while (scale > minFd && digits % 10 == 0)
            {
                digits /= 10;
                scale--;
            }
            if (scale < minFd)
            {
                digits *= BigInteger.Pow(10, minFd - scale);
                scale = minFd;
            }
        }
        string s = digits.ToString(CultureInfo.InvariantCulture);
        string integer, fraction;
        if (scale <= 0)
        {
            integer = digits.IsZero ? "0" : s + new string('0', -scale);
            fraction = "";
        }
        else
        {
            s = s.PadLeft(scale + 1, '0');
            integer = s[..^scale];
            fraction = s[^scale..];
        }
        if (integer.Length < MinimumIntegerDigits)
            integer = integer.PadLeft(MinimumIntegerDigits, '0');
        return new IntlDigits(negative, integer, fraction, exponent);
    }

    /// <summary>Drops <paramref name="count"/> low digits, rounding half away from zero.</summary>
    static BigInteger RoundDrop(BigInteger digits, int count)
    {
        var divisor = BigInteger.Pow(10, count);
        var q = BigInteger.DivRem(digits, divisor, out var rem);
        return rem * 2 >= divisor ? q + 1 : q;
    }

    public IntlDigits Format(double x, int exponent = 0)
    {
        var (digits, scale) = Exact(Math.Abs(x));
        return Format(digits, scale, x < 0 || x == 0 && double.IsNegative(x), exponent);
    }
}

/// <summary>Intl.NumberFormat (ECMA-402 §15).</summary>
sealed class IntlNumberFormat(Shape shape) : JsObject(shape)
{
    public Intl.Resolved Locale;
    public string Style, Currency, CurrencyDisplay, CurrencySign, Unit, UnitDisplay, Notation, CompactDisplay, SignDisplay;
    public JsValue UseGrouping;
    public IntlDigitOptions Digits;
    public JsFunction BoundFormat;

    static readonly Dictionary<string, string> CurrencySymbols = new()
    {
        ["USD"] = "$", ["EUR"] = "€", ["GBP"] = "£", ["JPY"] = "¥", ["CNY"] = "CN¥", ["INR"] = "₹", ["KRW"] = "₩",
        ["CAD"] = "CA$", ["AUD"] = "A$", ["NZD"] = "NZ$", ["HKD"] = "HK$", ["MXN"] = "MX$", ["BRL"] = "R$", ["ILS"] = "₪",
        ["VND"] = "₫", ["TWD"] = "NT$", ["XAF"] = "FCFA", ["XOF"] = "F CFA", ["PHP"] = "₱",
    };

    /// <summary>ISO 4217 minor units where they are not 2.</summary>
    static readonly Dictionary<string, int> CurrencyDigits = new()
    {
        ["BHD"] = 3, ["BIF"] = 0, ["CLF"] = 4, ["CLP"] = 0, ["DJF"] = 0, ["GNF"] = 0, ["IQD"] = 3, ["ISK"] = 0, ["JOD"] = 3,
        ["JPY"] = 0, ["KMF"] = 0, ["KRW"] = 0, ["KWD"] = 3, ["LYD"] = 3, ["OMR"] = 3, ["PYG"] = 0, ["RWF"] = 0, ["TND"] = 3,
        ["UGX"] = 0, ["UYI"] = 0, ["UYW"] = 4, ["VND"] = 0, ["VUV"] = 0, ["XAF"] = 0, ["XOF"] = 0, ["XPF"] = 0,
    };

    /// <summary>The currency codes this implementation knows something of: its tables' and .NET's regions'.</summary>
    public static IEnumerable<string> KnownCurrencies()
    {
        var codes = new HashSet<string>(CurrencySymbols.Keys.Concat(CurrencyDigits.Keys));
        foreach (var c in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            try
            {
                codes.Add(new RegionInfo(c.Name).ISOCurrencySymbol);
            }
            catch (ArgumentException)
            {
            }
        }
        return codes.Where(c => c.Length == 3);
    }

    public static void Install(Realm r, JsObject intl)
    {
        var proto = r.NewObject();
        Intl.Constructor(r, intl, "NumberFormat", 0, proto, (locales, options, nt) => Create(r, locales, options, nt), callable: true);
        r.Getter(proto, "format", (t, _) =>
        {
            var nf = This(t, "format");
            return nf.BoundFormat ??= new NativeFunction(r, "", 1, (_, a) => Intl.Join(nf.FormatToParts(Arg(a, 0))));
        });
        r.Method(proto, "formatToParts", 1, (t, a) => Intl.PartsArray(r, This(t, "formatToParts").FormatToParts(Arg(a, 0))));
        r.Method(proto, "resolvedOptions", 0, (t, _) => This(t, "resolvedOptions").ResolvedOptions(r));
        proto.AddProperty(JsSymbol.ToStringTag, "Intl.NumberFormat", PropertyFlags.Configurable);
    }

    static IntlNumberFormat This(JsValue t, string method) =>
        t.O as IntlNumberFormat ?? throw JsException.TypeError($"Method Intl.NumberFormat.prototype.{method} called on incompatible receiver {Conversions.ToDisplayString(t)}");

    /// <summary>InitializeNumberFormat (§15.1.2).</summary>
    public static IntlNumberFormat Create(Realm r, JsValue locales, JsValue options, JsObject newTarget)
    {
        var proto = PrototypeFrom(newTarget, r, static realm => realm.IntlPrototypes["NumberFormat"]);
        var nf = new IntlNumberFormat(Shape.Root(proto, 0));
        var requested = Intl.CanonicalizeLocaleList(locales);
        var o = Intl.OptionsObject(options);
        Intl.GetOption(o, "localeMatcher", ["lookup", "best fit"], "best fit");
        string nu = Intl.GetOption(o, "numberingSystem", null, null);
        if (nu is not null && !System.Text.RegularExpressions.Regex.IsMatch(nu, "^[a-z0-9]{3,8}(-[a-z0-9]{3,8})*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw JsException.RangeError("Invalid numberingSystem: " + nu);
        nf.Locale = Intl.ResolveLocale(requested, []);
        nf.Style = Intl.GetOption(o, "style", ["decimal", "percent", "currency", "unit"], "decimal");
        string currency = Intl.GetOption(o, "currency", null, null);
        if (currency is not null && !(currency.Length == 3 && currency.All(char.IsAsciiLetter)))
            throw JsException.RangeError("Invalid currency code: " + currency);
        nf.CurrencyDisplay = Intl.GetOption(o, "currencyDisplay", ["code", "symbol", "narrowSymbol", "name"], "symbol");
        nf.CurrencySign = Intl.GetOption(o, "currencySign", ["standard", "accounting"], "standard");
        nf.Unit = Intl.GetOption(o, "unit", null, null);
        nf.UnitDisplay = Intl.GetOption(o, "unitDisplay", ["short", "narrow", "long"], "short");
        if (nf.Style == "currency")
            nf.Currency = currency?.ToUpperInvariant() ?? throw JsException.TypeError("Currency code is required with currency style.");
        if (nf.Style == "unit" && nf.Unit is null)
            throw JsException.TypeError("Unit is required with unit style.");
        nf.Notation = Intl.GetOption(o, "notation", ["standard", "scientific", "engineering", "compact"], "standard");
        int cd = nf.Currency is null ? 2 : CurrencyDigits.GetValueOrDefault(nf.Currency, 2);
        (int minFd, int maxFd) = nf.Style switch
        {
            "currency" when nf.Notation != "compact" => (cd, cd),
            "percent" => (0, 0),
            _ => (0, nf.Notation == "compact" ? 0 : 3),
        };
        nf.Digits = IntlDigitOptions.Read(o, minFd, maxFd, nf.Notation == "compact");
        nf.CompactDisplay = Intl.GetOption(o, "compactDisplay", ["short", "long"], "short");
        nf.UseGrouping = UseGroupingOption(o, nf.Notation == "compact" ? "min2" : "auto");
        nf.SignDisplay = Intl.GetOption(o, "signDisplay", ["auto", "never", "always", "exceptZero", "negative"], "auto");
        return nf;
    }

    /// <summary>GetBooleanOrStringNumberFormatOption for <c>useGrouping</c>: a string, or false.</summary>
    static JsValue UseGroupingOption(JsObject o, string fallback)
    {
        var v = o is null ? JsValue.Undefined : o.Get("useGrouping");
        if (v.IsUndefined)
            return fallback;
        if (v.O == JsValue.True.O)
            return "always";
        if (!Conversions.ToBoolean(v))
            return false;
        string s = Conversions.ToString(v);
        if (s is "true" or "false")
            return fallback;
        return s is "min2" or "auto" or "always" ? s : throw JsException.RangeError("Invalid useGrouping: " + s);
    }

    JsObject ResolvedOptions(Realm r)
    {
        bool sd = Digits.MaximumSignificantDigits is not null;
        return Intl.Options(r, ("locale", Locale.Locale), ("numberingSystem", "latn"), ("style", Style), ("currency", Currency),
            ("currencyDisplay", Currency is null ? null : CurrencyDisplay), ("currencySign", Currency is null ? null : CurrencySign),
            ("unit", Unit is null || Style != "unit" ? null : Unit), ("unitDisplay", Style != "unit" ? null : UnitDisplay),
            ("minimumIntegerDigits", Digits.MinimumIntegerDigits),
            ("minimumFractionDigits", sd || Digits.MinimumFractionDigits is null ? null : Digits.MinimumFractionDigits.Value),
            ("maximumFractionDigits", sd || Digits.MaximumFractionDigits is null ? null : Digits.MaximumFractionDigits.Value),
            ("minimumSignificantDigits", sd ? Digits.MinimumSignificantDigits.Value : null),
            ("maximumSignificantDigits", sd ? Digits.MaximumSignificantDigits.Value : null),
            ("useGrouping", (object)UseGrouping), ("notation", Notation), ("compactDisplay", Notation == "compact" ? CompactDisplay : null),
            ("signDisplay", SignDisplay), ("roundingIncrement", 1), ("roundingMode", "halfExpand"),
            ("roundingPriority", "auto"), ("trailingZeroDisplay", "auto"));
    }

    /// <summary>PartitionNumberPattern (§15.5.4).</summary>
    public List<(string, string)> FormatToParts(JsValue value)
    {
        var x = value.O is JsBigInt ? value : Conversions.ToNumeric(value);
        var nfi = Locale.Culture.NumberFormat;
        var parts = new List<(string, string)>();
        bool negative;
        IntlDigits digits = default;
        bool isNaN = false, infinite = false;
        if (x.O is JsBigInt b)
        {
            var v = BigInteger.Abs(b.Value);
            negative = b.Value.Sign < 0;
            int scale = 0;
            if (Style == "percent")
                v *= 100;
            digits = Digits.Format(v, scale, negative, Exponent(v.IsZero ? 0 : v.ToString(CultureInfo.InvariantCulture).Length - 1));
        }
        else
        {
            double d = x.D;
            if (Style == "percent")
                d *= 100;
            negative = d < 0 || d == 0 && double.IsNegative(d);
            isNaN = double.IsNaN(d);
            infinite = double.IsInfinity(d);
            if (isNaN)
                negative = false;
            if (!isNaN && !infinite)
                digits = Digits.Format(d, d == 0 ? 0 : Exponent((int)Math.Floor(Math.Log10(Math.Abs(d)))));
        }
        bool zero = !isNaN && !infinite && digits.Integer.All(c => c == '0') && digits.Fraction.All(c => c == '0');
        string sign = SignDisplay switch
        {
            "never" => null,
            "always" => negative ? "-" : "+",
            "exceptZero" => zero || isNaN ? null : negative ? "-" : "+",
            "negative" => negative && !zero ? "-" : null,
            _ => negative ? "-" : null,
        };
        bool currencyAfter = Style == "currency" && CurrencyDisplay is "symbol" or "narrowSymbol" && nfi.CurrencyPositivePattern is 1 or 3;
        string currencyText = Style == "currency" ? CurrencyText(nfi) : null;
        if (sign is not null)
            parts.Add((sign == "-" ? "minusSign" : "plusSign", sign == "-" ? nfi.NegativeSign : nfi.PositiveSign));
        if (currencyText is not null && !currencyAfter)
        {
            parts.Add(("currency", currencyText));
            if (CurrencyDisplay is "code" or "name")
                parts.Add(("literal", " "));
        }
        if (isNaN)
            parts.Add(("nan", "NaN"));
        else if (infinite)
            parts.Add(("infinity", "∞"));
        else
            AddDigits(parts, digits, nfi);
        if (Style == "percent")
            parts.Add(("percentSign", "%"));
        if (currencyText is not null && currencyAfter)
        {
            parts.Add(("literal", " "));
            parts.Add(("currency", currencyText));
        }
        if (Style == "unit")
        {
            parts.Add(("literal", " "));
            parts.Add(("unit", Unit));
        }
        return parts;
    }

    /// <summary>The power of ten scientific, engineering or compact notation takes out of a number of magnitude 10^m.</summary>
    int Exponent(int magnitude) => Notation switch
    {
        "scientific" => magnitude,
        "engineering" => (int)Math.Floor(magnitude / 3.0) * 3,
        "compact" when magnitude >= 3 => Math.Min(magnitude / 3 * 3, 12),
        _ => 0,
    };

    void AddDigits(List<(string, string)> parts, IntlDigits d, NumberFormatInfo nfi)
    {
        string integer = d.Integer;
        bool group = UseGrouping.O is string g && (g != "min2" || integer.Length >= 5) && Notation != "compact" || UseGrouping.O is "min2" && Notation == "compact" && integer.Length >= 5;
        if (group)
        {
            var groups = new List<string>();
            int[] sizes = nfi.NumberGroupSizes is { Length: > 0 } gs ? gs : [3];
            int end = integer.Length, i = 0;
            while (end > 0)
            {
                int size = sizes[Math.Min(i, sizes.Length - 1)];
                if (size == 0 || end <= size)
                {
                    groups.Insert(0, integer[..end]);
                    break;
                }
                groups.Insert(0, integer[(end - size)..end]);
                end -= size;
                i++;
            }
            for (int k = 0; k < groups.Count; k++)
            {
                if (k > 0)
                    parts.Add(("group", nfi.NumberGroupSeparator));
                parts.Add(("integer", groups[k]));
            }
        }
        else
            parts.Add(("integer", integer));
        if (d.Fraction.Length > 0)
        {
            parts.Add(("decimal", nfi.NumberDecimalSeparator));
            parts.Add(("fraction", d.Fraction));
        }
        if (d.Exponent != 0 || Notation is "scientific" or "engineering")
        {
            if (Notation == "compact")
                parts.Add(("compact", d.Exponent switch { 3 => "K", 6 => "M", 9 => "B", _ => "T" }));
            else
            {
                parts.Add(("exponentSeparator", "E"));
                if (d.Exponent < 0)
                    parts.Add(("exponentMinusSign", nfi.NegativeSign));
                parts.Add(("exponentInteger", Math.Abs(d.Exponent).ToString(CultureInfo.InvariantCulture)));
            }
        }
    }

    string CurrencyText(NumberFormatInfo nfi)
    {
        if (CurrencyDisplay is "code" or "name")
            return Currency;
        if (Locale.Culture.Name.Length > 0 && !Locale.Culture.IsNeutralCulture)
        {
            try
            {
                var region = new RegionInfo(Locale.Culture.Name);
                if (region.ISOCurrencySymbol == Currency)
                    return nfi.CurrencySymbol;
            }
            catch (ArgumentException)
            {
            }
        }
        return CurrencySymbols.TryGetValue(Currency, out var s) ? (CurrencyDisplay == "narrowSymbol" && s.EndsWith('$') ? "$" : s) : Currency;
    }
}
