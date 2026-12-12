using System.Globalization;
using System.Text;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>String and String.prototype (ECMA-262 §22.1), without the RegExp-based methods' regex paths (JS5).</summary>
static class StringBuiltins
{
    public static void Install(Realm r)
    {
        var proto = r.StringPrototype = new PrimitiveObject(Shape.Root(r.ObjectPrototype, 0), "");
        var ctor = r.StringConstructor = r.Constructor("String", 1, proto,
            (_, a) => a.Length == 0 ? "" : a[0].O is JsSymbol s ? s.ToString() : Conversions.ToString(a[0]),
            (a, nt) =>
            {
                string s = a.Length == 0 ? "" : Conversions.ToString(a[0]);
                var p = nt == r.StringConstructor ? r.StringPrototype : PrototypeFrom(nt, r, static realm => realm.StringPrototype);
                return new PrimitiveObject(Shape.Root(p, 0), s);
            });

        r.Method(ctor, "fromCharCode", 1, (_, a) =>
        {
            if (a.Length == 1)
                return ((char)(ushort)Conversions.ToInt32(a[0])).ToString();
            var chars = new char[a.Length];
            for (int i = 0; i < a.Length; i++)
                chars[i] = (char)(ushort)Conversions.ToInt32(a[i]);
            return new string(chars);
        });
        r.Method(ctor, "fromCodePoint", 1, (_, a) =>
        {
            var sb = new StringBuilder();
            foreach (var v in a)
            {
                double cp = Conversions.ToNumber(v);
                if (cp != Math.Truncate(cp) || cp < 0 || cp > 0x10FFFF)
                    throw JsException.RangeError("Invalid code point " + Conversions.ToDisplayString(v));
                if (cp < 0x10000)
                    sb.Append((char)cp);
                else
                    sb.Append(char.ConvertFromUtf32((int)cp));
            }
            return sb.ToString();
        });
        r.Method(ctor, "raw", 1, (_, a) =>
        {
            var cooked = Conversions.ToObject(Arg(a, 0));
            var raw = Conversions.ToObject(cooked.Get("raw"));
            double n = Operators.LengthOf(raw);
            var sb = new StringBuilder();
            for (double i = 0; i < n; i++)
            {
                sb.Append(Conversions.ToString(raw.Get(Key(i))));
                if (i + 1 < n && i + 1 < a.Length)
                    sb.Append(Conversions.ToString(a[(int)i + 1]));
            }
            return sb.ToString();
        });

        r.Method(proto, "toString", 0, (t, _) => ThisString(t, "toString"));
        r.Method(proto, "valueOf", 0, (t, _) => ThisString(t, "valueOf"));
        r.Method(proto, "charAt", 1, (t, a) =>
        {
            string s = This(t, "charAt");
            double i = Conversions.ToIntegerOrInfinity(Arg(a, 0));
            return i < 0 || i >= s.Length ? "" : s[(int)i].ToString();
        });
        r.Method(proto, "charCodeAt", 1, (t, a) =>
        {
            string s = This(t, "charCodeAt");
            double i = Conversions.ToIntegerOrInfinity(Arg(a, 0));
            return i < 0 || i >= s.Length ? double.NaN : s[(int)i];
        });
        r.Method(proto, "codePointAt", 1, (t, a) =>
        {
            string s = This(t, "codePointAt");
            double i = Conversions.ToIntegerOrInfinity(Arg(a, 0));
            if (i < 0 || i >= s.Length)
                return JsValue.Undefined;
            int k = (int)i;
            return char.IsHighSurrogate(s[k]) && k + 1 < s.Length && char.IsLowSurrogate(s[k + 1]) ? char.ConvertToUtf32(s[k], s[k + 1]) : s[k];
        });
        r.Method(proto, "at", 1, (t, a) =>
        {
            string s = This(t, "at");
            double i = Conversions.ToIntegerOrInfinity(Arg(a, 0));
            if (i < 0)
                i += s.Length;
            return i < 0 || i >= s.Length ? JsValue.Undefined : s[(int)i].ToString();
        });
        r.Method(proto, "indexOf", 1, (t, a) =>
        {
            string s = This(t, "indexOf");
            string search = Conversions.ToString(Arg(a, 0));
            double pos = Math.Min(Math.Max(Conversions.ToIntegerOrInfinity(Arg(a, 1)), 0), s.Length);
            return s.IndexOf(search, (int)pos, StringComparison.Ordinal);
        });
        r.Method(proto, "lastIndexOf", 1, (t, a) =>
        {
            string s = This(t, "lastIndexOf");
            string search = Conversions.ToString(Arg(a, 0));
            double n = Conversions.ToNumber(Arg(a, 1));
            double pos = double.IsNaN(n) ? double.PositiveInfinity : Conversions.ToIntegerOrInfinity(n);
            int start = (int)Math.Min(Math.Max(pos, 0), s.Length);
            for (int i = Math.Min(start, s.Length - search.Length); i >= 0; i--)
                if (string.CompareOrdinal(s, i, search, 0, search.Length) == 0)
                    return i;
            return -1;
        });
        r.Method(proto, "includes", 1, (t, a) =>
        {
            string s = This(t, "includes");
            string search = NotRegExp(Arg(a, 0), "includes");
            double pos = Math.Min(Math.Max(Conversions.ToIntegerOrInfinity(Arg(a, 1)), 0), s.Length);
            return s.IndexOf(search, (int)pos, StringComparison.Ordinal) >= 0;
        });
        r.Method(proto, "startsWith", 1, (t, a) =>
        {
            string s = This(t, "startsWith");
            string search = NotRegExp(Arg(a, 0), "startsWith");
            int pos = (int)Math.Min(Math.Max(Conversions.ToIntegerOrInfinity(Arg(a, 1)), 0), s.Length);
            return pos + search.Length <= s.Length && string.CompareOrdinal(s, pos, search, 0, search.Length) == 0;
        });
        r.Method(proto, "endsWith", 1, (t, a) =>
        {
            string s = This(t, "endsWith");
            string search = NotRegExp(Arg(a, 0), "endsWith");
            int end = Arg(a, 1).IsUndefined ? s.Length : (int)Math.Min(Math.Max(Conversions.ToIntegerOrInfinity(a[1]), 0), s.Length);
            int start = end - search.Length;
            return start >= 0 && string.CompareOrdinal(s, start, search, 0, search.Length) == 0;
        });
        r.Method(proto, "slice", 2, (t, a) =>
        {
            string s = This(t, "slice");
            double from = RelativeIndex(Arg(a, 0), s.Length, 0);
            double to = RelativeIndex(Arg(a, 1), s.Length, s.Length);
            return from >= to ? "" : s.Substring((int)from, (int)(to - from));
        });
        r.Method(proto, "substring", 2, (t, a) =>
        {
            string s = This(t, "substring");
            double start = Math.Min(Math.Max(Conversions.ToIntegerOrInfinity(Arg(a, 0)), 0), s.Length);
            double end = Arg(a, 1).IsUndefined ? s.Length : Math.Min(Math.Max(Conversions.ToIntegerOrInfinity(a[1]), 0), s.Length);
            double from = Math.Min(start, end), to = Math.Max(start, end);
            return s.Substring((int)from, (int)(to - from));
        });
        r.Method(proto, "substr", 2, (t, a) =>
        {
            string s = This(t, "substr");
            double start = RelativeIndex(Arg(a, 0), s.Length, 0);
            double length = Arg(a, 1).IsUndefined ? s.Length : Conversions.ToIntegerOrInfinity(a[1]);
            double end = Math.Min(start + Math.Max(length, 0), s.Length);
            return start >= end ? "" : s.Substring((int)start, (int)(end - start));
        });
        r.Method(proto, "toUpperCase", 0, (t, _) => StringCase.ToUpper(This(t, "toUpperCase")));
        r.Method(proto, "toLowerCase", 0, (t, _) => StringCase.ToLower(This(t, "toLowerCase")));
        r.Method(proto, "toLocaleUpperCase", 0, (t, _) => StringCase.ToUpper(This(t, "toLocaleUpperCase")));
        r.Method(proto, "toLocaleLowerCase", 0, (t, _) => StringCase.ToLower(This(t, "toLocaleLowerCase")));
        r.Method(proto, "isWellFormed", 0, (t, _) => LoneSurrogate(This(t, "isWellFormed")) < 0);
        r.Method(proto, "toWellFormed", 0, (t, _) =>
        {
            string s = This(t, "toWellFormed");
            int i = LoneSurrogate(s);
            if (i < 0)
                return s;
            var chars = s.ToCharArray();
            for (; i < chars.Length; i++)
            {
                if (char.IsHighSurrogate(chars[i]) && i + 1 < chars.Length && char.IsLowSurrogate(chars[i + 1]))
                    i++;
                else if (char.IsSurrogate(chars[i]))
                    chars[i] = '\uFFFD';
            }
            return new string(chars);
        });
        r.Method(proto, "trim", 0, (t, _) => Conversions.TrimJs(This(t, "trim")));
        var trimStart = r.Method(proto, "trimStart", 0, (t, _) =>
        {
            string s = This(t, "trimStart");
            int i = 0;
            while (i < s.Length && Conversions.IsWhiteSpaceOrLineTerminator(s[i]))
                i++;
            return s[i..];
        });
        var trimEnd = r.Method(proto, "trimEnd", 0, (t, _) =>
        {
            string s = This(t, "trimEnd");
            int i = s.Length;
            while (i > 0 && Conversions.IsWhiteSpaceOrLineTerminator(s[i - 1]))
                i--;
            return s[..i];
        });
        proto.AddProperty("trimLeft", new JsValue(trimStart), PropertyFlags.Hidden);
        proto.AddProperty("trimRight", new JsValue(trimEnd), PropertyFlags.Hidden);
        r.Method(proto, "padStart", 1, (t, a) => Pad(This(t, "padStart"), Arg(a, 0), Arg(a, 1), start: true));
        r.Method(proto, "padEnd", 1, (t, a) => Pad(This(t, "padEnd"), Arg(a, 0), Arg(a, 1), start: false));
        r.Method(proto, "repeat", 1, (t, a) =>
        {
            string s = This(t, "repeat");
            double n = Conversions.ToIntegerOrInfinity(Arg(a, 0));
            if (n < 0 || double.IsPositiveInfinity(n))
                throw JsException.RangeError("Invalid count value: " + Conversions.ToDisplayString(Arg(a, 0)));
            if (s.Length == 0 || n == 0)
                return "";
            if (s.Length * n > int.MaxValue / 2)
                throw JsException.RangeError("Invalid string length");
            return new StringBuilder(s.Length * (int)n).Insert(0, s, (int)n).ToString();
        });
        r.Method(proto, "concat", 1, (t, a) =>
        {
            var sb = new StringBuilder(This(t, "concat"));
            foreach (var v in a)
                sb.Append(Conversions.ToString(v));
            return sb.ToString();
        });
        r.Method(proto, "split", 2, (t, a) =>
        {
            RequireObjectCoercible(t, "String.prototype.split");
            var separator = Arg(a, 0);
            if (separator.IsObject && Operators.GetMethod(separator, JsSymbol.Split) is { } splitter)
                return splitter.Call2(separator, t, Arg(a, 1));
            string s = Conversions.ToString(t);
            uint limit = Arg(a, 1).IsUndefined ? uint.MaxValue : Conversions.ToUint32(a[1]);
            string sep = Conversions.ToString(separator);
            var result = r.NewArray();
            if (limit == 0)
                return result;
            if (separator.IsUndefined)
            {
                result.Push(s);
                return result;
            }
            if (sep.Length == 0)
            {
                for (int i = 0; i < s.Length && result.Length < limit; i++)
                    result.Push(s[i].ToString());
                return result;
            }
            int p = 0;
            while (true)
            {
                int q = s.IndexOf(sep, p, StringComparison.Ordinal);
                if (q < 0)
                    break;
                result.Push(s[p..q]);
                if (result.Length >= limit)
                    return result;
                p = q + sep.Length;
            }
            result.Push(s[p..]);
            return result;
        });
        r.Method(proto, "match", 1, (t, a) => RegExpMethod(r, t, Arg(a, 0), JsSymbol.Match, "match", null));
        r.Method(proto, "matchAll", 1, (t, a) =>
        {
            RequireObjectCoercible(t, "String.prototype.matchAll");
            var regexp = Arg(a, 0);
            if (!regexp.IsNullish)
                RequireGlobalIfRegExp(regexp, "matchAll");
            return RegExpMethod(r, t, regexp, JsSymbol.MatchAll, "matchAll", "g");
        });
        r.Method(proto, "search", 1, (t, a) => RegExpMethod(r, t, Arg(a, 0), JsSymbol.Search, "search", null));
        r.Method(proto, "replace", 2, (t, a) => Replace(t, a, all: false));
        r.Method(proto, "replaceAll", 2, (t, a) => Replace(t, a, all: true));
        r.Method(proto, "localeCompare", 1, (t, a) =>
        {
            string s = This(t, "localeCompare");
            string other = Conversions.ToString(Arg(a, 0));
            // Lowercase letters and digits collate as their code units in the invariant culture: no culture compare.
            if (LowerAlphanumeric(s) && LowerAlphanumeric(other))
                return Math.Sign(string.CompareOrdinal(s, other));
            // Canonically equivalent strings must compare equal (§22.1.3.12).
            return Math.Sign(string.Compare(Normalized(s), Normalized(other), CultureInfo.InvariantCulture, CompareOptions.None));
        });
        r.Method(proto, "normalize", 0, (t, a) =>
        {
            string s = This(t, "normalize");
            string form = Arg(a, 0).IsUndefined ? "NFC" : Conversions.ToString(a[0]);
            var f = form switch
            {
                "NFC" => NormalizationForm.FormC,
                "NFD" => NormalizationForm.FormD,
                "NFKC" => NormalizationForm.FormKC,
                "NFKD" => NormalizationForm.FormKD,
                _ => throw JsException.RangeError("The normalization form should be one of NFC, NFD, NFKC, NFKD."),
            };
            return s.Normalize(f);
        });
        InstallHtmlMethods(r, proto);
        var iterator = new NativeFunction(r, "[Symbol.iterator]", 0, (t, _) => IteratorBuiltins.CreateStringIterator(r, This(t, "[Symbol.iterator]")));
        proto.AddProperty(JsSymbol.Iterator, new JsValue(iterator), PropertyFlags.Hidden);
    }

    /// <summary>The Annex B HTML methods (§B.2.2.2–14), CreateHTML each.</summary>
    static void InstallHtmlMethods(Realm r, JsObject proto)
    {
        foreach (var (name, tag, attribute) in (ReadOnlySpan<(string, string, string)>)[
            ("anchor", "a", "name"), ("big", "big", null), ("blink", "blink", null), ("bold", "b", null), ("fixed", "tt", null),
            ("fontcolor", "font", "color"), ("fontsize", "font", "size"), ("italics", "i", null), ("link", "a", "href"),
            ("small", "small", null), ("strike", "strike", null), ("sub", "sub", null), ("sup", "sup", null)])
        {
            r.Method(proto, name, attribute is null ? 0 : 1, (t, a) =>
            {
                string s = This(t, name);
                string open = attribute is null ? "<" + tag : $"<{tag} {attribute}=\"{Conversions.ToString(Arg(a, 0)).Replace("\"", "&quot;")}\"";
                return open + ">" + s + "</" + tag + ">";
            });
        }
    }

    static string Normalized(string s) => s.IsNormalized(NormalizationForm.FormC) ? s : s.Normalize(NormalizationForm.FormC);

    /// <summary>The index of the first lone surrogate, or -1 for a well-formed string.</summary>
    static int LoneSurrogate(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                i++;
            else if (char.IsSurrogate(s[i]))
                return i;
        }
        return -1;
    }

    /// <summary>IsRegExp (§7.2.8).</summary>
    static bool IsRegExp(JsValue v)
    {
        if (v.O is not JsObject o)
            return false;
        var match = o.Get(JsSymbol.Match);
        return match.IsUndefined ? o.BuiltinTag == "RegExp" : Conversions.ToBoolean(match);
    }

    /// <summary>matchAll's and replaceAll's check that a regular expression argument has the <c>g</c> flag.</summary>
    static void RequireGlobalIfRegExp(JsValue v, string method)
    {
        if (!IsRegExp(v))
            return;
        var flags = ((JsObject)v.O).Get("flags");
        RequireObjectCoercible(flags, $"String.prototype.{method} flags");
        if (!Conversions.ToString(flags).Contains('g'))
            throw JsException.TypeError($"String.prototype.{method} called with a non-global RegExp argument");
    }

    /// <summary>match, matchAll and search: the argument's own method if it is an object that has one, else a new RegExp's.</summary>
    static JsValue RegExpMethod(Realm r, JsValue t, JsValue regexp, JsSymbol symbol, string method, string flags)
    {
        RequireObjectCoercible(t, "String.prototype." + method);
        if (regexp.IsObject && Operators.GetMethod(regexp, symbol) is { } own)
            return own.Call1(regexp, t);
        string s = Conversions.ToString(t);
        string pattern = regexp.IsUndefined ? "" : Conversions.ToString(regexp);
        if (r.RegExpConstructor is null && flags is null && pattern.AsSpan().IndexOfAny(@"^$\.*+?()[]{}|") < 0)
        {
            // A pattern without syntax matches itself: what a RegExp would give, before RegExp exists.
            int index = s.IndexOf(pattern, StringComparison.Ordinal);
            if (symbol == JsSymbol.Search)
                return index;
            if (index < 0)
                return JsValue.Null;
            var match = r.NewArray([pattern]);
            match.CreateDataProperty("index", index);
            match.CreateDataProperty("input", s);
            match.CreateDataProperty("groups", JsValue.Undefined);
            return match;
        }
        if (r.RegExpConstructor is null)
            throw JsException.SyntaxError($"String.prototype.{method} needs RegExp, which is not supported yet (Browser-Plan JS5)");
        var rx = r.RegExpConstructor.Construct([pattern, flags is null ? JsValue.Undefined : flags], r.RegExpConstructor);
        return Operators.Call(rx.Get(symbol), rx, [s]);
    }

    static bool LowerAlphanumeric(string s)
    {
        foreach (char c in s)
            if (c is not (>= 'a' and <= 'z' or >= '0' and <= '9'))
                return false;
        return true;
    }

    /// <summary>RequireObjectCoercible then ToString: the receiver of a generic String method.</summary>
    static string This(JsValue t, string method)
    {
        if (t.O is string s)
            return s;
        if (t.IsNullish)
            throw JsException.TypeError($"String.prototype.{method} called on null or undefined");
        return Conversions.ToString(t);
    }

    static JsValue ThisString(JsValue t, string method) => t.O switch
    {
        string s => s,
        PrimitiveObject { Primitive.O: string s } => s,
        _ => throw JsException.TypeError($"String.prototype.{method} requires that 'this' be a String"),
    };

    static string NotRegExp(JsValue v, string method)
    {
        if (IsRegExp(v))
            throw JsException.TypeError($"First argument to String.prototype.{method} must not be a regular expression");
        return Conversions.ToString(v);
    }

    static JsValue Pad(string s, JsValue maxLength, JsValue fill, bool start)
    {
        double max = Conversions.ToLength(maxLength);
        if (max <= s.Length)
            return s;
        string filler = fill.IsUndefined ? " " : Conversions.ToString(fill);
        if (filler.Length == 0)
            return s;
        int fillLength = (int)(max - s.Length);
        var sb = new StringBuilder(fillLength);
        while (sb.Length < fillLength)
            sb.Append(filler);
        sb.Length = fillLength;
        return start ? sb + s : s + sb;
    }

    static JsValue Replace(JsValue t, ReadOnlySpan<JsValue> a, bool all)
    {
        RequireObjectCoercible(t, all ? "String.prototype.replaceAll" : "String.prototype.replace");
        var search = Arg(a, 0);
        var replace = Arg(a, 1);
        if (all && search.IsObject)
            RequireGlobalIfRegExp(search, "replaceAll");
        if (search.IsObject && Operators.GetMethod(search, JsSymbol.Replace) is { } replacer)
            return replacer.Call2(search, t, replace);
        string s = Conversions.ToString(t);
        string pattern = Conversions.ToString(search);
        var fn = replace.O as JsFunction;
        string replacement = fn is null ? Conversions.ToString(replace) : null;
        var positions = new List<int>();
        int advance = Math.Max(1, pattern.Length);
        int p = s.IndexOf(pattern, 0, StringComparison.Ordinal);
        while (p >= 0)
        {
            positions.Add(p);
            if (!all)
                break;
            p = p + advance > s.Length ? -1 : s.IndexOf(pattern, p + advance, StringComparison.Ordinal);
        }
        if (positions.Count == 0)
            return s;
        var sb = new StringBuilder();
        int end = 0;
        foreach (int pos in positions)
        {
            sb.Append(s, end, pos - end);
            sb.Append(fn is not null
                ? Conversions.ToString(fn.Call3(JsValue.Undefined, pattern, pos, s))
                : Substitution(pattern, s, pos, replacement));
            end = pos + pattern.Length;
        }
        sb.Append(s, end, s.Length - end);
        return sb.ToString();
    }

    /// <summary>GetSubstitution without captures.</summary>
    static string Substitution(string matched, string s, int position, string replacement)
    {
        if (replacement.IndexOf('$') < 0)
            return replacement;
        var sb = new StringBuilder();
        for (int i = 0; i < replacement.Length; i++)
        {
            char c = replacement[i];
            if (c == '$' && i + 1 < replacement.Length)
            {
                char n = replacement[i + 1];
                if (n == '$')
                {
                    sb.Append('$');
                    i++;
                    continue;
                }
                if (n == '&')
                {
                    sb.Append(matched);
                    i++;
                    continue;
                }
                if (n == '`')
                {
                    sb.Append(s, 0, position);
                    i++;
                    continue;
                }
                if (n == '\'')
                {
                    int tail = Math.Min(position + matched.Length, s.Length);
                    sb.Append(s, tail, s.Length - tail);
                    i++;
                    continue;
                }
            }
            sb.Append(c);
        }
        return sb.ToString();
    }
}
