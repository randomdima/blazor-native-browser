namespace BlazorNative.Browser.JavaScript.RegularExpressions;

/// <summary>A regular expression's flags (ECMA-262 §22.2.3.1), in the order <c>RegExp.prototype.flags</c> lists them.</summary>
[Flags]
public enum RegExpFlags
{
    None = 0,
    HasIndices = 1,
    Global = 2,
    IgnoreCase = 4,
    Multiline = 8,
    DotAll = 16,
    Unicode = 32,
    UnicodeSets = 64,
    Sticky = 128,
}

/// <summary>An early error of a pattern or its flags: a SyntaxError in JavaScript.</summary>
public sealed class RegExpSyntaxException(string message) : Exception(message);

public static class RegExpFlagsParser
{
    /// <summary>The flags of a literal or of the RegExp constructor; a SyntaxError for an unknown or repeated one, or for
    /// <c>u</c> with <c>v</c>.</summary>
    public static RegExpFlags Parse(string flags)
    {
        RegExpFlags result = 0;
        foreach (char c in flags)
        {
            var flag = c switch
            {
                'd' => RegExpFlags.HasIndices,
                'g' => RegExpFlags.Global,
                'i' => RegExpFlags.IgnoreCase,
                'm' => RegExpFlags.Multiline,
                's' => RegExpFlags.DotAll,
                'u' => RegExpFlags.Unicode,
                'v' => RegExpFlags.UnicodeSets,
                'y' => RegExpFlags.Sticky,
                _ => RegExpFlags.None,
            };
            if (flag == RegExpFlags.None || (result & flag) != 0)
                throw new RegExpSyntaxException($"Invalid flags supplied to RegExp constructor '{flags}'");
            result |= flag;
        }
        if ((result & (RegExpFlags.Unicode | RegExpFlags.UnicodeSets)) == (RegExpFlags.Unicode | RegExpFlags.UnicodeSets))
            throw new RegExpSyntaxException($"Invalid flags supplied to RegExp constructor '{flags}'");
        return result;
    }
}
