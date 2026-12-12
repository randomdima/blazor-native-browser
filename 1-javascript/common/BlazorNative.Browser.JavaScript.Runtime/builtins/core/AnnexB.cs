using System.Globalization;
using System.Text;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Annex B's legacy built-ins that web pages still use: <c>Object.prototype.__defineGetter__</c> and its
/// siblings (§B.2.2.2–5), and the global <c>escape</c> and <c>unescape</c> (§B.2.1).</summary>
static class AnnexB
{
    public static void InstallLegacyAccessors(Realm r, JsObject proto)
    {
        r.Method(proto, "__defineGetter__", 2, (t, a) => DefineAccessor(t, a, getter: true));
        r.Method(proto, "__defineSetter__", 2, (t, a) => DefineAccessor(t, a, getter: false));
        r.Method(proto, "__lookupGetter__", 1, (t, a) => LookupAccessor(t, Arg(a, 0), getter: true));
        r.Method(proto, "__lookupSetter__", 1, (t, a) => LookupAccessor(t, Arg(a, 0), getter: false));
    }

    public static void InstallEscape(Realm r)
    {
        r.Method(r.GlobalObject, "escape", 1, (_, a) => Escape(Conversions.ToString(Arg(a, 0))));
        r.Method(r.GlobalObject, "unescape", 1, (_, a) => Unescape(Conversions.ToString(Arg(a, 0))));
    }

    static JsValue DefineAccessor(JsValue t, ReadOnlySpan<JsValue> a, bool getter)
    {
        var o = Conversions.ToObject(t);
        var f = Arg(a, 1).O as JsFunction ?? throw JsException.TypeError($"Object.prototype.__define{(getter ? "G" : "S")}etter__: expecting function");
        var d = new PropertyDescriptor
        {
            Enumerable = true,
            Configurable = true,
            Present = PropertyDescriptor.Fields.Enumerable | PropertyDescriptor.Fields.Configurable | (getter ? PropertyDescriptor.Fields.Get : PropertyDescriptor.Fields.Set),
        };
        if (getter)
            d.Get = f;
        else
            d.Set = f;
        DefineOrThrow(o, Conversions.ToPropertyKey(Arg(a, 0)), d);
        return JsValue.Undefined;
    }

    static JsValue LookupAccessor(JsValue t, JsValue property, bool getter)
    {
        var o = Conversions.ToObject(t);
        var key = Conversions.ToPropertyKey(property);
        for (; o is not null; o = o.GetPrototypeOf())
        {
            if (!o.GetOwnProperty(key, out var d))
                continue;
            var f = d.IsAccessor ? getter ? d.Get : d.Set : null;
            return f is null ? JsValue.Undefined : new JsValue(f);
        }
        return JsValue.Undefined;
    }

    static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (char.IsAsciiLetterOrDigit(c) || c is '@' or '*' or '_' or '+' or '-' or '.' or '/')
                sb.Append(c);
            else if (c < 256)
                sb.Append('%').Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
            else
                sb.Append("%u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    static string Unescape(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '%')
            {
                if (i + 6 <= s.Length && s[i + 1] == 'u' && Hex(s, i + 2, 4) is int u and >= 0)
                {
                    sb.Append((char)u);
                    i += 5;
                    continue;
                }
                if (i + 3 <= s.Length && Hex(s, i + 1, 2) is int b and >= 0)
                {
                    sb.Append((char)b);
                    i += 2;
                    continue;
                }
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>The value of <paramref name="count"/> hex digits, or -1.</summary>
    public static int Hex(string s, int start, int count)
    {
        int value = 0;
        for (int i = start; i < start + count; i++)
        {
            char c = s[i];
            if (!char.IsAsciiHexDigit(c))
                return -1;
            value = value * 16 + (c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10);
        }
        return value;
    }
}
