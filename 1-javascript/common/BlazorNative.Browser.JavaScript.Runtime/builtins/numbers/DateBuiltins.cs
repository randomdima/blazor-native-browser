using System.Globalization;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// Date (ECMA-262 §21.4), the part JS1 needs: the constructor from a time value or now, <c>Date.now</c>,
/// <c>getTime</c>/<c>valueOf</c>, <c>toISOString</c> and <c>@@toPrimitive</c>. The rest (fields, parsing, local time) is JS2.
/// </summary>
static class DateBuiltins
{
    public static void Install(Realm r)
    {
        var proto = r.DatePrototype = r.NewObject();
        var ctor = r.Constructor("Date", 7, proto,
            (_, _) => ToIsoLike(Now()),
            (a, nt) =>
            {
                double time = a.Length == 0 ? Now()
                    : a.Length == 1 ? TimeFrom(a[0])
                    : double.NaN;
                var p = nt is null ? proto : ScriptFunction.PrototypeFrom(nt, r);
                return new DateObject(Shape.Root(p, 0), TimeClip(time));
            });
        r.Method(ctor, "now", 0, (_, _) => Now());
        r.Method(proto, "getTime", 0, (t, _) => This(t).Time);
        r.Method(proto, "valueOf", 0, (t, _) => This(t).Time);
        r.Method(proto, "toISOString", 0, (t, _) =>
        {
            double time = This(t).Time;
            if (double.IsNaN(time))
                throw JsException.RangeError("Invalid time value");
            return DateTime.UnixEpoch.AddMilliseconds(time).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        });
        r.Method(proto, "toString", 0, (t, _) => ToIsoLike(This(t).Time));
        var toPrimitive = new NativeFunction(r, "[Symbol.toPrimitive]", 1, (t, a) =>
        {
            var o = RequireObject(t, "Date.prototype[Symbol.toPrimitive]");
            string hint = Arg(a, 0).O as string;
            return hint switch
            {
                "string" or "default" => Conversions.OrdinaryToPrimitive(o, Conversions.PreferredType.String),
                "number" => Conversions.OrdinaryToPrimitive(o, Conversions.PreferredType.Number),
                _ => throw JsException.TypeError("Invalid hint: " + Conversions.ToDisplayString(Arg(a, 0))),
            };
        });
        proto.AddProperty(JsSymbol.ToPrimitive, new JsValue(toPrimitive), PropertyFlags.Configurable);
    }

    static DateObject This(JsValue t) => t.O as DateObject ?? throw JsException.TypeError("this is not a Date object.");

    static double Now() => Math.Floor((DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds);

    static double TimeFrom(JsValue v)
    {
        if (v.O is DateObject d)
            return d.Time;
        var p = Conversions.ToPrimitive(v);
        if (p.O is string s)
            return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt)
                ? Math.Floor((dt - DateTime.UnixEpoch).TotalMilliseconds)
                : double.NaN;
        return Conversions.ToNumber(p);
    }

    static double TimeClip(double time) => !double.IsFinite(time) || Math.Abs(time) > 8.64e15 ? double.NaN : Math.Truncate(time) + 0.0;

    static string ToIsoLike(double time) => double.IsNaN(time)
        ? "Invalid Date"
        : DateTime.UnixEpoch.AddMilliseconds(time).ToString("ddd MMM dd yyyy HH:mm:ss 'GMT+0000 (Coordinated Universal Time)'", CultureInfo.InvariantCulture);
}
