using System.Globalization;
using static BlazorNative.Browser.JavaScript.Builtins;
using static BlazorNative.Browser.JavaScript.DateMath;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// Intl.DateTimeFormat (ECMA-402 §11): the Gregorian calendar, Latin digits, the culture's month and day names, and
/// en-US's layout of the fields for every locale (month/day/year, a 12-hour clock where the culture uses one).
/// </summary>
sealed class IntlDateTimeFormat(Shape shape) : JsObject(shape)
{
    public Intl.Resolved Locale;
    public string TimeZone, HourCycle, DateStyle, TimeStyle;
    /// <summary>The zone's rules, or null for a fixed offset (<see cref="FixedOffsetMs"/>).</summary>
    public TimeZoneInfo Zone;
    public double FixedOffsetMs;
    /// <summary>The fields shown and their styles, in the order resolvedOptions lists them.</summary>
    public readonly Dictionary<string, string> Fields = [];
    public JsFunction BoundFormat;

    static readonly string[] FieldOrder = ["weekday", "era", "year", "month", "day", "dayPeriod", "hour", "minute", "second", "fractionalSecondDigits", "timeZoneName"];

    public static void Install(Realm r, JsObject intl)
    {
        var proto = r.NewObject();
        Intl.Constructor(r, intl, "DateTimeFormat", 0, proto, (locales, options, nt) => Create(r, locales, options, nt, "any", "date"), callable: true);
        r.Getter(proto, "format", (t, _) =>
        {
            var f = This(t, "format");
            return f.BoundFormat ??= new NativeFunction(r, "", 1, (_, a) => Intl.Join(f.FormatToParts(TimeOf(Arg(a, 0)))));
        });
        r.Method(proto, "formatToParts", 1, (t, a) => Intl.PartsArray(r, This(t, "formatToParts").FormatToParts(TimeOf(Arg(a, 0)))));
        r.Method(proto, "formatRange", 2, (t, a) => Intl.Join(This(t, "formatRange").FormatRange(Arg(a, 0), Arg(a, 1))));
        r.Method(proto, "formatRangeToParts", 2, (t, a) => Intl.PartsArray(r, This(t, "formatRangeToParts").FormatRange(Arg(a, 0), Arg(a, 1))));
        r.Method(proto, "resolvedOptions", 0, (t, _) => This(t, "resolvedOptions").ResolvedOptions(r));
        proto.AddProperty(JsSymbol.ToStringTag, "Intl.DateTimeFormat", PropertyFlags.Configurable);
    }

    static IntlDateTimeFormat This(JsValue t, string method) =>
        t.O as IntlDateTimeFormat ?? throw JsException.TypeError($"Method Intl.DateTimeFormat.prototype.{method} called on incompatible receiver {Conversions.ToDisplayString(t)}");

    /// <summary>The time value to format: now when undefined, a RangeError when not a valid time.</summary>
    static double TimeOf(JsValue date)
    {
        double x = date.IsUndefined ? Math.Floor((DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds) : Conversions.ToNumber(date);
        x = TimeClip(x);
        return double.IsNaN(x) ? throw JsException.RangeError("Invalid time value") : x;
    }

    List<(string, string)> FormatRange(JsValue start, JsValue end)
    {
        if (start.IsUndefined || end.IsUndefined)
            throw JsException.TypeError("formatRange needs a start and an end date");
        var a = FormatToParts(TimeOf(start));
        var b = FormatToParts(TimeOf(end));
        if (Intl.Join(a) == Intl.Join(b))
            return a;
        a.Add(("literal", " – "));
        a.AddRange(b);
        return a;
    }

    /// <summary>CreateDateTimeFormat (§11.1.2), with ToDateTimeOptions' defaults (<paramref name="required"/>,
    /// <paramref name="defaults"/>: any/date/time, date/time/all) for the toLocale* methods.</summary>
    public static IntlDateTimeFormat Create(Realm r, JsValue locales, JsValue options, JsObject newTarget, string required, string defaults)
    {
        var proto = PrototypeFrom(newTarget, r, static realm => realm.IntlPrototypes["DateTimeFormat"]);
        var f = new IntlDateTimeFormat(Shape.Root(proto, 0));
        var requested = Intl.CanonicalizeLocaleList(locales);
        var o = options.IsUndefined ? null : Conversions.ToObject(options);
        Intl.GetOption(o, "localeMatcher", ["lookup", "best fit"], "best fit");
        string calendar = Intl.GetOption(o, "calendar", null, null);
        if (calendar is not null && !System.Text.RegularExpressions.Regex.IsMatch(calendar, "^[a-z0-9]{3,8}(-[a-z0-9]{3,8})*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw JsException.RangeError("Invalid calendar: " + calendar);
        string nu = Intl.GetOption(o, "numberingSystem", null, null);
        if (nu is not null && !System.Text.RegularExpressions.Regex.IsMatch(nu, "^[a-z0-9]{3,8}(-[a-z0-9]{3,8})*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw JsException.RangeError("Invalid numberingSystem: " + nu);
        bool? hour12 = Intl.GetBoolOption(o, "hour12");
        string hourCycle = Intl.GetOption(o, "hourCycle", ["h11", "h12", "h23", "h24"], null);
        if (hour12 is not null)
            hourCycle = null;
        f.Locale = Intl.ResolveLocale(requested, ["hc"], new() { ["hc"] = hourCycle });
        var tz = o is null ? JsValue.Undefined : o.Get("timeZone");
        (f.TimeZone, f.Zone, f.FixedOffsetMs) = tz.IsUndefined ? DefaultZone() : ResolveZone(Conversions.ToString(tz));
        foreach (var (name, values) in (ReadOnlySpan<(string, string[])>)
            [("weekday", ["narrow", "short", "long"]), ("era", ["narrow", "short", "long"]), ("year", ["2-digit", "numeric"]),
             ("month", ["2-digit", "numeric", "narrow", "short", "long"]), ("day", ["2-digit", "numeric"]),
             ("dayPeriod", ["narrow", "short", "long"]), ("hour", ["2-digit", "numeric"]), ("minute", ["2-digit", "numeric"]),
             ("second", ["2-digit", "numeric"])])
        {
            if (Intl.GetOption(o, name, values, null) is { } v)
                f.Fields[name] = v;
        }
        if (Intl.GetNumberOption(o, "fractionalSecondDigits", 1, 3, null) is int fsd)
            f.Fields["fractionalSecondDigits"] = fsd.ToString(CultureInfo.InvariantCulture);
        if (Intl.GetOption(o, "timeZoneName", ["short", "long", "shortOffset", "longOffset", "shortGeneric", "longGeneric"], null) is { } tzn)
            f.Fields["timeZoneName"] = tzn;
        Intl.GetOption(o, "formatMatcher", ["basic", "best fit"], "best fit");
        f.DateStyle = Intl.GetOption(o, "dateStyle", ["full", "long", "medium", "short"], null);
        f.TimeStyle = Intl.GetOption(o, "timeStyle", ["full", "long", "medium", "short"], null);
        if (f.DateStyle is not null || f.TimeStyle is not null)
        {
            if (f.Fields.Count > 0)
                throw JsException.TypeError("dateStyle and timeStyle cannot be combined with other date and time options");
            if (required == "date" && f.DateStyle is null || required == "time" && f.TimeStyle is null)
                throw JsException.TypeError("Invalid option: this method needs a " + required + "Style");
            ApplyStyles(f);
        }
        else
        {
            bool needDefaults = true;
            if (required is "date" or "any" && f.Fields.Keys.Any(k => k is "weekday" or "year" or "month" or "day"))
                needDefaults = false;
            if (required is "time" or "any" && f.Fields.Keys.Any(k => k is "dayPeriod" or "hour" or "minute" or "second" or "fractionalSecondDigits"))
                needDefaults = false;
            if (needDefaults && defaults is "date" or "all")
                f.Fields["year"] = f.Fields["month"] = f.Fields["day"] = "numeric";
            if (needDefaults && defaults is "time" or "all")
                f.Fields["hour"] = f.Fields["minute"] = f.Fields["second"] = "numeric";
        }
        if (f.Fields.ContainsKey("hour"))
        {
            bool twelve = hour12 ?? (f.Locale.Keywords.TryGetValue("hc", out var hc) ? hc is "h11" or "h12" : CultureTwelveHour(f.Locale.Culture));
            f.HourCycle = hour12 is null && f.Locale.Keywords.TryGetValue("hc", out var hcv) ? hcv : twelve ? "h12" : "h23";
        }
        return f;
    }

    static bool CultureTwelveHour(CultureInfo c) =>
        c.Name.Length == 0 || c.DateTimeFormat.ShortTimePattern.Contains('h') || c.DateTimeFormat.ShortTimePattern.Contains('t');

    static void ApplyStyles(IntlDateTimeFormat f)
    {
        switch (f.DateStyle)
        {
            case "full": f.Fields["weekday"] = "long"; f.Fields["year"] = "numeric"; f.Fields["month"] = "long"; f.Fields["day"] = "numeric"; break;
            case "long": f.Fields["year"] = "numeric"; f.Fields["month"] = "long"; f.Fields["day"] = "numeric"; break;
            case "medium": f.Fields["year"] = "numeric"; f.Fields["month"] = "short"; f.Fields["day"] = "numeric"; break;
            case "short": f.Fields["year"] = "2-digit"; f.Fields["month"] = "numeric"; f.Fields["day"] = "numeric"; break;
        }
        if (f.TimeStyle is not null)
        {
            f.Fields["hour"] = "numeric";
            f.Fields["minute"] = "2-digit";
            if (f.TimeStyle != "short")
                f.Fields["second"] = "2-digit";
            if (f.TimeStyle is "full" or "long")
                f.Fields["timeZoneName"] = f.TimeStyle == "full" ? "long" : "short";
        }
    }

    static (string, TimeZoneInfo, double) DefaultZone()
    {
        var local = TimeZoneInfo.Local;
        if (local.HasIanaId && local.Id != "Etc/UTC" && local.Id != "UTC")
            return (local.Id, local, 0);
        return ("UTC", TimeZoneInfo.Utc, 0);
    }

    /// <summary>A time zone option: UTC's names, an offset (±HH:MM), or an IANA name .NET knows; a RangeError otherwise.</summary>
    static (string, TimeZoneInfo, double) ResolveZone(string name)
    {
        if (name.Equals("UTC", StringComparison.OrdinalIgnoreCase) || name.Equals("Etc/UTC", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Etc/GMT", StringComparison.OrdinalIgnoreCase) || name.Equals("GMT", StringComparison.OrdinalIgnoreCase))
            return ("UTC", TimeZoneInfo.Utc, 0);
        var m = System.Text.RegularExpressions.Regex.Match(name, @"^([+-])([01][0-9]|2[0-3])(?::?([0-5][0-9]))?$");
        if (m.Success)
        {
            int minutes = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 60 + (m.Groups[3].Success ? int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) : 0);
            if (m.Groups[1].Value == "-")
                minutes = -minutes;
            string id = $"{(minutes < 0 ? '-' : '+')}{Math.Abs(minutes) / 60:00}:{Math.Abs(minutes) % 60:00}";
            return (id, null, minutes * 60000.0);
        }
        try
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(name);
            return (zone.HasIanaId ? zone.Id : name, zone, 0);
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw JsException.RangeError("Invalid time zone specified: " + name);
        }
    }

    JsObject ResolvedOptions(Realm r)
    {
        var pairs = new List<(string, object)> { ("locale", Locale.Locale), ("calendar", "gregory"), ("numberingSystem", "latn"), ("timeZone", TimeZone) };
        if (HourCycle is not null)
        {
            pairs.Add(("hourCycle", HourCycle));
            pairs.Add(("hour12", HourCycle is "h11" or "h12"));
        }
        if (DateStyle is null && TimeStyle is null)
            foreach (var k in FieldOrder)
                if (Fields.TryGetValue(k, out var v))
                    pairs.Add((k, k == "fractionalSecondDigits" ? int.Parse(v, CultureInfo.InvariantCulture) : v));
        pairs.Add(("dateStyle", DateStyle));
        pairs.Add(("timeStyle", TimeStyle));
        return Intl.Options(r, [.. pairs]);
    }

    /// <summary>FormatDateTimePattern: the fields of the time value in the format's zone.</summary>
    public List<(string, string)> FormatToParts(double tv)
    {
        var dtf = Locale.Culture.DateTimeFormat;
        double offset = Zone is null ? FixedOffsetMs : Zone.GetUtcOffset(ToDateTime(tv)).TotalMilliseconds;
        double t = tv + offset;
        int year = (int)YearFromTime(t), month = MonthFromTime(t), day = DateFromTime(t), weekday = WeekDay(t);
        int hour = HourFromTime(t), minute = MinFromTime(t), second = SecFromTime(t), ms = MsFromTime(t);
        var parts = new List<(string, string)>();
        void Literal(string s)
        {
            if (parts.Count > 0)
                parts.Add(("literal", s));
        }
        static string Num(int v, string style) => style == "2-digit" ? (Math.Abs(v) % 100).ToString("00", CultureInfo.InvariantCulture) : v.ToString(CultureInfo.InvariantCulture);
        bool textMonth = Fields.TryGetValue("month", out var monthStyle) && monthStyle is "narrow" or "short" or "long";
        if (Fields.TryGetValue("weekday", out var wd))
            parts.Add(("weekday", wd switch { "long" => dtf.DayNames[weekday], "short" => dtf.AbbreviatedDayNames[weekday], _ => dtf.DayNames[weekday][..1] }));
        bool hasDate = Fields.ContainsKey("year") || Fields.ContainsKey("month") || Fields.ContainsKey("day");
        if (hasDate)
        {
            Literal(", ");
            int start = parts.Count;
            if (textMonth)
            {
                if (monthStyle is { } ms2)
                    parts.Add(("month", ms2 switch { "long" => dtf.MonthGenitiveNames[month] is { Length: > 0 } g && Fields.ContainsKey("day") ? g : dtf.MonthNames[month], "short" => dtf.AbbreviatedMonthNames[month], _ => dtf.MonthNames[month][..1] }));
                if (Fields.TryGetValue("day", out var ds))
                {
                    if (parts.Count > start)
                        parts.Add(("literal", " "));
                    parts.Add(("day", Num(day, ds)));
                }
                if (Fields.TryGetValue("year", out var ys))
                {
                    if (parts.Count > start)
                        parts.Add(("literal", Fields.ContainsKey("day") ? ", " : " "));
                    parts.Add(("year", Num(year, ys)));
                }
            }
            else
            {
                foreach (char c in NumericOrder(dtf))
                {
                    string key = c switch { 'M' => "month", 'd' => "day", _ => "year" };
                    if (!Fields.TryGetValue(key, out var style))
                        continue;
                    if (parts.Count > start)
                        parts.Add(("literal", "/"));
                    parts.Add((key, Num(key == "month" ? month + 1 : key == "day" ? day : year, style)));
                }
            }
            if (Fields.TryGetValue("era", out var era))
                parts.Add(("literal", " "));
            if (era is not null)
                parts.Add(("era", year > 0 ? (era == "long" ? "Anno Domini" : era == "short" ? "AD" : "A") : (era == "long" ? "Before Christ" : era == "short" ? "BC" : "B")));
        }
        if (Fields.TryGetValue("hour", out var hs) || Fields.ContainsKey("minute") || Fields.ContainsKey("second"))
        {
            Literal(", ");
            int start = parts.Count;
            if (hs is not null)
            {
                int h = HourCycle switch { "h11" => hour % 12, "h12" => hour % 12 == 0 ? 12 : hour % 12, "h24" => hour == 0 ? 24 : hour, _ => hour };
                parts.Add(("hour", Num(h, HourCycle is "h23" or "h24" && hs == "numeric" && Fields.ContainsKey("minute") ? "2-digit" : hs)));
            }
            if (Fields.ContainsKey("minute"))
            {
                if (parts.Count > start)
                    parts.Add(("literal", ":"));
                parts.Add(("minute", Num(minute, hs is not null || Fields.ContainsKey("second") ? "2-digit" : Fields["minute"])));
            }
            if (Fields.ContainsKey("second"))
            {
                if (parts.Count > start)
                    parts.Add(("literal", ":"));
                parts.Add(("second", Num(second, parts.Count > start + 1 ? "2-digit" : Fields["second"])));
            }
            if (Fields.TryGetValue("fractionalSecondDigits", out var fsd))
            {
                parts.Add(("literal", "."));
                parts.Add(("fractionalSecond", ms.ToString("000", CultureInfo.InvariantCulture)[..int.Parse(fsd, CultureInfo.InvariantCulture)]));
            }
            if (hs is not null && HourCycle is "h11" or "h12")
            {
                parts.Add(("literal", " "));
                parts.Add(("dayPeriod", hour < 12 ? (dtf.AMDesignator is { Length: > 0 } am ? am : "AM") : (dtf.PMDesignator is { Length: > 0 } pm ? pm : "PM")));
            }
        }
        else if (Fields.TryGetValue("fractionalSecondDigits", out var onlyFsd))
        {
            Literal(", ");
            parts.Add(("fractionalSecond", ms.ToString("000", CultureInfo.InvariantCulture)[..int.Parse(onlyFsd, CultureInfo.InvariantCulture)]));
        }
        if (Fields.TryGetValue("timeZoneName", out var tzn))
        {
            Literal(" ");
            parts.Add(("timeZoneName", ZoneName(tzn, offset)));
        }
        return parts;
    }

    string ZoneName(string style, double offsetMs)
    {
        if (TimeZone == "UTC")
            return style switch { "long" => "Coordinated Universal Time", "longOffset" => "GMT", _ => "UTC" };
        int minutes = (int)(offsetMs / 60000);
        if (minutes == 0)
            return "GMT";
        string sign = minutes < 0 ? "-" : "+";
        int h = Math.Abs(minutes) / 60, m = Math.Abs(minutes) % 60;
        return style is "longOffset" or "long"
            ? $"GMT{sign}{h:00}:{m:00}"
            : m == 0 ? $"GMT{sign}{h}" : $"GMT{sign}{h}:{m:00}";
    }

    /// <summary>The order of month, day and year in the culture's short date pattern; month/day/year when it has none.</summary>
    static string NumericOrder(DateTimeFormatInfo dtf)
    {
        var order = new System.Text.StringBuilder();
        foreach (char c in dtf.ShortDatePattern)
            if (c is 'M' or 'd' or 'y' && order.ToString().IndexOf(c) < 0)
                order.Append(c);
        return order.Length == 3 && dtf != CultureInfo.InvariantCulture.DateTimeFormat ? order.ToString() : "Mdy";
    }
}
