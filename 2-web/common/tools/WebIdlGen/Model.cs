using System.Text.Json;

namespace WebIdlGen;

/// <summary>An extended attribute: its name and its right-hand side (an identifier or string, or a list).</summary>
sealed class ExtAttr
{
    public string Name;
    public string Rhs;
    public List<string> RhsList = [];
    /// <summary>An argument list's (<c>[LegacyFactoryFunction=Image(optional unsigned long width)]</c>), else empty.</summary>
    public List<Arg> Args = [];

    public static List<ExtAttr> Read(JsonElement e)
    {
        var list = new List<ExtAttr>();
        if (e.ValueKind != JsonValueKind.Array)
            return list;
        foreach (JsonElement a in e.EnumerateArray())
        {
            var x = new ExtAttr { Name = a.GetProperty("name").GetString() };
            if (a.TryGetProperty("rhs", out JsonElement rhs) && rhs.ValueKind == JsonValueKind.Object)
            {
                JsonElement v = rhs.GetProperty("value");
                if (rhs.GetProperty("type").GetString() == "*")
                    x.Rhs = "*";
                if (v.ValueKind == JsonValueKind.String)
                    x.Rhs = v.GetString().Trim('"');
                else if (v.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement i in v.EnumerateArray())
                    {
                        if (i.TryGetProperty("value", out JsonElement s) && s.ValueKind == JsonValueKind.String)
                            x.RhsList.Add(s.GetString());
                    }
                }
            }
            if (a.TryGetProperty("arguments", out JsonElement args) && args.ValueKind == JsonValueKind.Array)
                x.Args = [.. args.EnumerateArray().Select(Arg.Read)];
            list.Add(x);
        }
        return list;
    }
}

/// <summary>A type as webidl2.js writes it: a name, or a union or generic of types, nullable or not.</summary>
sealed class IdlType
{
    public string Name;
    public string Generic = "";
    public bool Nullable;
    public bool Union;
    public List<IdlType> Sub = [];
    public List<ExtAttr> ExtAttrs = [];

    public static IdlType Read(JsonElement e)
    {
        var t = new IdlType
        {
            Generic = e.GetProperty("generic").GetString(),
            Nullable = e.GetProperty("nullable").GetBoolean(),
            Union = e.GetProperty("union").GetBoolean(),
            ExtAttrs = ExtAttr.Read(e.GetProperty("extAttrs")),
        };
        JsonElement inner = e.GetProperty("idlType");
        if (inner.ValueKind == JsonValueKind.String)
            t.Name = inner.GetString();
        else
        {
            foreach (JsonElement s in inner.EnumerateArray())
                t.Sub.Add(Read(s));
        }
        return t;
    }

    public bool Has(string ext) => ExtAttrs.Any(a => a.Name == ext);

    public IdlType With(bool nullable, List<ExtAttr> ext) => new IdlType { Name = Name, Generic = Generic, Nullable = nullable, Union = Union, Sub = Sub, ExtAttrs = ext };

    public override string ToString() =>
        (Union ? "(" + string.Join(" or ", Sub) + ")" : Generic.Length > 0 ? Generic + "<" + string.Join(", ", Sub) + ">" : Name) + (Nullable ? "?" : "");
}

sealed class Arg
{
    public string Name;
    public IdlType Type;
    public bool Optional, Variadic;
    public JsonElement? Default;
    public List<ExtAttr> ExtAttrs = [];

    public static Arg Read(JsonElement arg) => new Arg
    {
        Name = arg.GetProperty("name").GetString(),
        Type = IdlType.Read(arg.GetProperty("idlType")),
        Optional = arg.GetProperty("optional").GetBoolean(),
        Variadic = arg.GetProperty("variadic").GetBoolean(),
        Default = arg.GetProperty("default").ValueKind == JsonValueKind.Object ? arg.GetProperty("default") : null,
        ExtAttrs = ExtAttr.Read(arg.GetProperty("extAttrs")),
    };
}

sealed class Member
{
    /// <summary>attribute, operation, const, constructor, field, iterable, maplike, setlike, async_iterable, or the empty stringifier.</summary>
    public string Kind;
    public string Name;
    public IdlType Type;
    public bool Readonly, Required;
    public string Special = "";
    public List<Arg> Args = [];
    public List<ExtAttr> ExtAttrs = [];
    public JsonElement? Value;
    public string Spec;

    /// <summary>An iterable's types: one for a value iterator, two for a pair iterator (<c>iterable&lt;K, V&gt;</c>).</summary>
    public int IterableArity;

    /// <summary>The mixin the member comes from, else null.</summary>
    public string Mixin;

    public bool Has(string ext) => ExtAttrs.Any(a => a.Name == ext);
    public ExtAttr Get(string ext) => ExtAttrs.FirstOrDefault(a => a.Name == ext);

    public Member From(string mixin) => new Member
    {
        Kind = Kind, Name = Name, Type = Type, Readonly = Readonly, Required = Required, Special = Special, Args = Args,
        ExtAttrs = ExtAttrs, Value = Value, Spec = Spec, Mixin = mixin, IterableArity = IterableArity,
    };

    public static Member Read(JsonElement m, string spec)
    {
        var x = new Member { Kind = m.GetProperty("type").GetString(), Spec = spec };
        if (m.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String)
            x.Name = n.GetString();
        if (m.TryGetProperty("idlType", out JsonElement t) && t.ValueKind == JsonValueKind.Object)
            x.Type = IdlType.Read(t);
        else if (t.ValueKind == JsonValueKind.Array)
            x.IterableArity = t.GetArrayLength();
        if (m.TryGetProperty("readonly", out JsonElement ro) && ro.ValueKind == JsonValueKind.True)
            x.Readonly = true;
        if (m.TryGetProperty("required", out JsonElement rq) && rq.ValueKind == JsonValueKind.True)
            x.Required = true;
        if (m.TryGetProperty("special", out JsonElement sp) && sp.ValueKind == JsonValueKind.String)
            x.Special = sp.GetString();
        if (m.TryGetProperty("extAttrs", out JsonElement ea))
            x.ExtAttrs = ExtAttr.Read(ea);
        if (m.TryGetProperty("value", out JsonElement v))
            x.Value = v;
        if (m.TryGetProperty("default", out JsonElement d) && d.ValueKind == JsonValueKind.Object)
            x.Value = d;
        if (m.TryGetProperty("arguments", out JsonElement a))
        {
            foreach (JsonElement arg in a.EnumerateArray())
                x.Args.Add(Arg.Read(arg));
        }
        return x;
    }
}

sealed class Definition
{
    /// <summary>interface, interface mixin, dictionary, enum, typedef, callback, callback interface, namespace.</summary>
    public string Kind;
    public string Name, Inherits, Spec;
    public List<Member> Members = [];
    public List<ExtAttr> ExtAttrs = [];
    public List<string> EnumValues = [];
    public IdlType Type;
    /// <summary>The mixins it includes, each with the spec of the <c>includes</c> statement.</summary>
    public List<(string Mixin, string Spec)> Includes = [];

    public bool Has(string ext) => ExtAttrs.Any(a => a.Name == ext);
    public ExtAttr Get(string ext) => ExtAttrs.FirstOrDefault(a => a.Name == ext);
}

/// <summary>webref's parsed IDL of every spec, partials and <c>includes</c> merged into their definitions.</summary>
sealed class IdlModel
{
    public readonly Dictionary<string, Definition> Defs = new();

    public static IdlModel Load(string idlparsed)
    {
        var model = new IdlModel();
        var partials = new List<(string Spec, JsonElement Def)>();
        foreach (string file in Directory.EnumerateFiles(idlparsed, "*.json").Order(StringComparer.Ordinal))
        {
            string spec = Path.GetFileNameWithoutExtension(file);
            // Not disposed: members keep elements (defaults, constants) for the emitter.
            JsonDocument document = JsonDocument.Parse(File.ReadAllText(file));
            JsonElement root = document.RootElement.GetProperty("idlparsed");
            foreach (JsonProperty p in root.GetProperty("idlNames").EnumerateObject())
            {
                Definition d = Read(p.Value, spec);
                model.Defs[d.Name] = d;
            }
            foreach (JsonProperty p in root.GetProperty("idlExtendedNames").EnumerateObject())
            {
                foreach (JsonElement x in p.Value.EnumerateArray())
                    partials.Add((spec, x));
            }
        }
        foreach ((string spec, JsonElement x) in partials)
        {
            string type = x.GetProperty("type").GetString();
            if (type == "includes")
            {
                if (model.Defs.TryGetValue(x.GetProperty("target").GetString(), out Definition target))
                    target.Includes.Add((x.GetProperty("includes").GetString(), spec));
                continue;
            }
            Definition partial = Read(x, spec);
            if (model.Defs.TryGetValue(partial.Name, out Definition main))
                main.Members.AddRange(partial.Members);
        }
        // A [LegacyWindowAlias] names the interface too, and other specs' IDL uses the old name as a type: SVG 2's SVGMatrix,
        // SVGPoint and SVGRect are Geometry's DOMMatrix, DOMPoint and DOMRect. Each alias resolves as a typedef of it.
        foreach (Definition d in model.Defs.Values.Where(d => d.Kind == "interface").ToList())
        {
            foreach (ExtAttr a in d.ExtAttrs.Where(a => a.Name == "LegacyWindowAlias"))
            {
                foreach (string alias in a.Rhs != null ? [a.Rhs] : a.RhsList)
                    model.Defs.TryAdd(alias, new Definition { Kind = "typedef", Name = alias, Spec = d.Spec, Type = new IdlType { Name = d.Name } });
            }
        }
        return model;
    }

    private static Definition Read(JsonElement e, string spec)
    {
        var d = new Definition { Kind = e.GetProperty("type").GetString(), Name = e.GetProperty("name").GetString(), Spec = spec };
        if (e.TryGetProperty("inheritance", out JsonElement inh) && inh.ValueKind == JsonValueKind.String)
            d.Inherits = inh.GetString();
        if (e.TryGetProperty("extAttrs", out JsonElement ea))
            d.ExtAttrs = ExtAttr.Read(ea);
        if (e.TryGetProperty("members", out JsonElement ms))
        {
            foreach (JsonElement m in ms.EnumerateArray())
                d.Members.Add(Member.Read(m, spec));
        }
        if (d.Kind == "enum")
        {
            foreach (JsonElement v in e.GetProperty("values").EnumerateArray())
                d.EnumValues.Add(v.GetProperty("value").GetString());
        }
        if ((d.Kind == "typedef" || d.Kind == "callback") && e.TryGetProperty("idlType", out JsonElement t))
            d.Type = IdlType.Read(t);
        if (d.Kind == "callback")
            d.Members.Add(Member.Read(e, spec));
        return d;
    }

    /// <summary>
    /// An interface's members from <paramref name="specs"/>: its own and its partials', then its mixins' where the
    /// <c>includes</c> is in one of them (Web IDL §2.5), each marked with its mixin.
    /// </summary>
    public List<Member> MembersOf(Definition d, ISet<string> specs)
    {
        var list = d.Members.Where(m => specs.Contains(m.Spec)).ToList();
        foreach ((string mixin, string spec) in d.Includes)
        {
            if (!specs.Contains(spec) || !Defs.TryGetValue(mixin, out Definition m))
                continue;
            list.AddRange(m.Members.Where(x => specs.Contains(x.Spec)).Select(x => x.From(mixin)));
        }
        return list;
    }

    /// <summary>A typedef followed to its type, nullability and extended attributes carried over.</summary>
    public IdlType Resolve(IdlType t)
    {
        // The buffer typedefs stay named: the bindings take them as one type each (Types.BufferClr).
        while (t.Name != null && t.Name is not ("BufferSource" or "AllowSharedBufferSource" or "ArrayBufferView") && Defs.TryGetValue(t.Name, out Definition d) && d.Kind == "typedef")
        {
            IdlType r = d.Type;
            t = r.With(t.Nullable || r.Nullable, [.. t.ExtAttrs, .. r.ExtAttrs]);
        }
        return t;
    }

    public string KindOf(string name) => name != null && Defs.TryGetValue(name, out Definition d) ? d.Kind : null;
}
