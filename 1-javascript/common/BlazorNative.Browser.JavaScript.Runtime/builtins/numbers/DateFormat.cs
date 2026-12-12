using System.Globalization;
using System.Text;
using static BlazorNative.Browser.JavaScript.DateMath;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// The string forms of a time value: toString's (§21.4.4.41.1–.4), toUTCString's (§21.4.4.43), toISOString's
/// (§21.4.1.32) and simple en-US forms for the toLocale* methods. Each takes a valid (not NaN) time value.
/// </summary>
static class DateFormat
{
    public static readonly string[] DayNames = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];
    public static readonly string[] MonthNames = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    public const string InvalidDate = "Invalid Date";

    /// <summary>§21.4.4.41.4 ToDateString: "Tue Feb 01 2022 00:00:00 GMT+0100 (zone)".</summary>
    public static string ToDateString(double tv)
    {
        if (double.IsNaN(tv))
            return InvalidDate;
        double t = LocalTime(tv);
        var sb = new StringBuilder();
        AppendDate(sb, t);
        sb.Append(' ');
        AppendTime(sb, t);
        AppendTimeZone(sb, tv);
        return sb.ToString();
    }

    public static string DateString(double tv)
    {
        var sb = new StringBuilder();
        AppendDate(sb, LocalTime(tv));
        return sb.ToString();
    }

    public static string TimeString(double tv)
    {
        var sb = new StringBuilder();
        AppendTime(sb, LocalTime(tv));
        AppendTimeZone(sb, tv);
        return sb.ToString();
    }

    /// <summary>§21.4.4.43 toUTCString: "Tue, 01 Feb 2022 00:00:00 GMT".</summary>
    public static string UtcString(double tv)
    {
        var sb = new StringBuilder();
        sb.Append(DayNames[WeekDay(tv)]).Append(", ");
        Pad(sb, DateFromTime(tv), 2).Append(' ').Append(MonthNames[MonthFromTime(tv)]).Append(' ');
        AppendYear(sb, YearFromTime(tv)).Append(' ');
        AppendTime(sb, tv);
        return sb.Append(" GMT").ToString();
    }

    /// <summary>§21.4.1.32 Date Time String Format, with an expanded year outside 0–9999.</summary>
    public static string IsoString(double tv)
    {
        var sb = new StringBuilder();
        double year = YearFromTime(tv);
        if (year is >= 0 and <= 9999)
            Pad(sb, (int)year, 4);
        else
            Pad(sb.Append(year < 0 ? '-' : '+'), (int)Math.Abs(year), 6);
        sb.Append('-');
        Pad(sb, MonthFromTime(tv) + 1, 2).Append('-');
        Pad(sb, DateFromTime(tv), 2).Append('T');
        AppendTime(sb, tv).Append('.');
        return Pad(sb, MsFromTime(tv), 3).Append('Z').ToString();
    }

    /// <summary>en-US's "1/2/2022, 3:04:05 PM", the default locale's form.</summary>
    public static string LocaleString(double tv) => LocaleDateString(tv) + ", " + LocaleTimeString(tv);

    public static string LocaleDateString(double tv)
    {
        double t = LocalTime(tv);
        return string.Create(CultureInfo.InvariantCulture, $"{MonthFromTime(t) + 1}/{DateFromTime(t)}/{YearFromTime(t)}");
    }

    public static string LocaleTimeString(double tv)
    {
        double t = LocalTime(tv);
        int h = HourFromTime(t);
        return string.Create(CultureInfo.InvariantCulture,
            $"{(h % 12 == 0 ? 12 : h % 12)}:{MinFromTime(t):D2}:{SecFromTime(t):D2} {(h < 12 ? "AM" : "PM")}");
    }

    static void AppendDate(StringBuilder sb, double t)
    {
        sb.Append(DayNames[WeekDay(t)]).Append(' ').Append(MonthNames[MonthFromTime(t)]).Append(' ');
        Pad(sb, DateFromTime(t), 2).Append(' ');
        AppendYear(sb, YearFromTime(t));
    }

    static StringBuilder AppendYear(StringBuilder sb, double year)
    {
        if (year < 0)
            sb.Append('-');
        return Pad(sb, (int)Math.Abs(year), 4);
    }

    static StringBuilder AppendTime(StringBuilder sb, double t)
    {
        Pad(sb, HourFromTime(t), 2).Append(':');
        Pad(sb, MinFromTime(t), 2).Append(':');
        return Pad(sb, SecFromTime(t), 2);
    }

    /// <summary>§21.4.4.41.3 TimeZoneString: " GMT+0100 (Central European Standard Time)".</summary>
    static void AppendTimeZone(StringBuilder sb, double tv)
    {
        double offset = OffsetAtUtc(tv);
        // Offsets with seconds (local mean time before standard zones) show their whole minutes, as V8.
        int minutes = (int)Math.Truncate(Math.Abs(offset) / MsPerMinute);
        sb.Append(" GMT").Append(offset >= 0 ? '+' : '-');
        Pad(sb, minutes / 60, 2);
        Pad(sb, minutes % 60, 2);
        string name = TimeZoneName(tv);
        if (!string.IsNullOrEmpty(name))
            sb.Append(" (").Append(name).Append(')');
    }

    static StringBuilder Pad(StringBuilder sb, int value, int width)
    {
        string s = value.ToString(CultureInfo.InvariantCulture);
        return sb.Append('0', Math.Max(0, width - s.Length)).Append(s);
    }
}
