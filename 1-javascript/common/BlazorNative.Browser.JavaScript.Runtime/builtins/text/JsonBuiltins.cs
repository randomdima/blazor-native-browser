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
            var parser = new Parser(r, text, recordSources: reviver is not null);
            var value = parser.ParseTop();
            if (reviver is null)
                return value;
            var root = r.NewObject();
            root.CreateDataProperty("", value);
            return Revive(r, root, "", reviver, parser.Root);
        });
        r.Method(json, "rawJSON", 1, (_, a) =>
        {
            string text = Conversions.ToString(Arg(a, 0));
            if (text.Length == 0 || text[0] is '\t' or '\n' or '\r' or ' ' || text[^1] is '\t' or '\n' or '\r' or ' ')
                throw JsException.SyntaxError("Invalid value for JSON.rawJSON");
            if (text[0] is '{' or '[')
                throw JsException.SyntaxError("JSON.rawJSON cannot make an object or array");
            new Parser(r, text, recordSources: false).ParseTop();
            var raw = new RawJson(Shape.Root(null, 0));
            raw.AddProperty("rawJSON", text, PropertyFlags.Enumerable);
            raw.PreventExtensions();
            return raw;
        });
        r.Method(json, "isRawJSON", 1, (_, a) => Arg(a, 0).O is RawJson);
    }

    /// <summary>An object made by <c>JSON.rawJSON</c> (its [[IsRawJSON]] slot): stringified as its text.</summary>
    sealed class RawJson(Shape shape) : JsObject(shape);

    /// <summary>A parsed value with its source text (a primitive's) or its parts (JSON.parse source text access).</summary>
    sealed class ParseNode
    {
        public JsValue Value;
        public string Source;
        public List<ParseNode> Elements;
        public Dictionary<string, ParseNode> Properties;
    }

    /// <summary>InternalizeJSONProperty; a reviver's third argument has <c>source</c> while the value is still the parsed primitive.</summary>
    static JsValue Revive(Realm r, JsObject holder, object key, JsFunction reviver, ParseNode node)
    {
        var value = holder.Get(key);
        if (node is not null && !Operators.SameValue(value, node.Value))
            node = null;
        if (value.O is JsObject o)
        {
            if (o.IsArray)
            {
                double n = Operators.LengthOf(o);
                for (double i = 0; i < n; i++)
                    Update(r, o, Key(i), reviver, node?.Elements is { } e && i < e.Count ? e[(int)i] : null);
            }
            else
            {
                foreach (var k in ObjectBuiltins.EnumerableOwn(o).ToList())
                    Update(r, o, k, reviver, node?.Properties is { } p && p.TryGetValue((string)k, out var child) ? child : null);
            }
        }
        var context = r.NewObject();
        if (node?.Source is { } source)
            context.CreateDataProperty("source", source);
        return reviver.Call(holder, [key is string s ? s : new JsValue(key), value, context]);
    }

    static void Update(Realm r, JsObject o, object key, JsFunction reviver, ParseNode node)
    {
        var v = Revive(r, o, key, reviver, node);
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

        public JsValue Run(JsValue value)
        {
            var wrapper = realm.NewObject();
            wrapper.CreateDataProperty("", value);
            string result = Property(wrapper, "", value);
            return result is null ? JsValue.Undefined : new JsValue(result);
        }

        string Property(JsObject holder, object key, JsValue value)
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
            if (value.O is RawJson raw)
                return Conversions.ToString(raw.Get("rawJSON"));
            if (value.IsNull)
                return "null";
            if (ReferenceEquals(value.O, Tag.True))
                return "true";
            if (ReferenceEquals(value.O, Tag.False))
                return "false";
            if (value.O is string str)
                return Quote(str);
            if (value.O is null)
                return double.IsFinite(value.D) ? Conversions.NumberToString(value.D) : "null";
            if (value.O is JsObject o && !o.IsCallable)
                return o.IsArray ? Array(o) : Object(o);
            return null;
        }

        string Object(JsObject o)
        {
            if (stack.Contains(o))
                throw JsException.TypeError("Converting circular structure to JSON");
            stack.Add(o);
            string stepback = indent;
            indent += gap;
            var parts = new List<string>();
            foreach (var key in propertyList ?? ObjectBuiltins.EnumerableOwn(o).ToList())
            {
                string s = Property(o, key, o.Get(key));
                if (s is not null)
                    parts.Add(Quote((string)key) + (gap.Length == 0 ? ":" : ": ") + s);
            }
            string result = parts.Count == 0 ? "{}"
                : gap.Length == 0 ? "{" + string.Join(",", parts) + "}"
                : "{\n" + indent + string.Join(",\n" + indent, parts) + "\n" + stepback + "}";
            stack.RemoveAt(stack.Count - 1);
            indent = stepback;
            return result;
        }

        string Array(JsObject o)
        {
            if (stack.Contains(o))
                throw JsException.TypeError("Converting circular structure to JSON");
            stack.Add(o);
            string stepback = indent;
            indent += gap;
            var parts = new List<string>();
            double n = Operators.LengthOf(o);
            for (double i = 0; i < n; i++)
                parts.Add(Property(o, Key(i), o.Get(Key(i))) ?? "null");
            string result = parts.Count == 0 ? "[]"
                : gap.Length == 0 ? "[" + string.Join(",", parts) + "]"
                : "[\n" + indent + string.Join(",\n" + indent, parts) + "\n" + stepback + "]";
            stack.RemoveAt(stack.Count - 1);
            indent = stepback;
            return result;
        }
    }

    /// <summary>QuoteJSONString.</summary>
    public static string Quote(string s)
    {
        var sb = new StringBuilder(s.Length + 2);
        sb.Append('"');
        for (int i = 0; i < s.Length; i++)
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
        return sb.ToString();
    }

    sealed class Parser
    {
        readonly Realm realm;
        readonly string s;
        readonly bool record;
        int i;

        /// <summary>The top value's parse record, when the sources are recorded (for a reviver).</summary>
        public ParseNode Root;

        public Parser(Realm r, string text, bool recordSources)
        {
            realm = r;
            s = text;
            record = recordSources;
        }

        public JsValue ParseTop()
        {
            var v = Value(out Root);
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

        JsValue Value(out ParseNode node)
        {
            Space();
            if (i >= s.Length)
                Fail();
            int start = i;
            char c = s[i];
            JsValue v;
            switch (c)
            {
                case '{': return Object(out node);
                case '[': return Array(out node);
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
            node = record ? new ParseNode { Value = v, Source = s[start..i] } : null;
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

        JsValue String()
        {
            i++;
            var sb = new StringBuilder();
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

        JsValue Array(out ParseNode node)
        {
            i++;
            var arr = realm.NewArray();
            node = record ? new ParseNode { Value = arr, Elements = [] } : null;
            Space();
            if (i < s.Length && s[i] == ']')
            {
                i++;
                return arr;
            }
            while (true)
            {
                arr.Push(Value(out var element));
                node?.Elements.Add(element);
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

        JsValue Object(out ParseNode node)
        {
            i++;
            var o = realm.NewObject();
            node = record ? new ParseNode { Value = o, Properties = new(StringComparer.Ordinal) } : null;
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
                string key = String().AsString;
                Space();
                if (i >= s.Length || s[i] != ':')
                    Fail();
                i++;
                o.CreateDataProperty(key, Value(out var property));
                if (node is not null)
                    node.Properties[key] = property;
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
