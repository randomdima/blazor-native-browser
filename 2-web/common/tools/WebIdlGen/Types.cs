using System.Globalization;
using System.Text;
using System.Text.Json;

namespace WebIdlGen;

/// <summary>
/// Web IDL types in C# (Web IDL §3.2): each type's .NET type, its conversion from a JavaScript value and back, and the
/// dictionaries, unions and enums the bound members use, generated once each.
/// </summary>
sealed class Types(IdlModel model, Dictionary<string, Bound> bound)
{
    public readonly SortedDictionary<string, string> Generated = new(StringComparer.Ordinal);

    public static bool IsNumeric(string n) => n is "byte" or "octet" or "short" or "unsigned short" or "long" or "unsigned long" or "long long"
        or "unsigned long long" or "float" or "unrestricted float" or "double" or "unrestricted double";

    public bool IsValueType(IdlType t) => !t.Union && t.Generic == "" && (t.Name == "boolean" || IsNumeric(t.Name));

    /// <summary>The runtime's type for a buffer type (JS8's ArrayBuffer, views and typed arrays), or null for any other name.</summary>
    public static string BufferClr(string name) => name switch
    {
        "ArrayBuffer" or "SharedArrayBuffer" => "ArrayBufferObject",
        "DataView" => "DataViewObject",
        "ArrayBufferView" => "ArrayBufferView",
        "BufferSource" or "AllowSharedBufferSource" => "JsObject",
        "Int8Array" or "Uint8Array" or "Uint8ClampedArray" or "Int16Array" or "Uint16Array" or "Int32Array" or "Uint32Array" or "Float16Array"
            or "Float32Array" or "Float64Array" or "BigInt64Array" or "BigUint64Array" => "TypedArrayObject",
        _ => null,
    };

    public static bool IsEventHandler(IdlType t) => t.Name is "EventHandler" or "OnErrorEventHandler" or "OnBeforeUnloadEventHandler";

    /// <summary>
    /// A typedef followed, and a union reduced to what binds: one member left (TrustedHTML dropped beside DOMString) is
    /// that member, nullable if the union was; a union with <c>undefined</c> is passed through as <c>any</c>.
    /// </summary>
    public IdlType Norm(IdlType raw)
    {
        IdlType t = model.Resolve(raw);
        if (!t.Union)
            return t;
        var members = new List<IdlType>();
        void Flatten(IdlType u)
        {
            foreach (IdlType m in u.Sub.Select(model.Resolve))
            {
                if (m.Union)
                    Flatten(m);
                else
                    members.Add(m);
            }
        }
        Flatten(t);
        if (members.Any(m => m.Name == "undefined"))
            return new IdlType { Name = "any", ExtAttrs = t.ExtAttrs };
        List<IdlType> bindable = members.Where(m => !m.Union && UnsupportedSingle(m) == null).ToList();
        if (bindable.Count == 1)
            return bindable[0].With(t.Nullable || bindable[0].Nullable, [.. t.ExtAttrs, .. bindable[0].ExtAttrs]);
        return t;
    }

    private string UnsupportedSingle(IdlType m) => m.Union ? "union" : Unsupported(m);

    /// <summary>Why a type cannot be bound, or null.</summary>
    public string Unsupported(IdlType raw)
    {
        if (raw == null || IsEventHandler(raw))
            return null;
        IdlType t = model.Resolve(raw);
        if (t.Union)
        {
            // A member type not bound (TrustedHTML beside DOMString) only never matches: the union binds if one member does.
            List<string> whys = t.Sub.Select(Unsupported).ToList();
            return whys.Any(x => x == null) && whys.All(x => x == null || x.StartsWith("interface ", StringComparison.Ordinal)) ? null : whys.FirstOrDefault(x => x != null);
        }
        if (t.Generic == "Promise")
            return null;
        if (t.Generic == "record")
            return Unsupported(t.Sub[1]);
        // ObservableArray<T> (adoptedStyleSheets) as a sequence: read as a new array, set whole; in-place edits are not seen (Tech-Debt W26).
        if (t.Generic is "sequence" or "FrozenArray" or "ObservableArray")
            return Unsupported(t.Sub[0]);
        if (t.Name is "any" or "object" or "undefined" or "boolean" or "DOMString" or "USVString" or "ByteString" or "CSSOMString" || IsNumeric(t.Name) || BufferClr(t.Name) != null)
            return null;
        if (t.Name == "WindowProxy")
            return bound.ContainsKey("Window") ? null : "interface Window not bound";
        return model.KindOf(t.Name) switch
        {
            "interface" => bound.ContainsKey(t.Name) ? null : $"interface {t.Name} not bound",
            "dictionary" => DictionaryUnsupported(t.Name),
            "enum" or "callback interface" or "callback" => null,
            null => $"unknown type {t.Name}",
            string k => $"{k} {t.Name}",
        };
    }

    private readonly HashSet<string> _checking = [];

    private string DictionaryUnsupported(string name)
    {
        if (!_checking.Add(name))
            return null;
        try
        {
            for (string n = name; n != null; n = model.Defs[n].Inherits)
            {
                foreach (Member f in model.Defs[n].Members.Where(f => f.Required))
                {
                    if (Unsupported(f.Type) is { } why)
                        return $"dictionary {name}'s required {f.Name}: {why}";
                }
            }
            return null;
        }
        finally
        {
            _checking.Remove(name);
        }
    }

    public string ClrType(IdlType raw)
    {
        IdlType t = Norm(raw);
        if (t.Union)
            return UnionType(t);
        if (t.Generic == "Promise")
            return "JsValue";
        if (t.Generic is "sequence" or "FrozenArray" or "ObservableArray")
            return ClrType(t.Sub[0]) + "[]";
        if (t.Generic == "record")
            return $"KeyValuePair<string, {ClrType(t.Sub[1])}>[]";
        if (BufferClr(t.Name) is { } buffer)
            return buffer;
        return t.Name switch
        {
            "DOMString" or "USVString" or "ByteString" or "CSSOMString" => "string",
            "WindowProxy" => "JsObject",
            "boolean" => "bool",
            "byte" => "sbyte",
            "octet" => "byte",
            "short" => "short",
            "unsigned short" => "ushort",
            "long" => "int",
            "unsigned long" => "uint",
            "long long" => "long",
            "unsigned long long" => "ulong",
            "float" or "unrestricted float" => "float",
            "double" or "unrestricted double" => "double",
            "any" => "JsValue",
            "object" => "JsObject",
            "undefined" => "void",
            _ => model.KindOf(t.Name) switch
            {
                "interface" => bound.TryGetValue(t.Name, out Bound b) ? NativeType(b) : "JsValue",
                "dictionary" => DictType(t.Name),
                "enum" => "string",
                "callback interface" => "JsObject",
                "callback" => "JsFunction",
                _ => "JsValue",
            },
        };
    }

    public static string NativeType(Bound b) => b.IsTarget || b.IsGlobal ? "JsObject" : b.Native;

    /// <summary>The conversion of <paramref name="v"/> (a <c>JsValue</c> expression) to the type's .NET value (§3.2).</summary>
    public string Convert(IdlType raw, string v, string where, List<ExtAttr> argExt = null)
    {
        IdlType t = Norm(raw);
        if (argExt != null && argExt.Count > 0)
            t = t.With(t.Nullable, [.. t.ExtAttrs, .. argExt]);
        if (t.Union)
            return $"{UnionType(t)}.From(dom, {v}, \"{where}\")";
        if (IsEventHandler(t))
            return $"Idl.ToHandler({v})";
        string inner = ConvertNonNull(t, v, where);
        if (!t.Nullable)
            return inner;
        string type = ClrType(t);
        if (IsValueType(t))
            return $"({v}.IsNullish ? ({type}?)null : {inner})";
        if (t.Name != null && model.KindOf(t.Name) == "dictionary")
            return inner;
        return $"({v}.IsNullish ? null : {inner})";
    }

    private string ConvertNonNull(IdlType t, string v, string where)
    {
        if (t.Generic == "Promise")
            return v;
        if (t.Generic is "sequence" or "FrozenArray" or "ObservableArray")
            return $"Idl.ToSequence(dom, {v}, (dom, x) => {Convert(t.Sub[0], "x", where)}, \"{where}\")";
        if (t.Generic == "record")
            return $"Idl.ToRecord(dom, {v}, (dom, x) => {Convert(t.Sub[0], "x", where)}, (dom, x) => {Convert(t.Sub[1], "x", where)}, \"{where}\")";
        if (BufferClr(t.Name) is { } bufferType)
            return $"Idl.ToBuffer<{bufferType}>({v}, \"{t.Name}\", \"{where}\")";
        bool enforce = t.Has("EnforceRange"), clamp = t.Has("Clamp");
        string range = enforce ? ", IntegerMode.EnforceRange" : clamp ? ", IntegerMode.Clamp" : "";
        return t.Name switch
        {
            "DOMString" when t.Has("LegacyNullToEmptyString") => $"Idl.ToStringNullEmpty({v})",
            "DOMString" or "ByteString" or "CSSOMString" => $"Idl.ToDomString({v})",
            "WindowProxy" => $"Host.TargetArg(dom, {v}, \"{where}\")",
            "USVString" => $"Idl.ToUsvString({v})",
            "boolean" => $"Conversions.ToBoolean({v})",
            "byte" => $"(sbyte)Idl.ToInteger({v}, -128, 127, 8, true{range})",
            "octet" => $"(byte)Idl.ToInteger({v}, 0, 255, 8, false{range})",
            "short" => $"(short)Idl.ToInteger({v}, -32768, 32767, 16, true{range})",
            "unsigned short" => $"(ushort)Idl.ToInteger({v}, 0, 65535, 16, false{range})",
            "long" => $"(int)Idl.ToInteger({v}, int.MinValue, int.MaxValue, 32, true{range})",
            "unsigned long" => $"(uint)Idl.ToInteger({v}, 0, uint.MaxValue, 32, false{range})",
            "long long" => $"(long)Idl.ToInteger({v}, -9007199254740991, 9007199254740991, 64, true{range})",
            "unsigned long long" => $"(ulong)Idl.ToInteger({v}, 0, 9007199254740991, 64, false{range})",
            "double" or "float" => $"({ClrType(t)})Idl.ToRestrictedDouble({v}, \"{where}\")",
            "unrestricted double" or "unrestricted float" => $"({ClrType(t)})Conversions.ToNumber({v})",
            "any" => v,
            "object" => $"Idl.ToObject({v}, \"{where}\")",
            _ => model.KindOf(t.Name) switch
            {
                "interface" => bound.TryGetValue(t.Name, out Bound b)
                    ? (b.IsTarget || b.IsGlobal ? $"Host.TargetArg(dom, {v}, \"{where}\")" : $"Host.Arg<{b.Native}>({v}, {b.Id}, {b.Depth}, \"{t.Name}\", \"{where}\")")
                    : v,
                "dictionary" => $"{DictType(t.Name)}.From(dom, {v}, \"{where}\")",
                "enum" => $"{EnumType(t.Name)}.From({v}, \"{where}\")",
                "callback interface" => $"Idl.ToCallbackInterface({v}, \"{where}\")",
                "callback" => model.Defs[t.Name].Has("LegacyTreatNonObjectAsNull") ? $"Idl.ToHandler({v})" : $"Idl.ToCallback({v}, \"{where}\")",
                _ => v,
            },
        };
    }

    /// <summary>The JavaScript value of <paramref name="e"/>, a .NET value of the type.</summary>
    public string ToJs(IdlType raw, string e)
    {
        IdlType t = Norm(raw);
        if (t.Union)
            return $"{UnionType(t)}.ToJs(dom, {e})";
        if (t.Generic == "Promise")
            return e;
        if (t.Generic is "sequence" or "FrozenArray" or "ObservableArray")
            return $"Idl.FromSequence(dom, {e}, static (dom, x) => {ToJs(t.Sub[0], "x")})";
        if (t.Generic == "record")
            return $"Idl.FromRecord(dom, {e}, static (dom, x) => {ToJs(t.Sub[1], "x")})";
        if (BufferClr(t.Name) != null)
            return $"Idl.FromObject({e})";
        if (IsEventHandler(t))
            return e;
        return t.Name switch
        {
            "DOMString" or "USVString" or "ByteString" or "CSSOMString" => t.Nullable ? $"Idl.FromString({e})" : $"new JsValue((object){e})",
            "WindowProxy" => $"Idl.FromObject({e})",
            "boolean" => t.Nullable ? $"({e} is bool b ? JsValue.FromBool(b) : JsValue.Null)" : $"JsValue.FromBool({e})",
            _ when IsNumeric(t.Name) => t.Nullable ? $"({e} is {{ }} n ? new JsValue((double)n) : JsValue.Null)" : $"new JsValue((double){e})",
            "any" => e,
            "object" => $"Idl.FromObject({e})",
            _ => model.KindOf(t.Name) switch
            {
                "interface" => bound.TryGetValue(t.Name, out Bound b) ? (b.IsTarget || b.IsGlobal ? $"Idl.FromObject({e})" : $"Host.Wrap(dom, {e})") : e,
                "enum" => $"new JsValue((object){e})",
                "dictionary" => $"(({DictType(t.Name)}){e}).ToJs(dom)",
                "callback" or "callback interface" => $"Idl.FromObject({e})",
                _ => e,
            },
        };
    }

    public string DefaultValue(IdlType raw, JsonElement d, string where)
    {
        IdlType t = Norm(raw);
        string kind = d.GetProperty("type").GetString();
        if (t.Union && kind is "boolean" or "number")
            return $"{UnionType(t)}.From(dom, {(kind == "boolean" ? (d.GetProperty("value").GetBoolean() ? "JsValue.True" : "JsValue.False") : $"new JsValue((double){Number(d.GetProperty("value").GetString())})")}, \"{where}\")";
        if (ClrType(t) == "JsValue" && kind == "null")
            return "JsValue.Null";
        return kind switch
        {
            "dictionary" when t.Generic == "record" => $"System.Array.Empty<KeyValuePair<string, {ClrType(t.Sub[1])}>>()",
            "dictionary" => t.Union ? $"{UnionType(t)}.From(dom, JsValue.Undefined, \"{where}\")" : $"{DictType(t.Name)}.From(dom, JsValue.Undefined, \"{where}\")",
            "boolean" => d.GetProperty("value").GetBoolean() ? "true" : "false",
            "number" => $"({ClrType(t)}){Number(d.GetProperty("value").GetString())}",
            "string" when t.Union => $"{UnionType(t)}.From(dom, new JsValue((object)\"{d.GetProperty("value").GetString()}\"), \"{where}\")",
            "string" => "\"" + d.GetProperty("value").GetString() + "\"",
            "null" when t.Union => $"{UnionType(t)}.From(dom, JsValue.Null, \"{where}\")",
            "null" => "null",
            "sequence" => $"System.Array.Empty<{ClrType(t.Sub[0])}>()",
            "Infinity" => d.GetProperty("negative").GetBoolean() ? "double.NegativeInfinity" : "double.PositiveInfinity",
            "NaN" => "double.NaN",
            string other => throw new NotSupportedException("default " + other),
        };
    }

    private static string Number(string s) => s.StartsWith("0x", StringComparison.Ordinal) ? long.Parse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) : s;

    public static string ConstValue(JsonElement v)
    {
        string type = v.GetProperty("type").GetString();
        if (type == "boolean")
            return v.GetProperty("value").GetBoolean() ? "1" : "0";
        return Number(v.GetProperty("value").GetString());
    }

    // ---- dictionaries, unions, enums: generated once each, into Types.g.cs

    public string DictType(string name)
    {
        string type = "Dict_" + name;
        if (Generated.ContainsKey(type))
            return type;
        Generated[type] = "";
        Definition def = model.Defs[name];
        string parent = def.Inherits != null ? DictType(def.Inherits) : null;
        // Members: the base dictionary's first (its Read), each dictionary's in code unit order (Web IDL §2.7), from every spec.
        List<Member> fields = def.Members.Where(m => m.Kind == "field").OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
        List<Member> required = [];
        for (string n = name; n != null; n = model.Defs[n].Inherits)
            required.AddRange(model.Defs[n].Members.Where(m => m.Kind == "field" && m.Required));
        var sb = new StringBuilder($"/// <summary>dictionary {name}.</summary>\npublic class {type}{(parent != null ? " : " + parent : "")}\n{{\n");
        foreach (Member f in fields)
        {
            IdlType t = model.Resolve(f.Type);
            string why = Unsupported(t);
            string clr = why != null ? "JsValue" : ClrType(t);
            bool optionalValue = f.Value == null && !f.Required && IsValueType(t);
            string init = f.Value is { } d && why == null && d.GetProperty("type").GetString() is not "dictionary" ? " = " + DefaultValue(t, d, "dictionary " + name).Replace("dom, ", "null, ") : "";
            sb.AppendLine($"    public {clr}{(optionalValue ? "?" : "")} {Field(f.Name)}{init};{(why != null ? $" // as given: {why}" : "")}");
            if (f.Value == null && !f.Required && !optionalValue)
                sb.AppendLine($"    public bool Has{Field(f.Name)};");
        }
        sb.AppendLine($"\n    public static {(parent != null ? "new " : "")}{type} From(DomRealm dom, JsValue v, string where)\n    {{");
        sb.AppendLine($"        var d = new {type}();\n        if (v.IsNullish)\n        {{");
        foreach (Member f in required)
            sb.AppendLine($"            throw JsException.TypeError(where + \": required member {f.Name} is undefined\");");
        sb.AppendLine("            return d;\n        }");
        sb.AppendLine("        if (v.O is not JsObject o)\n            throw JsException.TypeError(where + \": not an object\");");
        sb.AppendLine($"        d.Read_{Field(name)}(dom, o, where);\n        return d;\n    }}\n");
        sb.AppendLine($"    internal void Read_{Field(name)}(DomRealm dom, JsObject o, string where)\n    {{");
        if (parent != null)
            sb.AppendLine($"        Read_{Field(def.Inherits)}(dom, o, where);");
        foreach (Member f in fields)
        {
            IdlType t = model.Resolve(f.Type);
            bool optionalValue = f.Value == null && !f.Required && IsValueType(t);
            string conv = Unsupported(t) != null ? "x" : Convert(t, "x", $"{name}.{f.Name}");
            sb.AppendLine($"        {{\n            JsValue x = o.Get(\"{f.Name}\");");
            sb.AppendLine($"            if (!x.IsUndefined)\n            {{\n                {Field(f.Name)} = {conv};");
            if (f.Value == null && !f.Required && !optionalValue)
                sb.AppendLine($"                Has{Field(f.Name)} = true;");
            sb.AppendLine("            }");
            if (f.Required)
                sb.AppendLine($"            else\n                throw JsException.TypeError(where + \": required member {f.Name} is undefined\");");
            sb.AppendLine("        }");
        }
        sb.AppendLine("    }\n");
        sb.AppendLine($"    public {(parent != null ? "new " : "")}JsValue ToJs(DomRealm dom)\n    {{\n        JsObject o = dom.Realm.NewObject();\n        Write_{Field(name)}(dom, o);\n        return new JsValue(o);\n    }}\n");
        sb.AppendLine($"    internal void Write_{Field(name)}(DomRealm dom, JsObject o)\n    {{");
        if (parent != null)
            sb.AppendLine($"        Write_{Field(def.Inherits)}(dom, o);");
        foreach (Member f in fields)
        {
            IdlType t = model.Resolve(f.Type);
            if (Unsupported(t) != null)
                continue;
            bool optionalValue = f.Value == null && !f.Required && IsValueType(t);
            string value = optionalValue ? $"{Field(f.Name)}.Value" : Field(f.Name);
            string test = optionalValue ? $"{Field(f.Name)}.HasValue" : f.Value == null && !f.Required ? $"Has{Field(f.Name)}" : "true";
            sb.AppendLine($"        if ({test})\n            o.CreateDataProperty(\"{f.Name}\", {ToJs(t, value)});");
        }
        sb.AppendLine("    }\n}");
        Generated[type] = sb.ToString();
        return type;
    }

    public string EnumType(string name)
    {
        string type = "Enum_" + name;
        if (!Generated.ContainsKey(type))
        {
            List<string> values = model.Defs[name].EnumValues;
            Generated[type] = $"public static class {type}\n{{\n    private static readonly HashSet<string> Values = [{string.Join(", ", values.Select(v => "\"" + v + "\""))}];\n\n" +
                $"    public static string From(JsValue v, string where)\n    {{\n        string s = Idl.ToDomString(v);\n        return Values.Contains(s) ? s : throw JsException.TypeError($\"{{where}}: '{{s}}' is not a valid value of enumeration {name}\");\n    }}\n\n" +
                $"    /// <summary>An attribute's setter (Web IDL §3.7.6): null for a string not of the enumeration, which the setter ignores.</summary>\n" +
                $"    public static string OrNull(JsValue v)\n    {{\n        string s = Idl.ToDomString(v);\n        return Values.Contains(s) ? s : null;\n    }}\n}}\n";
        }
        return type;
    }

    /// <summary>A union type (Web IDL §3.2.24's conversion): one field per flattened member type and which one is set (-1: null).</summary>
    public string UnionType(IdlType t)
    {
        var members = new List<IdlType>();
        void Flatten(IdlType u)
        {
            foreach (IdlType m in u.Sub.Select(model.Resolve))
            {
                if (m.Union)
                    Flatten(m);
                else
                    members.Add(m);
            }
        }
        Flatten(t);
        bool undefinedMember = members.Any(m => m.Name == "undefined");
        members = members.Where(m => m.Name != "undefined" && Unsupported(m) == null).ToList();
        string type = "Union_" + string.Join("_or_", members.Select(m => Field(m.ToString().Replace("?", "").Replace(" ", "_").Replace(",", "_").Replace("<", "_").Replace(">", "").Replace("(", "").Replace(")", "")))) + (t.Nullable ? "_Nullable" : "");
        if (Generated.ContainsKey(type))
            return type;
        Generated[type] = "";
        var sb = new StringBuilder($"/// <summary>{t}</summary>\npublic struct {type}\n{{\n    public int Which;\n");
        for (int i = 0; i < members.Count; i++)
            sb.AppendLine($"    public {ClrType(members[i])} V{i};");
        sb.AppendLine($"\n    public static {type} From(DomRealm dom, JsValue v, string where)\n    {{");
        string Pick(int i, string conv) => $"new {type} {{ Which = {i}, V{i} = {conv} }}";
        int Find(Func<IdlType, bool> p) => members.FindIndex(m => p(m));
        int dict = Find(m => m.Name != null && model.KindOf(m.Name) == "dictionary");
        if (undefinedMember)
            sb.AppendLine($"        if (v.IsUndefined)\n            return new {type} {{ Which = -1 }};");
        if (t.Nullable || members.Any(m => m.Nullable))
            sb.AppendLine($"        if (v.IsNullish{(dict >= 0 ? " && false" : "")})\n            return new {type} {{ Which = -1 }};");
        if (dict >= 0)
            sb.AppendLine($"        if (v.IsNullish)\n            return {Pick(dict, Convert(members[dict], "v", "where").Replace("\"where\"", "where"))};");
        for (int i = 0; i < members.Count; i++)
        {
            if (members[i].Name != null && model.KindOf(members[i].Name) == "interface" && bound.TryGetValue(members[i].Name, out Bound b))
                sb.AppendLine(b.IsTarget || b.IsGlobal
                    ? $"        if (Host.IsTarget(dom, v))\n            return {Pick(i, "(JsObject)v.O")};"
                    : $"        if (Host.Is(v, {b.Id}, {b.Depth}))\n            return {Pick(i, $"Host.NativeOf<{b.Native}>(v)")};");
        }
        for (int i = 0; i < members.Count; i++)
        {
            if (BufferClr(members[i].Name) is { } bufferType)
                sb.AppendLine($"        if (Idl.IsBuffer(v, \"{members[i].Name}\"))\n            return {Pick(i, $"({bufferType})v.O")};");
        }
        int callback = Find(m => m.Name != null && model.KindOf(m.Name) == "callback");
        if (callback >= 0)
            sb.AppendLine($"        if (v.O is JsFunction f)\n            return {Pick(callback, "f")};");
        // A sequence takes the iterable objects before a dictionary or record beside it takes the others (Web IDL §3.2.24,
        // steps 11 and 12): roundRect's (unrestricted double or DOMPointInit or sequence<…>) radii.
        int record = Find(m => m.Generic == "record");
        int sequence = Find(m => m.Generic is "sequence" or "FrozenArray");
        int dictionaryLike = Find(m => m.Name != null && model.KindOf(m.Name) is "dictionary" or "callback interface");
        if ((record >= 0 || dictionaryLike >= 0) && sequence >= 0)
            sb.AppendLine($"        if (v.IsObject && Idl.IsIterable(v))\n            return {Pick(sequence, Convert(members[sequence], "v", t.ToString()))};");
        int objectish = record >= 0 ? record : Find(m => (m.Name != null && model.KindOf(m.Name) is "dictionary" or "callback interface") || m.Name == "object" || m.Generic is "sequence" or "FrozenArray");
        if (objectish >= 0)
            sb.AppendLine($"        if (v.IsObject)\n            return {Pick(objectish, objectish == record ? Convert(members[objectish], "v", t.ToString()) : Convert(members[objectish], "v", "where").Replace("\"where\"", "where"))};");
        int boolean = Find(m => m.Name == "boolean");
        int numeric = Find(m => IsNumeric(m.Name));
        int str = Find(m => m.Name is "DOMString" or "USVString" or "ByteString" or "CSSOMString" || (m.Name != null && model.KindOf(m.Name) == "enum"));
        int any = Find(m => m.Name == "any");
        if (boolean >= 0)
            sb.AppendLine($"        if (v.IsBoolean)\n            return {Pick(boolean, "Conversions.ToBoolean(v)")};");
        if (numeric >= 0)
            sb.AppendLine($"        if (v.IsNumber)\n            return {Pick(numeric, Convert(members[numeric], "v", "where").Replace("\"where\"", "where"))};");
        if (str >= 0)
            sb.AppendLine($"        return {Pick(str, Convert(members[str], "v", "where").Replace("\"where\"", "where"))};");
        else if (numeric >= 0)
            sb.AppendLine($"        return {Pick(numeric, Convert(members[numeric], "v", "where").Replace("\"where\"", "where"))};");
        else if (boolean >= 0)
            sb.AppendLine($"        return {Pick(boolean, "Conversions.ToBoolean(v)")};");
        else if (any >= 0)
            sb.AppendLine($"        return {Pick(any, "v")};");
        else
            sb.AppendLine($"        throw JsException.TypeError(where + \": not a {t}\");");
        sb.AppendLine("    }\n");
        sb.AppendLine("    public static JsValue ToJs(DomRealm dom, in " + type + " u) => u.Which switch\n    {");
        for (int i = 0; i < members.Count; i++)
            sb.AppendLine($"        {i} => {ToJs(members[i], "u.V" + i)},");
        sb.AppendLine($"        _ => {(undefinedMember ? "JsValue.Undefined" : "JsValue.Null")},\n    }};\n}}");
        Generated[type] = sb.ToString();
        return type;
    }

    public static string Field(string s) => string.Concat(s.Split('_', '-', ' ').Select(p => p.Length == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..]));
}
