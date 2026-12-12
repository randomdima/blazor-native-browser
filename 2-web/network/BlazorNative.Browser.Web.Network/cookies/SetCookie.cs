using System.Globalization;

namespace BlazorNative.Browser.Web.Network;

/// <summary>A <c>Set-Cookie</c> header parsed (RFC 6265bis §5.6), before the jar decides whether to store it.</summary>
internal sealed record SetCookie(string Name, string Value)
{
    /// <summary>The <c>Domain</c> attribute, lower-case, its leading dot removed; null when none.</summary>
    public string Domain { get; init; }

    /// <summary>The <c>Path</c> attribute; null when none or not starting with <c>/</c>.</summary>
    public string Path { get; init; }

    /// <summary>When <c>Max-Age</c> or else <c>Expires</c> ends it; null for a session cookie.</summary>
    public DateTimeOffset? Expires { get; init; }

    public bool Secure { get; init; }

    public bool HttpOnly { get; init; }

    public SameSite SameSite { get; init; }

    // §5.6: name and value together, and each attribute's value, at most these many octets.
    private const int MaxNameValue = 4096, MaxAttribute = 1024;

    /// <summary>The cookie a header sets, as of <paramref name="now"/>; null for one to ignore (§5.6's aborts).</summary>
    public static SetCookie Parse(string header, DateTimeOffset now)
    {
        if (header.AsSpan().IndexOfAny('\0', '\r', '\n') >= 0)
            return null;
        int semicolon = header.IndexOf(';');
        string pair = semicolon < 0 ? header : header[..semicolon];
        int equals = pair.IndexOf('=');
        string name = equals < 0 ? "" : pair[..equals].Trim(' ', '\t');
        string value = (equals < 0 ? pair : pair[(equals + 1)..]).Trim(' ', '\t');
        if (name.Length + value.Length == 0 || name.Length + value.Length > MaxNameValue)
            return null;
        var cookie = new SetCookie(name, value);
        DateTimeOffset? expires = null, maxAge = null;
        foreach (string attribute in semicolon < 0 ? [] : header[(semicolon + 1)..].Split(';'))
        {
            int eq = attribute.IndexOf('=');
            string key = (eq < 0 ? attribute : attribute[..eq]).Trim(' ', '\t');
            string val = eq < 0 ? "" : attribute[(eq + 1)..].Trim(' ', '\t');
            if (val.Length > MaxAttribute)
                continue;
            switch (key.ToLowerInvariant())
            {
                case "expires":
                    if (ParseDate(val) is { } date)
                        expires = date;
                    break;
                case "max-age":
                    if (val.Length > 0 && (char.IsAsciiDigit(val[0]) || val[0] == '-') && long.TryParse(val, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long seconds))
                        maxAge = seconds <= 0 ? DateTimeOffset.MinValue : now.AddSeconds(Math.Min(seconds, 400L * 24 * 3600));
                    break;
                case "domain":
                    if (val.Length > 0)
                        cookie = cookie with { Domain = val.TrimStart('.').ToLowerInvariant() };
                    break;
                case "path":
                    cookie = cookie with { Path = val.StartsWith('/') ? val : null };
                    break;
                case "secure":
                    cookie = cookie with { Secure = true };
                    break;
                case "httponly":
                    cookie = cookie with { HttpOnly = true };
                    break;
                case "samesite":
                    cookie = cookie with
                    {
                        SameSite = val.ToLowerInvariant() switch { "none" => SameSite.None, "strict" => SameSite.Strict, "lax" => SameSite.Lax, _ => SameSite.Default },
                    };
                    break;
            }
        }
        // §5.5: an expiry more than 400 days ahead is cut to 400 days.
        DateTimeOffset limit = now.AddDays(400);
        DateTimeOffset? end = maxAge ?? expires;
        return cookie with { Expires = end > limit ? limit : end };
    }

    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    /// <summary>A cookie date (§5.1.1): its time, day, month and year tokens in any order; null for one that does not parse.</summary>
    internal static DateTimeOffset? ParseDate(string text)
    {
        int? hour = null, minute = null, second = null, day = null, month = null, year = null;
        foreach (string token in Tokens(text))
        {
            if (hour == null && Time(token) is { } time)
                (hour, minute, second) = time;
            else if (day == null && Digits(token, 1, 2) is { } d)
                day = d;
            else if (month == null && token.Length >= 3 && Array.IndexOf(Months, token[..3].ToLowerInvariant()) is >= 0 and var m)
                month = m + 1;
            else if (year == null && Digits(token, 2, 4) is { } y)
                year = y;
        }
        if (hour == null || day == null || month == null || year == null)
            return null;
        int fullYear = year.Value is >= 70 and <= 99 ? year.Value + 1900 : year.Value is >= 0 and <= 69 ? year.Value + 2000 : year.Value;
        if (fullYear < 1601 || day < 1 || day > 31 || hour > 23 || minute > 59 || second > 59 || day > DateTime.DaysInMonth(fullYear, month.Value))
            return null;
        return new DateTimeOffset(fullYear, month.Value, day.Value, hour.Value, minute.Value, second.Value, TimeSpan.Zero);

        static IEnumerable<string> Tokens(string text)
        {
            int start = -1;
            for (int i = 0; i <= text.Length; i++)
            {
                bool delimiter = i == text.Length || IsDelimiter(text[i]);
                if (!delimiter && start < 0)
                    start = i;
                else if (delimiter && start >= 0)
                {
                    yield return text[start..i];
                    start = -1;
                }
            }
        }

        static bool IsDelimiter(char c) => c == '\t' || c is >= ' ' and <= '/' || c is >= ';' and <= '@' || c is >= '[' and <= '`' || c is >= '{' and <= '~';

        // 1–2 digits, then anything not a digit.
        static int? Digits(string token, int min, int max)
        {
            int n = 0;
            while (n < token.Length && char.IsAsciiDigit(token[n]))
                n++;
            if (n < min || n > max)
                return null;
            return int.Parse(token.AsSpan(0, n), CultureInfo.InvariantCulture);
        }

        static (int, int, int)? Time(string token)
        {
            string[] parts = token.Split(':');
            if (parts.Length != 3)
                return null;
            int?[] values = [Digits(parts[0], 1, 2), Digits(parts[1], 1, 2), Digits(parts[2], 1, 2)];
            return values[0] is { } h && values[1] is { } m && values[2] is { } s ? (h, m, s) : null;
        }
    }
}
