using static BlazorNative.Browser.JavaScript.DateMath;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// Date.parse (§21.4.3.2): the Date Time String Format (§21.4.1.32) exactly, and as a fallback the forms toString and
/// toUTCString produce plus the common legacy ones V8 accepts ("Jan 2 2022 10:00 PM", "1/2/2022", "2022-01-02 10:00",
/// "... GMT+0100 (zone)"). Returns a time value, NaN for anything not recognised or out of range.
/// </summary>
static class DateParser
{
    public static double Parse(string s)
    {
        s = Conversions.TrimJs(s);
        if (TryParseIso(s, out double t))
            return t;
        return ParseLegacy(s);
    }

    /// <summary>
    /// §21.4.1.32: <c>YYYY[-MM[-DD]][THH:mm[:ss[.sss]][Z|±HH:mm]]</c>, the year also as <c>±YYYYYY</c>. A date-only
    /// form is UTC, a date-time without an offset local time. False when the string is not of this form at all.
    /// </summary>
    static bool TryParseIso(string s, out double result)
    {
        result = double.NaN;
        int p = 0;
        double year;
        if (p < s.Length && (s[p] == '+' || s[p] == '-'))
        {
            bool negative = s[p++] == '-';
            if (!Digits(s, ref p, 6, out int y))
                return false;
            if (negative && y == 0)
                return true; // -000000 is not a year (§21.4.1.32.2)
            year = negative ? -y : y;
        }
        else if (Digits(s, ref p, 4, out int y))
            year = y;
        else
            return false;

        int month = 1, day = 1, hour = 0, minute = 0, second = 0, ms = 0;
        if (p < s.Length && s[p] == '-')
        {
            p++;
            if (!Digits(s, ref p, 2, out month))
                return false;
            if (p < s.Length && s[p] == '-')
            {
                p++;
                if (!Digits(s, ref p, 2, out day))
                    return false;
            }
        }
        bool dateOnly = true;
        double offset = 0;
        bool hasOffset = false;
        if (p < s.Length && s[p] == 'T')
        {
            dateOnly = false;
            p++;
            if (!Digits(s, ref p, 2, out hour) || p >= s.Length || s[p++] != ':' || !Digits(s, ref p, 2, out minute))
                return false;
            if (p < s.Length && s[p] == ':')
            {
                p++;
                if (!Digits(s, ref p, 2, out second))
                    return false;
                if (p < s.Length && s[p] == '.')
                {
                    p++;
                    int start = p;
                    while (p < s.Length && char.IsAsciiDigit(s[p]))
                    {
                        if (p - start < 3)
                            ms = ms * 10 + (s[p] - '0');
                        p++;
                    }
                    if (p == start)
                        return false;
                    for (int i = p - start; i < 3; i++)
                        ms *= 10;
                }
            }
            if (p < s.Length && s[p] == 'Z')
            {
                p++;
                hasOffset = true;
            }
            else if (p < s.Length && (s[p] == '+' || s[p] == '-'))
            {
                int sign = s[p++] == '-' ? -1 : 1;
                if (!Digits(s, ref p, 2, out int oh) || p >= s.Length || s[p++] != ':' || !Digits(s, ref p, 2, out int om) || oh > 23 || om > 59)
                    return false;
                offset = sign * (oh * MsPerHour + om * MsPerMinute);
                hasOffset = true;
            }
        }
        if (p != s.Length)
            return false;
        if (month is < 1 or > 12 || day < 1 || day > DaysInMonth(year, month - 1) || hour > 24 || minute > 59 || second > 59
            || hour == 24 && (minute != 0 || second != 0 || ms != 0))
            return true;
        double t = MakeDate(MakeDay(year, month - 1, day), MakeTime(hour, minute, second, ms));
        result = TimeClip(dateOnly || hasOffset ? t - offset : Utc(t));
        return true;
    }

    static bool Digits(string s, ref int p, int count, out int value)
    {
        value = 0;
        if (p + count > s.Length)
            return false;
        for (int i = 0; i < count; i++)
        {
            char c = s[p + i];
            if (!char.IsAsciiDigit(c))
                return false;
            value = value * 10 + (c - '0');
        }
        p += count;
        return true;
    }

    static double ParseLegacy(string s)
    {
        double year = double.NaN;
        int month = -1, day = -1, hour = -1, minute = 0, second = 0, ms = 0;
        bool utc = false, seenNumber = false, pm = false, am = false;
        double offset = 0;
        int p = 0;
        while (p < s.Length)
        {
            char c = s[p];
            if (char.IsWhiteSpace(c) || c == ',')
            {
                p++;
                continue;
            }
            if (c == '(')
            {
                for (int depth = 0; p < s.Length; p++)
                {
                    if (s[p] == '(')
                        depth++;
                    else if (s[p] == ')' && --depth == 0)
                        break;
                }
                p++;
                continue;
            }
            if (char.IsAsciiLetter(c))
            {
                int start = p;
                while (p < s.Length && (char.IsAsciiLetter(s[p]) || s[p] == '.'))
                    p++;
                string word = s[start..p].TrimEnd('.').ToLowerInvariant();
                if (word is "am" or "pm")
                {
                    am = word == "am";
                    pm = word == "pm";
                }
                else if (word is "utc" or "gmt" or "ut" or "z")
                    utc = true;
                else if (word == "t" && seenNumber)
                    continue;
                else if (word.Length >= 3 && Array.FindIndex(DateFormat.MonthNames, n => word.StartsWith(n, StringComparison.OrdinalIgnoreCase)) is int m and >= 0)
                    month = m;
                else if (word.Length >= 3 && Array.Exists(DateFormat.DayNames, n => word.StartsWith(n, StringComparison.OrdinalIgnoreCase)))
                    continue;
                else if (seenNumber)
                    return double.NaN;
                continue;
            }
            if ((c == '+' || c == '-') && p + 1 < s.Length && char.IsAsciiDigit(s[p + 1]))
            {
                int sign = c == '-' ? -1 : 1;
                p++;
                int start = p;
                int n = Number(s, ref p);
                if (hour >= 0 || utc)
                {
                    int oh, om;
                    if (p < s.Length && s[p] == ':')
                    {
                        p++;
                        oh = n;
                        om = Number(s, ref p);
                    }
                    else if (p - start <= 2)
                        (oh, om) = (n, 0);
                    else
                        (oh, om) = (n / 100, n % 100);
                    if (oh > 23 || om > 59)
                        return double.NaN;
                    offset = sign * (oh * MsPerHour + om * MsPerMinute);
                    utc = true;
                }
                else if (sign < 0 && double.IsNaN(year))
                    year = -n;
                else
                    return double.NaN;
                seenNumber = true;
                continue;
            }
            if (char.IsAsciiDigit(c))
            {
                seenNumber = true;
                int start = p;
                int n = Number(s, ref p);
                int digits = p - start;
                char next = p < s.Length ? s[p] : '\0';
                if (next == ':')
                {
                    if (hour >= 0)
                        return double.NaN;
                    hour = n;
                    p++;
                    minute = Number(s, ref p);
                    if (p < s.Length && s[p] == ':')
                    {
                        p++;
                        second = Number(s, ref p);
                        if (p < s.Length && s[p] == '.')
                        {
                            p++;
                            int msStart = p;
                            int frac = Number(s, ref p);
                            int fracDigits = p - msStart;
                            ms = fracDigits >= 3 ? (int)(frac / Math.Pow(10, fracDigits - 3)) : frac * (fracDigits == 1 ? 100 : 10);
                        }
                    }
                }
                else if (next == '/' && month < 0)
                {
                    month = n - 1;
                    p++;
                    day = Number(s, ref p);
                    if (p < s.Length && s[p] == '/')
                    {
                        p++;
                        int yStart = p;
                        year = TwoDigitYear(Number(s, ref p), p - yStart);
                    }
                }
                else if (next == '-' && digits >= 3 && double.IsNaN(year) && p + 1 < s.Length && char.IsAsciiDigit(s[p + 1]))
                {
                    year = n;
                    p++;
                    month = Number(s, ref p) - 1;
                    if (p < s.Length && s[p] == '-')
                    {
                        p++;
                        day = Number(s, ref p);
                    }
                }
                else if (digits >= 3 || n > 31 || day >= 0 && double.IsNaN(year))
                {
                    if (!double.IsNaN(year))
                        return double.NaN;
                    year = TwoDigitYear(n, digits);
                }
                else if (day < 0)
                    day = n;
                else
                    return double.NaN;
                continue;
            }
            return double.NaN;
        }
        if (double.IsNaN(year) || month < 0)
            return double.NaN;
        if (day < 0)
            day = 1;
        if (hour < 0)
            hour = 0;
        if (am || pm)
        {
            if (hour > 12)
                return double.NaN;
            hour = hour % 12 + (pm ? 12 : 0);
        }
        if (month > 11 || day is < 1 or > 31 || hour > 24 || minute > 59 || second > 59)
            return double.NaN;
        double t = MakeDate(MakeDay(year, month, day), MakeTime(hour, minute, second, ms));
        return TimeClip(utc ? t - offset : Utc(t));
    }

    static double TwoDigitYear(int n, int digits) => digits > 2 ? n : n < 50 ? 2000 + n : 1900 + n;

    /// <summary>Decimal digits at <paramref name="p"/>, saturating rather than overflowing.</summary>
    static int Number(string s, ref int p)
    {
        long n = 0;
        while (p < s.Length && char.IsAsciiDigit(s[p]))
            n = Math.Min(n * 10 + (s[p++] - '0'), int.MaxValue);
        return (int)n;
    }
}
