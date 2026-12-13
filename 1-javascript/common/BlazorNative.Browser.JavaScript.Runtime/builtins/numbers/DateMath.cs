namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// The time value arithmetic of ECMA-262 §21.4.1: days, years, months and fields of a time value, MakeTime, MakeDay,
/// MakeDate, TimeClip, and local time through <see cref="TimeZoneInfo.Local"/>. Time values are doubles of milliseconds
/// since the epoch, covering ±8.64e15 ms (years −271821 to 275760), beyond <see cref="DateTime"/>'s range.
/// </summary>
static class DateMath
{
    public const double MsPerSecond = 1000, MsPerMinute = 60000, MsPerHour = 3600000, MsPerDay = 86400000;
    public const double MaxTime = 8.64e15;

    static readonly int[] DaysBeforeMonth = [0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334, 365];
    static readonly int[] DaysBeforeMonthLeap = [0, 31, 60, 91, 121, 152, 182, 213, 244, 274, 305, 335, 366];

    // 400 Gregorian years repeat the calendar and the weekdays.
    const double MsPerCycle = 146097 * MsPerDay;
    static readonly double MinDateTimeMs = (DateTime.MinValue - DateTime.UnixEpoch).TotalMilliseconds + 2 * MsPerDay;
    static readonly double MaxDateTimeMs = (DateTime.MaxValue - DateTime.UnixEpoch).TotalMilliseconds - 2 * MsPerDay;

    public static double Day(double t) => Math.Floor(t / MsPerDay);

    public static double TimeWithinDay(double t) => Modulo(t, MsPerDay);

    public static double DayFromYear(double y) =>
        365 * (y - 1970) + Math.Floor((y - 1969) / 4) - Math.Floor((y - 1901) / 100) + Math.Floor((y - 1601) / 400);

    public static double TimeFromYear(double y) => MsPerDay * DayFromYear(y);

    public static bool IsLeapYear(double y) => y % 4 == 0 && (y % 100 != 0 || y % 400 == 0);

    public static double YearFromTime(double t)
    {
        double y = Math.Floor(t / (MsPerDay * 365.2425)) + 1970;
        while (TimeFromYear(y) > t)
            y--;
        while (TimeFromYear(y + 1) <= t)
            y++;
        return y;
    }

    public static int MonthFromTime(double t)
    {
        double y = YearFromTime(t);
        int dayInYear = (int)(Day(t) - DayFromYear(y));
        var table = IsLeapYear(y) ? DaysBeforeMonthLeap : DaysBeforeMonth;
        int m = 0;
        while (dayInYear >= table[m + 1])
            m++;
        return m;
    }

    public static int DateFromTime(double t)
    {
        double y = YearFromTime(t);
        int dayInYear = (int)(Day(t) - DayFromYear(y));
        var table = IsLeapYear(y) ? DaysBeforeMonthLeap : DaysBeforeMonth;
        return dayInYear - table[MonthFromTime(t)] + 1;
    }

    public static int WeekDay(double t) => (int)Modulo(Day(t) + 4, 7);

    public static int HourFromTime(double t) => (int)Modulo(Math.Floor(t / MsPerHour), 24);

    public static int MinFromTime(double t) => (int)Modulo(Math.Floor(t / MsPerMinute), 60);

    public static int SecFromTime(double t) => (int)Modulo(Math.Floor(t / MsPerSecond), 60);

    public static int MsFromTime(double t) => (int)Modulo(t, MsPerSecond);

    public static int DaysInMonth(double year, int month)
    {
        var table = IsLeapYear(year) ? DaysBeforeMonthLeap : DaysBeforeMonth;
        return table[month + 1] - table[month];
    }

    /// <summary>§21.4.1.27 MakeTime.</summary>
    public static double MakeTime(double hour, double min, double sec, double ms)
    {
        if (!double.IsFinite(hour) || !double.IsFinite(min) || !double.IsFinite(sec) || !double.IsFinite(ms))
            return double.NaN;
        return Math.Truncate(hour) * MsPerHour + Math.Truncate(min) * MsPerMinute + Math.Truncate(sec) * MsPerSecond + Math.Truncate(ms);
    }

    /// <summary>§21.4.1.28 MakeDay.</summary>
    public static double MakeDay(double year, double month, double date)
    {
        if (!double.IsFinite(year) || !double.IsFinite(month) || !double.IsFinite(date))
            return double.NaN;
        double ym = Math.Truncate(year) + Math.Floor(Math.Truncate(month) / 12);
        // Beyond this no day of the year can be within TimeClip's range, whatever the date adds (as V8).
        if (!double.IsFinite(ym) || Math.Abs(ym) > 1_000_000)
            return double.NaN;
        int mn = (int)Modulo(Math.Truncate(month), 12);
        var table = IsLeapYear(ym) ? DaysBeforeMonthLeap : DaysBeforeMonth;
        return DayFromYear(ym) + table[mn] + Math.Truncate(date) - 1;
    }

    /// <summary>§21.4.1.29 MakeDate.</summary>
    public static double MakeDate(double day, double time)
    {
        double tv = day * MsPerDay + time;
        return double.IsFinite(tv) ? tv : double.NaN;
    }

    /// <summary>§21.4.1.30 MakeFullYear: two-digit years are 1900s.</summary>
    public static double MakeFullYear(double year)
    {
        if (double.IsNaN(year))
            return double.NaN;
        double truncated = Math.Truncate(year);
        return truncated is >= 0 and <= 99 ? 1900 + truncated : year;
    }

    /// <summary>§21.4.1.31 TimeClip.</summary>
    public static double TimeClip(double time) =>
        !double.IsFinite(time) || Math.Abs(time) > MaxTime ? double.NaN : Math.Truncate(time) + 0.0;

    /// <summary>§21.4.1.25 LocalTime.</summary>
    public static double LocalTime(double t) => t + OffsetAtUtc(t);

    /// <summary>
    /// §21.4.1.26 UTC: a local time to a time value. A local time repeated by a backward transition is its earlier
    /// instant; one skipped by a forward transition is read with the offset from before the transition.
    /// </summary>
    public static double Utc(double t)
    {
        if (!double.IsFinite(t))
            return double.NaN;
        double before = OffsetAtUtc(t - MsPerDay), after = OffsetAtUtc(t + MsPerDay);
        if (before == after)
            return t - before;
        bool beforeValid = OffsetAtUtc(t - before) == before, afterValid = OffsetAtUtc(t - after) == after;
        double offset = beforeValid && afterValid ? Math.Max(before, after)
            : afterValid ? after
            : before;
        return t - offset;
    }

    /// <summary>The local zone's offset from UTC in ms at the time value <paramref name="t"/> (LocalTZA(t, true)).</summary>
    public static double OffsetAtUtc(double t) =>
        double.IsFinite(t) ? TimeZoneInfo.Local.GetUtcOffset(ToDateTime(t)).TotalMilliseconds : 0;

    /// <summary>The local zone's name at <paramref name="t"/>, standard or daylight saving.</summary>
    public static string TimeZoneName(double t)
    {
        var zone = TimeZoneInfo.Local;
        return zone.IsDaylightSavingTime(ToDateTime(t)) ? zone.DaylightName : zone.StandardName;
    }

    /// <summary>
    /// A UTC <see cref="DateTime"/> for <paramref name="t"/>, years beyond DateTime's range moved by whole 400-year
    /// cycles into it: the zone rules for them are implementation-defined (§21.4.1.20), and this keeps calendar and weekday.
    /// </summary>
    internal static DateTime ToDateTime(double t)
    {
        t = Math.Floor(Math.Clamp(t, -MaxTime - 2 * MsPerDay, MaxTime + 2 * MsPerDay));
        if (t < MinDateTimeMs)
            t += Math.Ceiling((MinDateTimeMs - t) / MsPerCycle) * MsPerCycle;
        else if (t > MaxDateTimeMs)
            t -= Math.Ceiling((t - MaxDateTimeMs) / MsPerCycle) * MsPerCycle;
        return new DateTime(DateTime.UnixEpoch.Ticks + (long)t * TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
    }

    static double Modulo(double x, double y)
    {
        double r = x % y;
        return r < 0 ? r + y : r + 0.0;
    }
}
