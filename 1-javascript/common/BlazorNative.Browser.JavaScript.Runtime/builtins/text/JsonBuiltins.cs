using System.Buffers;
using System.Globalization;
using System.Text;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>The JSON object (ECMA-262 §25.5).</summary>
static class JsonBuiltins
{
    public static void Install(Realm r)
    {
        var json = r.NewObject();
        r.GlobalObject.AddProperty("JSON", new JsValue(json), PropertyFlags.Hidden);
        json.AddProperty(JsSymbol.ToStringTag, "JSON", PropertyFlags.Configurable);
        r.Method(json, "stringify", 3, (_, a) => new Stringifier(r, Arg(a, 1), Arg(a, 2)).Run(Arg(a, 0)));
        r.Method(json, "parse", 2, (_, a) =>
        {
            string text = Conversions.ToString(Arg(a, 0));
            var reviver = Arg(a, 1).O as JsFunction;
            var value = new Parser(r, text).ParseTop();
            if (reviver is null)
                return value;
            var root = r.NewObject();
            root.CreateDataProperty("", value);
            return Revive(r, root, "", reviver);
        });
    }

    /// <summary>JSON.parse without a reviver: a JSON module's value.</summary>
    internal static JsValue Parse(Realm r, string text) => new Parser(r, text).ParseTop();

    /// <summary>InternalizeJSONProperty.</summary>
    static JsValue Revive(Realm r, JsObject holder, object key, JsFunction reviver)
    {
        var value = holder.Get(key);
        if (value.O is JsObject o)
        {
            if (o.IsArray)
            {
                double n = Operators.LengthOf(o);
                for (double i = 0; i < n; i++)
                    Update(r, o, Key(i), reviver);
            }
            else
            {
                foreach (var k in ObjectBuiltins.EnumerableOwn(o).ToList())
                    Update(r, o, k, reviver);
            }
        }
        return reviver.Call(holder, [key is string s ? s : new JsValue(key), value]);
    }

    static void Update(Realm r, JsObject o, object key, JsFunction reviver)
    {
        var v = Revive(r, o, key, reviver);
        if (v.IsUndefined)
            o.Delete(key);
        else
            o.CreateDataProperty(key, v);
    }

    sealed class Stringifier
    {
        readonly Realm realm;
        readonly JsFunction replacer;
        readonly List<object> propertyList;
        readonly string gap = "";
        readonly List<JsObject> stack = [];
        string indent = "";

        public Stringifier(Realm r, JsValue replacerArg, JsValue space)
        {
            realm = r;
            if (replacerArg.O is JsFunction f)
                replacer = f;
            else if (replacerArg.O is JsObject ro && ro.IsArray)
            {
                propertyList = [];
                double n = Operators.LengthOf(ro);
                for (double i = 0; i < n; i++)
                {
                    var v = ro.Get(Key(i));
                    string item = v.O switch
                    {
                        string s => s,
                        null => Conversions.NumberToString(v.D),
                        PrimitiveObject { Primitive.O: string or null } => Conversions.ToString(v),
                        _ => null,
                    };
                    if (item is not null && !propertyList.Contains(item))
                        propertyList.Add(item);
                }
            }
            if (space.O is PrimitiveObject { Primitive.O: null })
                space = Conversions.ToNumber(space);
            else if (space.O is PrimitiveObject { Primitive.O: string })
                space = Conversions.ToString(space);
            if (space.IsNumber)
                gap = new string(' ', (int)Math.Min(10, Math.Max(0, Conversions.ToIntegerOrInfinity(space))));
            else if (space.O is string s)
                gap = s.Length <= 10 ? s : s[..10];
        }

        /// <summary>The text written so far: every value is written into it once, where its parent's text goes.</summary>
        readonly StringBuilder text = new(256);

        public JsValue Run(JsValue value)
        {
            var wrapper = realm.NewObject();
            wrapper.CreateDataProperty("", value);
            return Property(wrapper, "", value) ? new JsValue(text.ToString()) : JsValue.Undefined;
        }

        /// <summary>SerializeJSONProperty, written to <see cref="text"/>: false, and nothing written, for undefined.</summary>
        bool Property(JsObject holder, object key, JsValue value)
        {
            if (value.O is JsObject && Operators.GetV(value, "toJSON") is { O: JsFunction toJson })
                value = toJson.Call1(value, key is string ks ? ks : new JsValue(key));
            if (replacer is not null)
                value = replacer.Call2(holder, key is string s ? s : new JsValue(key), value);
            if (value.O is PrimitiveObject p)
            {
                value = p.Primitive.O switch
                {
                    null => Conversions.ToNumber(value),
                    string => Conversions.ToString(value),
                    _ when p.Primitive.IsBoolean => p.Primitive,
                    _ => value,
                };
            }
            if (value.IsNull)
                text.Append("null");
            else if (ReferenceEquals(value.O, Tag.True))
                text.Append("true");
            else if (ReferenceEquals(value.O, Tag.False))
                text.Append("false");
            else if (value.O is string str)
                QuoteTo(text, str);
            else if (value.O is null)
                AppendNumber(value.D);
            else if (value.O is JsObject o && !o.IsCallable)
            {
                if (o.IsArray)
                    Array(o);
                else
                    Object(o);
            }
            else
                return false;
            return true;
        }

        void AppendNumber(double d)
        {
            if (!double.IsFinite(d))
                text.Append("null");
            else if (d == Math.Floor(d) && Math.Abs(d) < 1e15 && !(d == 0 && double.IsNegative(d)))
                text.Append((long)d);
            else
                text.Append(Conversions.NumberToString(d));
        }

        void Enter(JsObject o)
        {
            if (stack.Contains(o))
                throw JsException.TypeError("Converting circular structure to JSON");
            stack.Add(o);
        }

        void Object(JsObject o)
        {
            Enter(o);
            string stepback = indent;
            indent += gap;
            text.Append('{');
            bool any = false;
            // EnumerableOwnProperties: the keys as they are now (a shape's cached list is that snapshot).
            IEnumerable<object> keys = propertyList ?? (IEnumerable<object>)o.CachedEnumerableOwnKeys() ?? ObjectBuiltins.EnumerableOwn(o).ToList();
            foreach (var key in keys)
            {
                int mark = text.Length;
                if (any)
                    text.Append(',');
                if (gap.Length > 0)
                    text.Append('\n').Append(indent);
                QuoteTo(text, (string)key);
                text.Append(gap.Length == 0 ? ":" : ": ");
                if (Property(o, key, o.Get(key)))
                    any = true;
                else
                    text.Length = mark;
            }
            if (any && gap.Length > 0)
                text.Append('\n').Append(stepback);
            text.Append('}');
            stack.RemoveAt(stack.Count - 1);
            indent = stepback;
        }

        void Array(JsObject o)
        {
            Enter(o);
            string stepback = indent;
            indent += gap;
            text.Append('[');
            double n = Operators.LengthOf(o);
            for (double i = 0; i < n; i++)
            {
                if (i > 0)
                    text.Append(',');
                if (gap.Length > 0)
                    text.Append('\n').Append(indent);
                if (!Property(o, Key(i), o.Get(Key(i))))
                    text.Append("null");
            }
            if (n > 0 && gap.Length > 0)
                text.Append('\n').Append(stepback);
            text.Append(']');
            stack.RemoveAt(stack.Count - 1);
            indent = stepback;
        }
    }

    /// <summary>What QuoteJSONString escapes: the quote, the backslash, controls and surrogates (lone ones only, checked
    /// in the slow path).</summary>
    static readonly SearchValues<char> QuoteStops = SearchValues.Create(
        "\"\\\0\u0001\u0002\u0003\u0004\u0005\u0006\u0007\b\t\n\u000b\f\r\u000e\u000f\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001a\u001b\u001c\u001d\u001e\u001f"
        + string.Concat(Enumerable.Range(0xD800, 0x800).Select(c => (char)c)));

    /// <summary>QuoteJSONString.</summary>
    public static string Quote(string s)
    {
        var sb = new StringBuilder(s.Length + 2);
        QuoteTo(sb, s);
        return sb.ToString();
    }

    /// <summary>QuoteJSONString, appended to <paramref name="sb"/>: a string with nothing to escape in one copy.</summary>
    static void QuoteTo(StringBuilder sb, string s)
    {
        sb.Append('"');
        int run = s.AsSpan().IndexOfAny(QuoteStops);
        if (run < 0)
        {
            sb.Append(s).Append('"');
            return;
        }
        sb.Append(s, 0, run);
        for (int i = run; i < s.Length; i++)
        {
            char c = s[i];
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    bool lone = char.IsHighSurrogate(c) ? !(i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                        : char.IsLowSurrogate(c) && !(i > 0 && char.IsHighSurrogate(s[i - 1]));
                    if (c < 0x20 || lone)
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }

    sealed class Parser
    {
        readonly Realm realm;
        readonly string s;
        int i;
        /// <summary>The keys read so far: objects of one kind repeat theirs, and each is made once per parse.</summary>
        readonly Dictionary<string, string> keys = new(StringComparer.Ordinal);

        /// <summary>What ends a string's plain run: its closing quote, an escape, or a control character (a syntax error).</summary>
        static readonly SearchValues<char> StringStops = SearchValues.Create("\"\\\0\u0001\u0002\u0003\u0004\u0005\u0006\u0007\b\t\n\u000b\f\r\u000e\u000f\u0010\u0011\u0012\u0013\u0014\u0015\u0016\u0017\u0018\u0019\u001a\u001b\u001c\u001d\u001e\u001f");

        public Parser(Realm r, string text)
        {
            realm = r;
            s = text;
        }

        public JsValue ParseTop()
        {
            var v = Value();
            Space();
            if (i != s.Length)
                Fail();
            return v;
        }

        void Fail() => throw JsException.SyntaxError(i < s.Length ? $"Unexpected token '{s[i]}' in JSON at position {i}" : "Unexpected end of JSON input");

        void Space()
        {
            while (i < s.Length && s[i] is ' ' or '\t' or '\n' or '\r')
                i++;
        }

        JsValue Value()
        {
            Space();
            if (i >= s.Length)
                Fail();
            char c = s[i];
            JsValue v;
            switch (c)
            {
                case '{': return Object();
                case '[': return Array();
                case '"': v = String(); break;
                case 't': Literal("true"); v = JsValue.True; break;
                case 'f': Literal("false"); v = JsValue.False; break;
                case 'n': Literal("null"); v = JsValue.Null; break;
                default:
                    if (c != '-' && !char.IsAsciiDigit(c))
                        Fail();
                    v = Number();
                    break;
            }
            return v;
        }

        void Literal(string word)
        {
            if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0)
                Fail();
            i += word.Length;
        }

        JsValue Number()
        {
            int start = i;
            if (s[i] == '-')
                i++;
            if (i < s.Length && s[i] == '0')
                i++;
            else if (i < s.Length && s[i] is >= '1' and <= '9')
                while (i < s.Length && char.IsAsciiDigit(s[i]))
                    i++;
            else
                Fail();
            if (i < s.Length && s[i] == '.')
            {
                i++;
                if (i >= s.Length || !char.IsAsciiDigit(s[i]))
                    Fail();
                while (i < s.Length && char.IsAsciiDigit(s[i]))
                    i++;
            }
            if (i < s.Length && s[i] is 'e' or 'E')
            {
                i++;
                if (i < s.Length && s[i] is '+' or '-')
                    i++;
                if (i >= s.Length || !char.IsAsciiDigit(s[i]))
                    Fail();
                while (i < s.Length && char.IsAsciiDigit(s[i]))
                    i++;
            }
            return double.Parse(s.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        /// <remarks>A string with no escape is cut from the text at once; one with escapes goes character by character.</remarks>
        JsValue String(bool key = false)
        {
            i++;
            int run = s.AsSpan(i).IndexOfAny(StringStops);
            if (run >= 0 && s[i + run] == '"')
            {
                var text = s.AsSpan(i, run);
                i += run + 1;
                if (!key)
                    return new string(text);
                var lookup = keys.GetAlternateLookup<ReadOnlySpan<char>>();
                if (!lookup.TryGetValue(text, out string known))
                    lookup[text] = known = new string(text);
                return known;
            }
            var sb = new StringBuilder();
            if (run > 0)
            {
                sb.Append(s, i, run);
                i += run;
            }
            while (true)
            {
                if (i >= s.Length)
                    Fail();
                char c = s[i++];
                if (c == '"')
                    return sb.ToString();
                if (c < 0x20)
                {
                    i--;
                    Fail();
                }
                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }
                if (i >= s.Length)
                    Fail();
                char e = s[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        int code = 0;
                        if (i + 4 > s.Length || !int.TryParse(s.AsSpan(i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out code))
                            Fail();
                        sb.Append((char)code);
                        i += 4;
                        break;
                    default:
                        i--;
                        Fail();
                        break;
                }
            }
        }

        JsValue Array()
        {
            i++;
            var arr = realm.NewArray();
            Space();
            if (i < s.Length && s[i] == ']')
            {
                i++;
                return arr;
            }
            while (true)
            {
                arr.Push(Value());
                Space();
                if (i < s.Length && s[i] == ',')
                {
                    i++;
                    continue;
                }
                if (i < s.Length && s[i] == ']')
                {
                    i++;
                    return arr;
                }
                Fail();
            }
        }

        JsValue Object()
        {
            i++;
            var o = realm.NewObject();
            Space();
            if (i < s.Length && s[i] == '}')
            {
                i++;
                return o;
            }
            while (true)
            {
                Space();
                if (i >= s.Length || s[i] != '"')
                    Fail();
                string key = String(key: true).AsString;
                Space();
                if (i >= s.Length || s[i] != ':')
                    Fail();
                i++;
                o.CreateDataProperty(key, Value());
                Space();
                if (i < s.Length && s[i] == ',')
                {
                    i++;
                    continue;
                }
                if (i < s.Length && s[i] == '}')
                {
                    i++;
                    return o;
                }
                Fail();
            }
        }
    }
}
