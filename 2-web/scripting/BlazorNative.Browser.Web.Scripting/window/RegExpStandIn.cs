using System.Text;
using System.Text.RegularExpressions;
using BlazorNative.Browser.JavaScript;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>
/// A stand-in for %RegExp% over .NET's <see cref="Regex"/>, given to a window's realm only while the engine has none of
/// its own (Browser-Plan JS5; Tech-Debt C3): testharness.js makes regular expressions as it loads and at every assertion,
/// and pages (TodoMVC's template) as their scripts load. <c>exec</c>, <c>test</c>, and <c>match</c>, <c>replace</c>,
/// <c>split</c>, <c>search</c> through their symbols, with .NET's semantics, not ECMAScript's. Once JS5 sets the realm's
/// RegExp constructor this installs nothing.
/// </summary>
internal static class RegExpStandIn
{
    sealed class RegExpObject(Shape shape, Regex regex, string source, string flags) : JsObject(shape)
    {
        public readonly Regex Regex = regex;
        public readonly string Source = source, Flags = flags;
        public bool Global => Flags.Contains('g');
        public bool Sticky => Flags.Contains('y');
        public override string BuiltinTag => "RegExp";
    }

    public static void Install(Realm realm)
    {
        if (realm.RegExpConstructor != null)
            return;
        JsObject proto = realm.NewObject();
        RegExpObject Make(ReadOnlySpan<JsValue> a)
        {
            JsValue p = Realm.Arg(a, 0), f = Realm.Arg(a, 1);
            string source = p.O is RegExpObject other ? other.Source : p.IsUndefined ? "(?:)" : Conversions.ToString(p);
            string flags = f.IsUndefined ? (p.O is RegExpObject o ? o.Flags : "") : Conversions.ToString(f);
            var options = RegexOptions.CultureInvariant;
            if (flags.Contains('i'))
                options |= RegexOptions.IgnoreCase;
            if (flags.Contains('m'))
                options |= RegexOptions.Multiline;
            if (flags.Contains('s'))
                options |= RegexOptions.Singleline;
            Regex regex;
            try
            {
                regex = new Regex(source, (options & RegexOptions.Singleline) == 0 ? options | RegexOptions.ECMAScript : options);
            }
            catch (ArgumentException)
            {
                try
                {
                    regex = new Regex(source, options);
                }
                catch (ArgumentException e)
                {
                    throw JsException.SyntaxError($"Invalid regular expression: /{source}/: {e.Message}");
                }
            }
            var rx = new RegExpObject(Shape.Root(proto, 0), regex, source, flags);
            rx.CreateDataProperty("lastIndex", 0.0);
            return rx;
        }
        realm.RegExpConstructor = realm.Constructor("RegExp", 2, proto, (_, a) => Make(a), (a, _) => Make(a));
        realm.Getter(proto, "source", (t, _) => This(t).Source);
        realm.Getter(proto, "flags", (t, _) => This(t).Flags);
        realm.Getter(proto, "global", (t, _) => This(t).Global);
        realm.Method(proto, "toString", 0, (t, _) => "/" + This(t).Source + "/" + This(t).Flags);
        realm.Method(proto, "exec", 1, (t, a) => Exec(realm, This(t), Conversions.ToString(Realm.Arg(a, 0))));
        realm.Method(proto, "test", 1, (t, a) => !Exec(realm, This(t), Conversions.ToString(Realm.Arg(a, 0))).IsNull);
        realm.Method(proto, JsSymbol.Match, 1, (t, a) =>
        {
            RegExpObject rx = This(t);
            string s = Conversions.ToString(Realm.Arg(a, 0));
            if (!rx.Global)
                return Exec(realm, rx, s);
            var matches = rx.Regex.Matches(s).Select(m => new JsValue(m.Value)).ToArray();
            rx.Set("lastIndex", 0.0);
            return matches.Length == 0 ? JsValue.Null : realm.NewArray(matches);
        });
        realm.Method(proto, JsSymbol.Search, 1, (t, a) =>
        {
            Match m = This(t).Regex.Match(Conversions.ToString(Realm.Arg(a, 0)));
            return m.Success ? m.Index : -1;
        });
        realm.Method(proto, JsSymbol.Replace, 2, (t, a) =>
        {
            RegExpObject rx = This(t);
            string s = Conversions.ToString(Realm.Arg(a, 0));
            JsValue replacement = Realm.Arg(a, 1);
            string text = replacement.O is JsFunction ? null : Conversions.ToString(replacement);
            MatchEvaluator evaluate = m =>
            {
                if (replacement.O is JsFunction f)
                {
                    var args = new List<JsValue> { m.Value };
                    for (int g = 1; g < m.Groups.Count; g++)
                        args.Add(m.Groups[g].Success ? m.Groups[g].Value : JsValue.Undefined);
                    args.Add(m.Index);
                    args.Add(s);
                    return Conversions.ToString(f.Call(JsValue.Undefined, args.ToArray()));
                }
                return Substitute(text, m, s);
            };
            return rx.Global ? rx.Regex.Replace(s, evaluate) : rx.Regex.Replace(s, evaluate, 1);
        });
        realm.Method(proto, JsSymbol.Split, 2, (t, a) =>
        {
            RegExpObject rx = This(t);
            string s = Conversions.ToString(Realm.Arg(a, 0));
            uint limit = Realm.Arg(a, 1).IsUndefined ? uint.MaxValue : Conversions.ToUint32(Realm.Arg(a, 1));
            var parts = new List<JsValue>();
            int at = 0;
            foreach (Match m in rx.Regex.Matches(s))
            {
                if (m.Length == 0 && (m.Index == 0 || m.Index >= s.Length))
                    continue;
                parts.Add(s[at..m.Index]);
                for (int g = 1; g < m.Groups.Count; g++)
                    parts.Add(m.Groups[g].Success ? m.Groups[g].Value : JsValue.Undefined);
                at = m.Index + m.Length;
            }
            parts.Add(s[at..]);
            return realm.NewArray(parts.Take((int)Math.Min(limit, int.MaxValue)));
        });
    }

    static RegExpObject This(JsValue t) => t.O as RegExpObject ?? throw JsException.TypeError("not a RegExp");

    static JsValue Exec(Realm realm, RegExpObject rx, string s)
    {
        bool advances = rx.Global || rx.Sticky;
        int start = advances ? (int)Math.Min(Conversions.ToLength(rx.Get("lastIndex")), s.Length + 1) : 0;
        Match m = start <= s.Length ? rx.Regex.Match(s, start) : Match.Empty;
        if (!m.Success || (rx.Sticky && m.Index != start))
        {
            if (advances)
                rx.Set("lastIndex", 0.0);
            return JsValue.Null;
        }
        if (advances)
            rx.Set("lastIndex", m.Index + m.Length);
        var items = new JsValue[m.Groups.Count];
        for (int g = 0; g < items.Length; g++)
            items[g] = m.Groups[g].Success ? m.Groups[g].Value : JsValue.Undefined;
        JsArray result = realm.NewArray(items);
        result.CreateDataProperty("index", m.Index);
        result.CreateDataProperty("input", s);
        result.CreateDataProperty("groups", JsValue.Undefined);
        return result;
    }

    /// <summary>GetSubstitution (ECMA-262 §22.1.3.19.1): <c>$$</c>, <c>$&amp;</c>, <c>$`</c>, <c>$'</c>, <c>$n</c> and <c>$nn</c>.</summary>
    static string Substitute(string replacement, Match m, string s)
    {
        var text = new StringBuilder();
        for (int i = 0; i < replacement.Length; i++)
        {
            char c = replacement[i];
            if (c != '$' || i + 1 == replacement.Length)
            {
                text.Append(c);
                continue;
            }
            char next = replacement[i + 1];
            switch (next)
            {
                case '$': text.Append('$'); i++; break;
                case '&': text.Append(m.Value); i++; break;
                case '`': text.Append(s, 0, m.Index); i++; break;
                case '\'': text.Append(s, m.Index + m.Length, s.Length - m.Index - m.Length); i++; break;
                case >= '0' and <= '9':
                    int n = next - '0', used = 1;
                    if (i + 2 < replacement.Length && char.IsAsciiDigit(replacement[i + 2]) && n * 10 + (replacement[i + 2] - '0') < m.Groups.Count)
                        (n, used) = (n * 10 + (replacement[i + 2] - '0'), 2);
                    if (n >= 1 && n < m.Groups.Count)
                    {
                        text.Append(m.Groups[n].Value);
                        i += used;
                    }
                    else
                        text.Append(c);
                    break;
                default: text.Append(c); break;
            }
        }
        return text.ToString();
    }
}
