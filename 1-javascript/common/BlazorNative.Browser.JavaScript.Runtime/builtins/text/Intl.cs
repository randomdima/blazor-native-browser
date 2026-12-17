using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// The Intl object (ECMA-402), a minimal subset over .NET globalization: <c>getCanonicalLocales</c>, Collator,
/// NumberFormat, DateTimeFormat, PluralRules and Segmenter, and the <c>toLocale*</c> methods routed through them.
/// </summary>
/// <remarks>
/// The available locales are .NET's cultures. Under invariant globalization (os.net) there are none but the invariant
/// one, so every locale resolves to <c>en-US</c> with the invariant culture's data. Plural rules are not in .NET: a
/// small table covers a few language families (<see cref="IntlPlural"/>).
/// </remarks>
static partial class Intl
{
    public static void Install(Realm r)
    {
        var intl = r.NewObject();
        r.GlobalObject.AddProperty("Intl", new JsValue(intl), PropertyFlags.Hidden);
        r.Method(intl, "getCanonicalLocales", 1, (_, a) => r.NewArray(CanonicalizeLocaleList(Arg(a, 0)).Select(s => new JsValue(s))));
        r.Method(intl, "supportedValuesOf", 1, (_, a) => r.NewArray(SupportedValues(Conversions.ToString(Arg(a, 0))).Order(StringComparer.Ordinal).Select(s => new JsValue(s))));
        intl.AddProperty(JsSymbol.ToStringTag, "Intl", PropertyFlags.Configurable);
        IntlCollator.Install(r, intl);
        IntlNumberFormat.Install(r, intl);
        IntlDateTimeFormat.Install(r, intl);
        IntlPlural.Install(r, intl);
        IntlSegmenter.Install(r, intl);
    }

    /// <summary>Intl.supportedValuesOf (§8.3.2): what this implementation takes for each key.</summary>
    static IEnumerable<string> SupportedValues(string key) => key switch
    {
        "calendar" => ["gregory"],
        "collation" => [],
        "currency" => IntlNumberFormat.KnownCurrencies(),
        "numberingSystem" => ["latn"],
        "timeZone" => TimeZoneInfo.GetSystemTimeZones().Where(z => z.HasIanaId && z.Id.Contains('/') && !z.Id.StartsWith("Etc/", StringComparison.Ordinal)).Select(z => z.Id).Append("UTC").Distinct(),
        "unit" => [],
        _ => throw JsException.RangeError("Invalid key: " + key),
    };

    // ---- locales (ECMA-402 §6.2, §9.2)

    static readonly Regex LanguageTag = new(
        @"^(?:[a-z]{2,3}|[a-z]{5,8})(?:-[a-z]{4})?(?:-(?:[a-z]{2}|[0-9]{3}))?(?:-(?:[a-z0-9]{5,8}|[0-9][a-z0-9]{3}))*(?:-[0-9a-wy-z](?:-[a-z0-9]{2,8})+)*(?:-x(?:-[a-z0-9]{1,8})+)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>IsStructurallyValidLanguageTag: the grammar, no repeated variant or extension singleton.</summary>
    static bool IsValidTag(string tag)
    {
        if (!LanguageTag.IsMatch(tag))
            return false;
        var subtags = tag.ToLowerInvariant().Split('-');
        var variants = new HashSet<string>();
        var singletons = new HashSet<string>();
        for (int i = 1; i < subtags.Length; i++)
        {
            string s = subtags[i];
            if (s == "x")
                break;
            if (s.Length == 1)
            {
                if (!singletons.Add(s))
                    return false;
                // The rest belongs to the extension until the next singleton.
                while (i + 1 < subtags.Length && subtags[i + 1].Length > 1)
                    i++;
            }
            else if ((s.Length >= 5 || char.IsAsciiDigit(s[0]) && s.Length == 4) && !variants.Add(s))
                return false;
        }
        return true;
    }

    /// <summary>CanonicalizeUnicodeLocaleId, by case: language lower, script title, region upper, the rest lower.</summary>
    static string CanonicalizeTag(string tag)
    {
        var subtags = tag.ToLowerInvariant().Split('-');
        bool inExtension = false;
        for (int i = 1; i < subtags.Length; i++)
        {
            string s = subtags[i];
            if (s.Length == 1)
                inExtension = true;
            if (inExtension)
                continue;
            if (s.Length == 4 && char.IsAsciiLetter(s[0]))
                subtags[i] = char.ToUpperInvariant(s[0]) + s[1..];
            else if (s.Length == 2)
                subtags[i] = s.ToUpperInvariant();
        }
        return string.Join('-', subtags);
    }

    /// <summary>CanonicalizeLocaleList (§9.2.1).</summary>
    public static List<string> CanonicalizeLocaleList(JsValue locales)
    {
        var seen = new List<string>();
        if (locales.IsUndefined)
            return seen;
        JsObject o = locales.O is string ? Realm.Current.NewArray([locales]) : Conversions.ToObject(locales);
        double length = Operators.LengthOf(o);
        for (double k = 0; k < length; k++)
        {
            var key = Key(k);
            if (!o.HasProperty(key))
                continue;
            var value = o.Get(key);
            if (value.O is not (string or JsObject))
                throw JsException.TypeError("Locale must be a string or an object: " + Conversions.ToDisplayString(value));
            string tag = Conversions.ToString(value);
            if (!IsValidTag(tag))
                throw JsException.RangeError("Incorrect locale information provided: " + tag);
            tag = CanonicalizeTag(tag);
            if (!seen.Contains(tag))
                seen.Add(tag);
        }
        return seen;
    }

    static readonly Lazy<Dictionary<string, CultureInfo>> Available = new(() =>
    {
        var cultures = new Dictionary<string, CultureInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in CultureInfo.GetCultures(CultureTypes.AllCultures))
            if (c.Name.Length > 0)
                cultures[c.Name] = c;
        if (cultures.Count == 0)
            cultures["en-US"] = CultureInfo.InvariantCulture;
        return cultures;
    });

    /// <summary>DefaultLocale: en-US where .NET has it (browsers' usual default), else the first culture.</summary>
    static string DefaultLocale => Available.Value.ContainsKey("en-US") ? "en-US" : Available.Value.Keys.First();

    /// <summary>BestAvailableLocale (§9.2.2), over the tag without its extensions.</summary>
    static string BestAvailable(string locale)
    {
        string candidate = StripExtensions(locale);
        while (true)
        {
            if (Available.Value.ContainsKey(candidate))
                return candidate;
            int pos = candidate.LastIndexOf('-');
            if (pos < 0)
                return null;
            if (pos >= 2 && candidate[pos - 2] == '-')
                pos -= 2;
            candidate = candidate[..pos];
        }
    }

    static string StripExtensions(string tag)
    {
        var subtags = tag.Split('-');
        int end = Array.FindIndex(subtags, 1, s => s.Length == 1);
        return end < 0 ? tag : string.Join('-', subtags[..end]);
    }

    /// <summary>A resolved locale: its tag (with the supported extension keywords kept) and .NET culture.</summary>
    public sealed record Resolved(string Locale, CultureInfo Culture, Dictionary<string, string> Keywords);

    /// <summary>ResolveLocale (§9.2.7), the lookup matcher; <paramref name="keys"/> are the Unicode extension keys the
    /// service takes, their values from the tag unless <paramref name="overrides"/> (from options) say otherwise.</summary>
    public static Resolved ResolveLocale(List<string> requested, string[] keys, Dictionary<string, string> overrides = null)
    {
        string found = null, requestedTag = null;
        foreach (var tag in requested)
        {
            if (BestAvailable(tag) is { } best)
            {
                found = best;
                requestedTag = tag;
                break;
            }
        }
        found ??= DefaultLocale;
        var keywords = new Dictionary<string, string>();
        if (requestedTag is not null)
        {
            var subtags = requestedTag.Split('-');
            int u = Array.IndexOf(subtags, "u");
            for (int i = u < 0 ? subtags.Length : u + 1; i < subtags.Length && subtags[i].Length > 1; i++)
            {
                if (subtags[i].Length != 2)
                    continue;
                string key = subtags[i];
                string value = i + 1 < subtags.Length && subtags[i + 1].Length > 2 ? subtags[++i] : "true";
                if (keys.Contains(key) && !keywords.ContainsKey(key))
                    keywords[key] = value;
            }
        }
        var tagKeywords = new Dictionary<string, string>(keywords);
        if (overrides is not null)
            foreach (var (k, v) in overrides)
                if (v is not null)
                    keywords[k] = v;
        var culture = Available.Value[found];
        // A keyword stays in the locale only where the options did not replace it with another value.
        var kept = tagKeywords.Where(kv => keywords[kv.Key] == kv.Value).ToList();
        string locale = kept.Count == 0 ? found : found + "-u-" + string.Join('-', kept.Select(kv => kv.Value == "true" ? kv.Key : kv.Key + "-" + kv.Value));
        return new Resolved(locale, culture, keywords);
    }

    /// <summary>SupportedLocales (§9.2.10): the requested tags that resolve.</summary>
    public static JsValue SupportedLocalesOf(Realm r, JsValue locales, JsValue options)
    {
        var requested = CanonicalizeLocaleList(locales);
        var o = options.IsUndefined ? null : Conversions.ToObject(options);
        GetOption(o, "localeMatcher", ["lookup", "best fit"], "best fit");
        return r.NewArray(requested.Where(t => BestAvailable(t) is not null).Select(t => new JsValue(t)));
    }

    // ---- options (§9.2.12–§9.2.15)

    public static JsObject OptionsObject(JsValue options) =>
        options.IsUndefined ? null : Conversions.ToObject(options);

    /// <summary>GetOption for a string: null when absent and no fallback.</summary>
    public static string GetOption(JsObject options, string property, string[] values, string fallback)
    {
        if (options is null)
            return fallback;
        var v = options.Get(property);
        if (v.IsUndefined)
            return fallback;
        string s = Conversions.ToString(v);
        if (values is not null && !values.Contains(s))
            throw JsException.RangeError($"Value {s} out of range for {property}");
        return s;
    }

    /// <summary>GetOption for a boolean: null when absent.</summary>
    public static bool? GetBoolOption(JsObject options, string property)
    {
        if (options is null)
            return null;
        var v = options.Get(property);
        return v.IsUndefined ? null : Conversions.ToBoolean(v);
    }

    /// <summary>GetNumberOption / DefaultNumberOption: an integer in [min, max], or the fallback when absent.</summary>
    public static int? GetNumberOption(JsObject options, string property, int min, int max, int? fallback)
    {
        if (options is null)
            return fallback;
        return DefaultNumberOption(options.Get(property), min, max, fallback, property);
    }

    public static int? DefaultNumberOption(JsValue v, int min, int max, int? fallback, string property)
    {
        if (v.IsUndefined)
            return fallback;
        double d = Conversions.ToNumber(v);
        if (double.IsNaN(d) || d < min || d > max)
            throw JsException.RangeError($"{property} value is out of range.");
        return (int)Math.Floor(d);
    }

    /// <summary>A built-in Intl constructor: callable without <c>new</c> where the specification allows it.</summary>
    public static NativeFunction Constructor(Realm r, JsObject intl, string name, int length, JsObject proto, Func<JsValue, JsValue, JsObject, JsObject> create, bool callable)
    {
        var c = new NativeFunction(r, name, length,
            callable
                ? (_, a) => create(Arg(a, 0), Arg(a, 1), null)
                : (_, _) => throw JsException.TypeError($"Constructor Intl.{name} requires 'new'"),
            (a, nt) => create(Arg(a, 0), Arg(a, 1), nt));
        c.AddProperty("prototype", new JsValue(proto), PropertyFlags.None);
        r.IntlPrototypes[name] = proto;
        proto.AddProperty("constructor", new JsValue(c), PropertyFlags.Hidden);
        intl.AddProperty(name, new JsValue(c), PropertyFlags.Hidden);
        r.Method(c, "supportedLocalesOf", 1, (_, a) => SupportedLocalesOf(r, Arg(a, 0), Arg(a, 1)));
        return c;
    }

    /// <summary>A resolvedOptions object: the pairs in order, those with a null value left out.</summary>
    public static JsObject Options(Realm r, params (string Key, object Value)[] pairs)
    {
        var o = r.NewObject();
        foreach (var (k, v) in pairs)
        {
            JsValue value = v switch
            {
                null => JsValue.Undefined,
                string s => s,
                bool b => b,
                int i => i,
                JsValue j => j,
                JsObject obj => obj,
                _ => throw new ArgumentException("option value " + v),
            };
            if (v is not null)
                o.CreateDataProperty(k, value);
        }
        return o;
    }

    public static string Join(IEnumerable<(string Type, string Value)> parts)
    {
        var sb = new StringBuilder();
        foreach (var (_, v) in parts)
            sb.Append(v);
        return sb.ToString();
    }

    public static JsValue PartsArray(Realm r, IEnumerable<(string Type, string Value)> parts) =>
        r.NewArray(parts.Select(p =>
        {
            var o = r.NewObject();
            o.CreateDataProperty("type", p.Type);
            o.CreateDataProperty("value", p.Value);
            return new JsValue(o);
        }));
}

/// <summary>Intl.Collator (ECMA-402 §10) over <see cref="CompareInfo"/>.</summary>
sealed class IntlCollator(Shape shape) : JsObject(shape)
{
    public Intl.Resolved Locale;
    public string Usage, Sensitivity, CaseFirst;
    public bool IgnorePunctuation, Numeric;
    public CompareOptions Options;
    public JsFunction BoundCompare;

    public static void Install(Realm r, JsObject intl)
    {
        var proto = r.NewObject();
        Intl.Constructor(r, intl, "Collator", 0, proto, (locales, options, nt) => Create(r, locales, options, nt), callable: true);
        r.Getter(proto, "compare", (t, _) =>
        {
            var c = This(t, "compare");
            return c.BoundCompare ??= new NativeFunction(r, "", 2, (_, a) => c.Compare(Conversions.ToString(Arg(a, 0)), Conversions.ToString(Arg(a, 1))));
        });
        r.Method(proto, "resolvedOptions", 0, (t, _) =>
        {
            var c = This(t, "resolvedOptions");
            return Intl.Options(r, ("locale", c.Locale.Locale), ("usage", c.Usage), ("sensitivity", c.Sensitivity),
                ("ignorePunctuation", c.IgnorePunctuation), ("collation", "default"), ("numeric", c.Numeric), ("caseFirst", c.CaseFirst));
        });
        proto.AddProperty(JsSymbol.ToStringTag, "Intl.Collator", PropertyFlags.Configurable);
    }

    static IntlCollator This(JsValue t, string method) =>
        t.O as IntlCollator ?? throw JsException.TypeError($"Method Intl.Collator.prototype.{method} called on incompatible receiver {Conversions.ToDisplayString(t)}");

    public static IntlCollator Create(Realm r, JsValue locales, JsValue options, JsObject newTarget)
    {
        var proto = PrototypeFrom(newTarget, r, static realm => realm.IntlPrototypes["Collator"]);
        var c = new IntlCollator(Shape.Root(proto, 0));
        var requested = Intl.CanonicalizeLocaleList(locales);
        var o = Intl.OptionsObject(options);
        c.Usage = Intl.GetOption(o, "usage", ["sort", "search"], "sort");
        Intl.GetOption(o, "localeMatcher", ["lookup", "best fit"], "best fit");
        var collation = Intl.GetOption(o, "collation", null, null);
        if (collation is not null && !Regex.IsMatch(collation, "^[a-z0-9]{3,8}(-[a-z0-9]{3,8})*$", RegexOptions.IgnoreCase))
            throw JsException.RangeError("Invalid collation: " + collation);
        bool? numeric = Intl.GetBoolOption(o, "numeric");
        string caseFirst = Intl.GetOption(o, "caseFirst", ["upper", "lower", "false"], null);
        var resolved = Intl.ResolveLocale(requested, ["kn", "kf"], new() { ["kn"] = numeric is { } n ? (n ? "true" : "false") : null, ["kf"] = caseFirst });
        c.Locale = resolved;
        c.Numeric = resolved.Keywords.TryGetValue("kn", out var kn) && kn == "true";
        c.CaseFirst = resolved.Keywords.TryGetValue("kf", out var kf) && kf is "upper" or "lower" ? kf : "false";
        c.Sensitivity = Intl.GetOption(o, "sensitivity", ["base", "accent", "case", "variant"], "variant");
        c.IgnorePunctuation = Intl.GetBoolOption(o, "ignorePunctuation") ?? false;
        c.Options = c.Sensitivity switch
        {
            "base" => CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth,
            "accent" => CompareOptions.IgnoreCase | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth,
            "case" => CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth,
            _ => CompareOptions.None,
        };
        if (c.IgnorePunctuation)
            c.Options |= CompareOptions.IgnoreSymbols;
        if (c.Numeric)
            c.Options |= CompareOptions.NumericOrdering;
        return c;
    }

    /// <summary>The collator's comparison; canonically equivalent strings compare equal.</summary>
    public int Compare(string x, string y)
    {
        x = x.Normalize(NormalizationForm.FormC);
        y = y.Normalize(NormalizationForm.FormC);
        try
        {
            return Math.Sign(Locale.Culture.CompareInfo.Compare(x, y, Options));
        }
        catch (ArgumentException)
        {
            // An option the culture's collation cannot take (NumericOrdering under invariant globalization).
            return Math.Sign(Locale.Culture.CompareInfo.Compare(x, y, Options & ~CompareOptions.NumericOrdering));
        }
    }
}
