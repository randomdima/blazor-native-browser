using BlazorNative.Browser.JavaScript.RegularExpressions;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// Intl.Segmenter (ECMA-402 §18), its %SegmentsPrototype% and %SegmentIteratorPrototype%, over Unicode's default
/// boundaries (<see cref="UnicodeBreaks"/>): every locale segments alike, as no locale's tailoring or dictionary is held.
/// </summary>
sealed class IntlSegmenter(Shape shape) : JsObject(shape)
{
    public Intl.Resolved Locale;
    public BreakGranularity Granularity;

    const string SegmentsKey = "%Segments%", IteratorKey = "%SegmentIterator%";

    public static void Install(Realm r, JsObject intl)
    {
        var proto = r.NewObject();
        Intl.Constructor(r, intl, "Segmenter", 0, proto, (locales, options, nt) => Create(r, locales, options, nt), callable: false);
        r.Method(proto, "resolvedOptions", 0, (t, _) =>
        {
            var s = This(t, "resolvedOptions");
            return Intl.Options(r, ("locale", s.Locale.Locale), ("granularity", Name(s.Granularity)));
        });
        r.Method(proto, "segment", 1, (t, a) =>
        {
            var s = This(t, "segment");
            string text = Conversions.ToString(Arg(a, 0));
            return new Segments(Shape.Root(r.IntlPrototypes[SegmentsKey], 0)) { Granularity = s.Granularity, Text = text };
        });
        proto.AddProperty(JsSymbol.ToStringTag, "Intl.Segmenter", PropertyFlags.Configurable);

        var segments = r.IntlPrototypes[SegmentsKey] = r.NewObject();
        r.Method(segments, "containing", 1, (t, a) =>
        {
            if (t.O is not Segments s)
                throw JsException.TypeError("%Segments.prototype%.containing called on incompatible receiver " + Conversions.ToDisplayString(t));
            double n = Conversions.ToIntegerOrInfinity(Arg(a, 0));
            if (n < 0 || n >= s.Text.Length)
                return JsValue.Undefined;
            int index = (int)n;
            int start = UnicodeBreaks.Previous(s.Text, index, s.Granularity);
            return Data(r, s.Granularity, s.Text, start, UnicodeBreaks.Next(s.Text, start, s.Granularity));
        });
        r.Method(segments, JsSymbol.Iterator, 0, (t, _) =>
        {
            if (t.O is not Segments s)
                throw JsException.TypeError("%Segments.prototype%[@@iterator] called on incompatible receiver " + Conversions.ToDisplayString(t));
            return new SegmentIterator(Shape.Root(r.IntlPrototypes[IteratorKey], 0)) { Granularity = s.Granularity, Text = s.Text };
        });

        var iterator = r.IntlPrototypes[IteratorKey] = new JsObject(Shape.Root(r.IteratorPrototype, 0));
        r.Method(iterator, "next", 0, (t, _) =>
        {
            if (t.O is not SegmentIterator it)
                throw JsException.TypeError("%SegmentIterator.prototype%.next called on incompatible receiver " + Conversions.ToDisplayString(t));
            if (it.Position >= it.Text.Length)
                return IteratorBuiltins.Result(r, JsValue.Undefined, true);
            int start = it.Position, end = UnicodeBreaks.Next(it.Text, start, it.Granularity);
            it.Position = end;
            return IteratorBuiltins.Result(r, Data(r, it.Granularity, it.Text, start, end), false);
        });
        iterator.AddProperty(JsSymbol.ToStringTag, "Segmenter String Iterator", PropertyFlags.Configurable);
    }

    static string Name(BreakGranularity g) => g switch
    {
        BreakGranularity.Word => "word",
        BreakGranularity.Sentence => "sentence",
        _ => "grapheme",
    };

    static IntlSegmenter This(JsValue t, string method) =>
        t.O as IntlSegmenter ?? throw JsException.TypeError($"Method Intl.Segmenter.prototype.{method} called on incompatible receiver {Conversions.ToDisplayString(t)}");

    static IntlSegmenter Create(Realm r, JsValue locales, JsValue options, JsObject newTarget)
    {
        var proto = PrototypeFrom(newTarget, r, static realm => realm.IntlPrototypes["Segmenter"]);
        var s = new IntlSegmenter(Shape.Root(proto, 0));
        var requested = Intl.CanonicalizeLocaleList(locales);
        // GetOptionsObject (§9.2.11): undefined is no options, anything else not an object is refused.
        JsObject o = options.IsUndefined ? null : options.O as JsObject ?? throw JsException.TypeError("Options must be an object");
        Intl.GetOption(o, "localeMatcher", ["lookup", "best fit"], "best fit");
        s.Locale = Intl.ResolveLocale(requested, []);
        s.Granularity = Intl.GetOption(o, "granularity", ["grapheme", "word", "sentence"], "grapheme") switch
        {
            "word" => BreakGranularity.Word,
            "sentence" => BreakGranularity.Sentence,
            _ => BreakGranularity.Grapheme,
        };
        return s;
    }

    /// <summary>CreateSegmentDataObject (§18.7.1).</summary>
    static JsObject Data(Realm r, BreakGranularity granularity, string text, int start, int end)
    {
        var o = r.NewObject();
        o.CreateDataProperty("segment", text[start..end]);
        o.CreateDataProperty("index", start);
        o.CreateDataProperty("input", text);
        if (granularity == BreakGranularity.Word)
            o.CreateDataProperty("isWordLike", UnicodeBreaks.IsWordLike(text, start, end));
        return o;
    }

    /// <summary>A Segments instance (§18.5): the segmenter's granularity and the string.</summary>
    sealed class Segments(Shape shape) : JsObject(shape)
    {
        public BreakGranularity Granularity;
        public string Text;
    }

    /// <summary>A Segment Iterator instance (§18.6): the string and the next segment's start.</summary>
    sealed class SegmentIterator(Shape shape) : JsObject(shape)
    {
        public BreakGranularity Granularity;
        public string Text;
        public int Position;
    }
}
