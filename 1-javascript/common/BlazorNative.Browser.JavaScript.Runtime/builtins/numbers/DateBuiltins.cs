using static BlazorNative.Browser.JavaScript.Builtins;
using static BlazorNative.Browser.JavaScript.DateMath;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// Date and Date.prototype (ECMA-262 §21.4, Annex B.2.3 getYear, setYear and toGMTString). Arithmetic in
/// <see cref="DateMath"/>, strings in <see cref="DateFormat"/>, parsing in <see cref="DateParser"/>. Setters read
/// the time value before coercing their arguments and coerce all of them, in the spec's order, before an invalid time
/// value returns NaN: test262 observes both through valueOf side effects.
/// </summary>
static class DateBuiltins
{
    public static void Install(Realm r)
    {
        var proto = r.DatePrototype = r.NewObject();
        var ctor = r.Constructor("Date", 7, proto,
            (_, _) => DateFormat.ToDateString(Now()),
            (a, nt) =>
            {
                double tv = a.Length switch
                {
                    0 => Now(),
                    1 => TimeClip(TimeFrom(a[0])),
                    _ => TimeClip(Utc(FromFields(a))),
                };
                var p = PrototypeFrom(nt, r, static realm => realm.DatePrototype);
                return new DateObject(Shape.Root(p, 0), tv);
            });
        r.Method(ctor, "now", 0, (_, _) => Now());
        r.Method(ctor, "parse", 1, (_, a) => DateParser.Parse(Conversions.ToString(Arg(a, 0))));
        r.Method(ctor, "UTC", 7, (_, a) => TimeClip(FromFields(a)));

        InstallGetters(r, proto);
        InstallSetters(r, proto);
        InstallStrings(r, proto);
    }

    static void InstallGetters(Realm r, JsObject proto)
    {
        Getter(r, proto, "getTime", t => t);
        r.Method(proto, "valueOf", 0, (t, _) => This(t).Time);
        Getter(r, proto, "getTimezoneOffset", t => (t - LocalTime(t)) / MsPerMinute);
        Getter(r, proto, "getFullYear", t => YearFromTime(LocalTime(t)));
        Getter(r, proto, "getYear", t => YearFromTime(LocalTime(t)) - 1900);
        Getter(r, proto, "getMonth", t => MonthFromTime(LocalTime(t)));
        Getter(r, proto, "getDate", t => DateFromTime(LocalTime(t)));
        Getter(r, proto, "getDay", t => WeekDay(LocalTime(t)));
        Getter(r, proto, "getHours", t => HourFromTime(LocalTime(t)));
        Getter(r, proto, "getMinutes", t => MinFromTime(LocalTime(t)));
        Getter(r, proto, "getSeconds", t => SecFromTime(LocalTime(t)));
        Getter(r, proto, "getMilliseconds", t => MsFromTime(LocalTime(t)));
        Getter(r, proto, "getUTCFullYear", YearFromTime);
        Getter(r, proto, "getUTCMonth", t => MonthFromTime(t));
        Getter(r, proto, "getUTCDate", t => DateFromTime(t));
        Getter(r, proto, "getUTCDay", t => WeekDay(t));
        Getter(r, proto, "getUTCHours", t => HourFromTime(t));
        Getter(r, proto, "getUTCMinutes", t => MinFromTime(t));
        Getter(r, proto, "getUTCSeconds", t => SecFromTime(t));
        Getter(r, proto, "getUTCMilliseconds", t => MsFromTime(t));
    }

    static void InstallSetters(Realm r, JsObject proto)
    {
        r.Method(proto, "setTime", 1, (t, a) =>
        {
            var d = This(t);
            return d.Time = TimeClip(Conversions.ToNumber(Arg(a, 0)));
        });
        foreach (bool local in (ReadOnlySpan<bool>)[true, false])
        {
            string utc = local ? "" : "UTC";
            // §21.4.4.20–.28: setters of time fields read the fields they are not given from the current time,
            // and leave an invalid date invalid.
            TimeSetter(r, proto, $"set{utc}Milliseconds", 1, local, 3);
            TimeSetter(r, proto, $"set{utc}Seconds", 2, local, 2);
            TimeSetter(r, proto, $"set{utc}Minutes", 3, local, 1);
            TimeSetter(r, proto, $"set{utc}Hours", 4, local, 0);
            r.Method(proto, $"set{utc}Date", 1, (t, a) =>
            {
                var d = This(t);
                double tv = d.Time;
                double dt = Conversions.ToNumber(Arg(a, 0));
                if (double.IsNaN(tv))
                    return double.NaN;
                double lt = local ? LocalTime(tv) : tv;
                return Store(d, MakeDate(MakeDay(YearFromTime(lt), MonthFromTime(lt), dt), TimeWithinDay(lt)), local);
            });
            r.Method(proto, $"set{utc}Month", 2, (t, a) =>
            {
                var d = This(t);
                double tv = d.Time;
                double m = Conversions.ToNumber(Arg(a, 0));
                double dt = a.Length > 1 ? Conversions.ToNumber(a[1]) : double.NaN;
                if (double.IsNaN(tv))
                    return double.NaN;
                double lt = local ? LocalTime(tv) : tv;
                if (a.Length <= 1)
                    dt = DateFromTime(lt);
                return Store(d, MakeDate(MakeDay(YearFromTime(lt), m, dt), TimeWithinDay(lt)), local);
            });
            r.Method(proto, $"set{utc}FullYear", 3, (t, a) =>
            {
                var d = This(t);
                double tv = d.Time;
                double y = Conversions.ToNumber(Arg(a, 0));
                // An invalid date starts from +0 here, unlike the other setters.
                double lt = double.IsNaN(tv) ? 0 : local ? LocalTime(tv) : tv;
                double m = a.Length > 1 ? Conversions.ToNumber(a[1]) : MonthFromTime(lt);
                double dt = a.Length > 2 ? Conversions.ToNumber(a[2]) : DateFromTime(lt);
                return Store(d, MakeDate(MakeDay(y, m, dt), TimeWithinDay(lt)), local);
            });
        }
        r.Method(proto, "setYear", 1, (t, a) =>
        {
            var d = This(t);
            double tv = d.Time;
            double y = Conversions.ToNumber(Arg(a, 0));
            double lt = double.IsNaN(tv) ? 0 : LocalTime(tv);
            double year = MakeFullYear(y);
            if (double.IsNaN(year))
                return d.Time = double.NaN;
            return Store(d, MakeDate(MakeDay(year, MonthFromTime(lt), DateFromTime(lt)), TimeWithinDay(lt)), true);
        });
    }

    static void InstallStrings(Realm r, JsObject proto)
    {
        StringMethod(r, proto, "toString", DateFormat.ToDateString);
        StringMethod(r, proto, "toDateString", DateFormat.DateString);
        StringMethod(r, proto, "toTimeString", DateFormat.TimeString);
        LocaleMethod(r, proto, "toLocaleString", "any", "all");
        LocaleMethod(r, proto, "toLocaleDateString", "date", "date");
        LocaleMethod(r, proto, "toLocaleTimeString", "time", "time");
        var toUtc = StringMethod(r, proto, "toUTCString", DateFormat.UtcString);
        proto.AddProperty("toGMTString", new JsValue(toUtc), PropertyFlags.Hidden);
        r.Method(proto, "toISOString", 0, (t, _) =>
        {
            double tv = This(t).Time;
            return double.IsNaN(tv) ? throw JsException.RangeError("Invalid time value") : DateFormat.IsoString(tv);
        });
        r.Method(proto, "toJSON", 1, (t, _) =>
        {
            var o = Conversions.ToObject(t);
            var tv = Conversions.ToPrimitive(new JsValue(o), Conversions.PreferredType.Number);
            if (tv.IsNumber && !double.IsFinite(tv.D))
                return JsValue.Null;
            return RequireCallable(o.Get("toISOString"), "Date.prototype.toJSON").Call0(new JsValue(o));
        });
        var toPrimitive = new NativeFunction(r, "[Symbol.toPrimitive]", 1, (t, a) =>
        {
            var o = RequireObject(t, "Date.prototype[Symbol.toPrimitive]");
            return (Arg(a, 0).O as string) switch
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

    static void Getter(Realm r, JsObject proto, string name, Func<double, double> field) =>
        r.Method(proto, name, 0, (t, _) =>
        {
            double tv = This(t).Time;
            return double.IsNaN(tv) ? double.NaN : field(tv);
        });

    /// <summary>The toLocale*String methods (ECMA-402 §20.4): through Intl.DateTimeFormat with ToDateTimeOptions' defaults.</summary>
    static void LocaleMethod(Realm r, JsObject proto, string name, string required, string defaults) =>
        r.Method(proto, name, 0, (t, a) =>
        {
            double tv = This(t).Time;
            if (double.IsNaN(tv))
                return DateFormat.InvalidDate;
            return Intl.Join(IntlDateTimeFormat.Create(r, Arg(a, 0), Arg(a, 1), null, required, defaults).FormatToParts(tv));
        });

    static NativeFunction StringMethod(Realm r, JsObject proto, string name, Func<double, string> format) =>
        r.Method(proto, name, 0, (t, _) =>
        {
            double tv = This(t).Time;
            return double.IsNaN(tv) ? DateFormat.InvalidDate : format(tv);
        });

    /// <summary>
    /// setHours, setMinutes, setSeconds, setMilliseconds and their UTC forms: the arguments are hours, minutes,
    /// seconds, ms from <paramref name="first"/> on, as many as given up to <paramref name="length"/>.
    /// </summary>
    static void TimeSetter(Realm r, JsObject proto, string name, int length, bool local, int first) =>
        r.Method(proto, name, length, (t, a) =>
        {
            var d = This(t);
            double tv = d.Time;
            Span<double> fields = stackalloc double[4];
            int given = Math.Clamp(a.Length, 1, length);
            for (int i = 0; i < given; i++)
                fields[first + i] = Conversions.ToNumber(Arg(a, i));
            if (double.IsNaN(tv))
                return double.NaN;
            double lt = local ? LocalTime(tv) : tv;
            for (int i = 0; i < 4; i++)
            {
                if (i < first || i >= first + given)
                    fields[i] = i switch { 0 => HourFromTime(lt), 1 => MinFromTime(lt), 2 => SecFromTime(lt), _ => MsFromTime(lt) };
            }
            return Store(d, MakeDate(Day(lt), MakeTime(fields[0], fields[1], fields[2], fields[3])), local);
        });

    static double Store(DateObject d, double date, bool local) => d.Time = TimeClip(local ? Utc(date) : date);

    /// <summary>The constructor's and Date.UTC's year, month[, date, hours, minutes, seconds, ms] as a time value, not clipped.</summary>
    static double FromFields(ReadOnlySpan<JsValue> a)
    {
        double y = Conversions.ToNumber(Arg(a, 0));
        double m = a.Length > 1 ? Conversions.ToNumber(a[1]) : 0;
        double dt = a.Length > 2 ? Conversions.ToNumber(a[2]) : 1;
        double h = a.Length > 3 ? Conversions.ToNumber(a[3]) : 0;
        double min = a.Length > 4 ? Conversions.ToNumber(a[4]) : 0;
        double s = a.Length > 5 ? Conversions.ToNumber(a[5]) : 0;
        double ms = a.Length > 6 ? Conversions.ToNumber(a[6]) : 0;
        return MakeDate(MakeDay(MakeFullYear(y), m, dt), MakeTime(h, min, s, ms));
    }

    /// <summary>The time value of the constructor's single argument: a Date's own, a parsed string, or a number.</summary>
    static double TimeFrom(JsValue v)
    {
        if (v.O is DateObject d)
            return d.Time;
        var p = Conversions.ToPrimitive(v);
        return p.O is string s ? DateParser.Parse(s) : Conversions.ToNumber(p);
    }
}
