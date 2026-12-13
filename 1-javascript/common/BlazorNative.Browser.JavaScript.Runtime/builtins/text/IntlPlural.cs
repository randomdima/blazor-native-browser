using System.Globalization;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// Intl.PluralRules (ECMA-402 §16). .NET has no CLDR plural rules, so a small table gives a few language families
/// their cardinal and ordinal categories; every other language takes English's.
/// </summary>
sealed class IntlPlural(Shape shape) : JsObject(shape)
{
    public Intl.Resolved Locale;
    public string Type;
    public IntlDigitOptions Digits;

    public static void Install(Realm r, JsObject intl)
    {
        var proto = r.NewObject();
        Intl.Constructor(r, intl, "PluralRules", 0, proto, (locales, options, nt) => Create(r, locales, options, nt), callable: false);
        r.Method(proto, "select", 1, (t, a) => This(t, "select").Select(Conversions.ToNumber(Arg(a, 0))));
        r.Method(proto, "selectRange", 2, (t, a) =>
        {
            var p = This(t, "selectRange");
            if (Arg(a, 0).IsUndefined || Arg(a, 1).IsUndefined)
                throw JsException.TypeError("selectRange needs a start and an end");
            double x = Conversions.ToNumber(a[0]), y = Conversions.ToNumber(a[1]);
            if (double.IsNaN(x) || double.IsNaN(y))
                throw JsException.RangeError("selectRange: NaN");
            return p.Select(y);
        });
        r.Method(proto, "resolvedOptions", 0, (t, _) =>
        {
            var p = This(t, "resolvedOptions");
            bool sd = p.Digits.MaximumSignificantDigits is not null;
            return Intl.Options(r, ("locale", p.Locale.Locale), ("type", p.Type), ("minimumIntegerDigits", p.Digits.MinimumIntegerDigits),
                ("minimumFractionDigits", sd ? null : p.Digits.MinimumFractionDigits), ("maximumFractionDigits", sd ? null : p.Digits.MaximumFractionDigits),
                ("minimumSignificantDigits", sd ? p.Digits.MinimumSignificantDigits : null), ("maximumSignificantDigits", sd ? p.Digits.MaximumSignificantDigits : null),
                ("pluralCategories", r.NewArray(p.Categories().Select(c => new JsValue(c)))),
                ("roundingIncrement", 1), ("roundingMode", "halfExpand"), ("roundingPriority", "auto"), ("trailingZeroDisplay", "auto"));
        });
        proto.AddProperty(JsSymbol.ToStringTag, "Intl.PluralRules", PropertyFlags.Configurable);
    }

    static IntlPlural This(JsValue t, string method) =>
        t.O as IntlPlural ?? throw JsException.TypeError($"Method Intl.PluralRules.prototype.{method} called on incompatible receiver {Conversions.ToDisplayString(t)}");

    static IntlPlural Create(Realm r, JsValue locales, JsValue options, JsObject newTarget)
    {
        var proto = PrototypeFrom(newTarget, r, static realm => realm.IntlPrototypes["PluralRules"]);
        var p = new IntlPlural(Shape.Root(proto, 0));
        var requested = Intl.CanonicalizeLocaleList(locales);
        var o = Intl.OptionsObject(options);
        Intl.GetOption(o, "localeMatcher", ["lookup", "best fit"], "best fit");
        p.Type = Intl.GetOption(o, "type", ["cardinal", "ordinal"], "cardinal");
        p.Digits = IntlDigitOptions.Read(o, 0, 3, compact: false);
        p.Locale = Intl.ResolveLocale(requested, []);
        return p;
    }

    string Language => Locale.Locale.Split('-')[0];

    string Family => Language switch
    {
        "ja" or "zh" or "ko" or "th" or "vi" or "id" or "ms" or "lo" or "my" => "none",
        "fr" or "hy" or "kab" => "fr",
        "ru" or "uk" or "be" => "ru",
        "pl" => "pl",
        _ => "en",
    };

    IEnumerable<string> Categories() => (Type, Family) switch
    {
        ("ordinal", "en") => ["few", "one", "other", "two"],
        ("ordinal", "fr") => ["one", "other"],
        ("ordinal", _) => ["other"],
        (_, "none") => ["other"],
        (_, "ru" or "pl") => ["few", "many", "one", "other"],
        (_, "fr") => ["many", "one", "other"],
        _ => ["one", "other"],
    };

    /// <summary>ResolvePlural (§16.5.3): the category of the number as it is formatted.</summary>
    string Select(double n)
    {
        if (!double.IsFinite(n))
            return "other";
        var d = Digits.Format(n);
        long i = long.TryParse(d.Integer, NumberStyles.None, CultureInfo.InvariantCulture, out var iv) ? iv : long.MaxValue;
        int v = d.Fraction.Length;
        bool integer = v == 0;
        long mod10 = i % 10, mod100 = i % 100;
        if (Type == "ordinal")
            return Family switch
            {
                "en" => mod10 == 1 && mod100 != 11 ? "one" : mod10 == 2 && mod100 != 12 ? "two" : mod10 == 3 && mod100 != 13 ? "few" : "other",
                "fr" => i == 1 && integer ? "one" : "other",
                _ => "other",
            };
        return Family switch
        {
            "none" => "other",
            "fr" => i is 0 or 1 ? "one" : integer && i != 0 && i % 1000000 == 0 ? "many" : "other",
            "ru" => !integer ? "other" : mod10 == 1 && mod100 != 11 ? "one" : mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14 ? "few" : "many",
            "pl" => !integer ? "other" : i == 1 ? "one" : mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14 ? "few" : "many",
            _ => i == 1 && integer ? "one" : "other",
        };
    }
}
