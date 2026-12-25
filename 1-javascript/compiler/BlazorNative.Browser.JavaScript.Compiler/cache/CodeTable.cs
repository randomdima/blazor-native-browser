using System.Numerics;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// The table beside a code cache image (JS9): the script's <see cref="FunctionCode"/>s and the constants their methods
/// read by index, as records the load rebuilds them from. Sites are rebuilt empty (what they cache is the realm's);
/// a nested function's code is a reference, so recursion and sharing survive.
/// </summary>
static class CodeTable
{
    enum Tag : byte
    {
        Code, PropertySite, GlobalSite, RegExpSite, BigInt, AllocationSite, TemplateSite, Strings, Ints, Codes, Globals,
        ScriptReferrer, Module, ImportCell, LiteralTemplate, String,
    }

    /// <summary>A template's value kinds (a nested literal is written in place).</summary>
    enum ValueTag : byte { Undefined, Null, True, False, Hole, Number, String, Nested }

    [Flags]
    enum CodeFlags : byte { Strict = 1, Generator = 2, Async = 4, Promotable = 8, Chunk = 16 }

    /// <summary>Whether the table can rebuild every one of <paramref name="constants"/>.</summary>
    public static bool Rebuildable(object[] constants, CompilationUnit unit)
    {
        if (constants is null)
            return true;
        foreach (var c in constants)
            if (c is not (FunctionCode or GlobalSite or RegExpSite or JsBigInt or AllocationSite or TemplateSite or string or string[] or int[]
                or FunctionCode[] or GlobalDeclarations or ImportCell or PropertySite { Key: string } or LiteralTemplate)
                && !(c is ModuleCode && c == unit.Referrer))
                return false;
        return true;
    }

    public sealed class Writer(CompilationUnit unit, CodeRecorder recorder)
    {
        readonly Dictionary<object, int> ids = new(ReferenceEqualityComparer.Instance);
        readonly List<object> objects = [];
        readonly BinaryWriter w = new(new MemoryStream());

        int Id(object o)
        {
            if (o is null)
                return -1;
            if (!ids.TryGetValue(o, out int id))
            {
                ids[o] = id = objects.Count;
                objects.Add(o);
            }
            return id;
        }

        void Str(string s)
        {
            w.Write(s is not null);
            if (s is not null)
                w.Write(s);
        }

        void Refs(object[] items)
        {
            w.Write(items?.Length ?? -1);
            if (items is not null)
                foreach (var o in items)
                    w.Write(Id(o));
        }

        void Request(ModuleRequest r)
        {
            Str(r?.Specifier);
            w.Write((byte)(r?.Type ?? 0));
        }

        void Export(ExportEntry e)
        {
            Str(e.ExportName);
            w.Write(e.Request is not null);
            if (e.Request is not null)
                Request(e.Request);
            Str(e.ImportName);
            w.Write(e.LocalSlot);
        }

        public byte[] Write(object root)
        {
            w.Write(Id(root));
            // Records reference later ones by id; the reader fixes references once all exist.
            for (int i = 0; i < objects.Count; i++)
                Record(objects[i]);
            w.Write((byte)0xFF);
            w.Flush();
            return ((MemoryStream)w.BaseStream).ToArray();
        }

        void Record(object o)
        {
            switch (o)
            {
                case FunctionCode code:
                    w.Write((byte)Tag.Code);
                    Function(code);
                    break;
                case PropertySite p:
                    w.Write((byte)Tag.PropertySite);
                    w.Write((string)p.Key);
                    w.Write(p.Strict);
                    w.Write(p.Position);
                    break;
                case GlobalSite g:
                    w.Write((byte)Tag.GlobalSite);
                    w.Write(g.Name);
                    w.Write(g.Strict);
                    w.Write(g.Position);
                    break;
                case RegExpSite r:
                    w.Write((byte)Tag.RegExpSite);
                    w.Write(r.Pattern);
                    w.Write(r.Flags);
                    break;
                case JsBigInt b:
                    w.Write((byte)Tag.BigInt);
                    var bytes = b.Value.ToByteArray();
                    w.Write(bytes.Length);
                    w.Write(bytes);
                    break;
                case AllocationSite a:
                    w.Write((byte)Tag.AllocationSite);
                    w.Write(a.Properties);
                    break;
                case TemplateSite t:
                    w.Write((byte)Tag.TemplateSite);
                    w.Write(t.Raw.Length);
                    for (int i = 0; i < t.Raw.Length; i++)
                    {
                        Str(t.Cooked[i]);
                        w.Write(t.Raw[i]);
                    }
                    break;
                case string literal:
                    // A tier-0 method's string literal (FunctionEmitter.EmitString), which may hold a lone surrogate.
                    w.Write((byte)Tag.String);
                    Utf16(literal);
                    break;
                case string[] strings:
                    w.Write((byte)Tag.Strings);
                    w.Write(strings.Length);
                    foreach (var s in strings)
                        Str(s);
                    break;
                case int[] ints:
                    w.Write((byte)Tag.Ints);
                    w.Write(ints.Length);
                    foreach (var n in ints)
                        w.Write(n);
                    break;
                case FunctionCode[] codes:
                    w.Write((byte)Tag.Codes);
                    Refs(codes);
                    break;
                case GlobalDeclarations g:
                    w.Write((byte)Tag.Globals);
                    foreach (var list in (List<string>[])[g.Vars, g.Functions, g.Lets, g.Consts])
                    {
                        w.Write(list.Count);
                        foreach (var s in list)
                            w.Write(s);
                    }
                    break;
                case ImportCell cell:
                    w.Write((byte)Tag.ImportCell);
                    w.Write(cell.Name);
                    break;
                case LiteralTemplate t:
                    w.Write((byte)Tag.LiteralTemplate);
                    Template(t);
                    break;
                case ModuleCode m when m == unit.Referrer && unit.Script?.Kind != FunctionKind.Module:
                    w.Write((byte)Tag.ScriptReferrer);
                    break;
                case ModuleCode m:
                    w.Write((byte)Tag.Module);
                    Module(m);
                    break;
                default:
                    throw new InvalidOperationException("no record for " + o.GetType());
            }
        }

        void Function(FunctionCode code)
        {
            var e = recorder.Entries.GetValueOrDefault(code);
            bool kept = e is { Broken: false };
            Str(code.Name);
            w.Write((byte)code.Kind);
            var flags = (code.Strict ? CodeFlags.Strict : 0) | (code.IsGenerator ? CodeFlags.Generator : 0) | (code.IsAsync ? CodeFlags.Async : 0)
                | (code.Promoter is not null ? CodeFlags.Promotable : 0) | (code.ChunkOf is not null ? CodeFlags.Chunk : 0);
            w.Write((byte)flags);
            if (code.ChunkOf is not null)
                w.Write(Id(code.ChunkOf));
            w.Write(code.Length);
            w.Write(code.Signature);
            w.Write(code.SourceStart);
            w.Write(code.SourceEnd);
            w.Write(code.ThisProperties);
            w.Write(unit.DuplicateOf(code));
            w.Write(kept ? e.Tier0 : -1);
            w.Write(kept ? e.Optimized : -1);
            w.Write(kept ? e.Body : -1);
            Refs(kept ? code.Constants : null);
            Refs(kept && e.Body >= 0 ? code.BodyConstants : null);
        }

        /// <summary>A string as its UTF-16 code units: a literal may hold a lone surrogate, which UTF-8 cannot carry.</summary>
        void Utf16(string s)
        {
            w.Write(s.Length);
            w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(s.AsSpan()));
        }

        void Template(LiteralTemplate t)
        {
            w.Write(t.Values.Length);
            w.Write(t.Keys is not null);
            for (int i = 0; i < t.Values.Length; i++)
            {
                if (t.Keys is not null)
                    Utf16(t.Keys[i]);
                if (t.Nested?[i] is { } nested)
                {
                    w.Write((byte)ValueTag.Nested);
                    Template(nested);
                    continue;
                }
                var v = t.Values[i];
                if (v.IsNumber)
                {
                    w.Write((byte)ValueTag.Number);
                    w.Write(v.D);
                }
                else if (v.O is string s)
                {
                    w.Write((byte)ValueTag.String);
                    Utf16(s);
                }
                else
                    w.Write((byte)(v.IsHole ? ValueTag.Hole : v.IsNull ? ValueTag.Null : v.IsUndefined ? ValueTag.Undefined
                        : ReferenceEquals(v.O, JsValue.True.O) ? ValueTag.True : ReferenceEquals(v.O, JsValue.False.O) ? ValueTag.False : throw new InvalidOperationException("no record for a template's " + v)));
            }
        }

        void Module(ModuleCode m)
        {
            w.Write(Id(m.Body));
            w.Write(m.EnvironmentSize);
            w.Write(m.HasTopLevelAwait);
            w.Write(m.Slots.Count);
            foreach (var (slot, kind, function, name) in m.Slots)
            {
                w.Write(slot);
                w.Write((byte)kind);
                w.Write(Id(function));
                Str(name);
            }
            w.Write(m.RequestedModules.Count);
            foreach (var r in m.RequestedModules)
                Request(r);
            w.Write(m.Imports.Count);
            foreach (var i in m.Imports)
            {
                Request(i.Request);
                Str(i.ImportName);
                w.Write(Id(i.Cell));
            }
            w.Write(m.NamespaceImports.Count);
            foreach (var (request, slot) in m.NamespaceImports)
            {
                Request(request);
                w.Write(slot);
            }
            foreach (var list in (List<ExportEntry>[])[m.LocalExports, m.IndirectExports, m.StarExports])
            {
                w.Write(list.Count);
                foreach (var e in list)
                    Export(e);
            }
        }
    }

    /// <summary>A function as the table describes it: its code, and its methods' serials in the image (-1: none).</summary>
    public sealed class Function
    {
        public FunctionCode Code;
        public int Tier0, Optimized, Body, Duplicate;
        public bool Promotable;
        public bool Kept => Tier0 >= 0 || Optimized >= 0;
    }

    public sealed class Reader(byte[] data, Realm realm, ScriptSource source, string sourceName, ModuleCode scriptReferrer)
    {
        readonly BinaryReader r = new(new MemoryStream(data));
        readonly List<object> objects = [];
        readonly List<Action> fixups = [];
        public readonly List<Function> Functions = [];

        string Str() => r.ReadBoolean() ? r.ReadString() : null;

        object[] Refs(Func<int, object[]> make)
        {
            int n = r.ReadInt32();
            if (n < 0)
                return null;
            var array = make(n);
            var refs = new int[n];
            for (int i = 0; i < n; i++)
                refs[i] = r.ReadInt32();
            fixups.Add(() =>
            {
                for (int i = 0; i < refs.Length; i++)
                    array[i] = At(refs[i]);
            });
            return array;
        }

        object At(int id) => id < 0 ? null : objects[id];

        ModuleRequest Request()
        {
            string specifier = Str();
            var type = (ModuleType)r.ReadByte();
            return specifier is null ? null : new ModuleRequest(specifier, type);
        }

        ExportEntry Export()
        {
            string name = Str();
            var request = r.ReadBoolean() ? Request() : null;
            return new ExportEntry(name, request, Str(), r.ReadInt32());
        }

        /// <summary>The root: the script's top-level code or the module's record code.</summary>
        public object Read()
        {
            int root = r.ReadInt32();
            for (byte tag; (tag = r.ReadByte()) != 0xFF;)
                objects.Add(Record((Tag)tag));
            foreach (var f in fixups)
                f();
            return At(root);
        }

        object Record(Tag tag)
        {
            switch (tag)
            {
                case Tag.Code:
                    return Code();
                case Tag.PropertySite:
                    return new PropertySite(r.ReadString(), r.ReadBoolean(), r.ReadInt32(), realm?.ObjectPrototype);
                case Tag.GlobalSite:
                    return new GlobalSite(r.ReadString(), r.ReadBoolean(), r.ReadInt32());
                case Tag.RegExpSite:
                    return new RegExpSite(r.ReadString(), r.ReadString());
                case Tag.BigInt:
                    return new JsBigInt(new BigInteger(r.ReadBytes(r.ReadInt32())));
                case Tag.AllocationSite:
                    return new AllocationSite(realm, r.ReadInt32());
                case Tag.TemplateSite:
                {
                    int n = r.ReadInt32();
                    var cooked = new string[n];
                    var raw = new string[n];
                    for (int i = 0; i < n; i++)
                    {
                        cooked[i] = Str();
                        raw[i] = r.ReadString();
                    }
                    return new TemplateSite(cooked, raw);
                }
                case Tag.Strings:
                {
                    var strings = new string[r.ReadInt32()];
                    for (int i = 0; i < strings.Length; i++)
                        strings[i] = Str();
                    return strings;
                }
                case Tag.Ints:
                {
                    var ints = new int[r.ReadInt32()];
                    for (int i = 0; i < ints.Length; i++)
                        ints[i] = r.ReadInt32();
                    return ints;
                }
                case Tag.Codes:
                    return Refs(n => new FunctionCode[n]);
                case Tag.Globals:
                {
                    var g = new GlobalDeclarations();
                    foreach (var list in (List<string>[])[g.Vars, g.Functions, g.Lets, g.Consts])
                        for (int n = r.ReadInt32(); n > 0; n--)
                            list.Add(r.ReadString());
                    return g;
                }
                case Tag.ImportCell:
                    return new ImportCell(r.ReadString());
                case Tag.LiteralTemplate:
                    return Template();
                case Tag.String:
                    return Utf16();
                case Tag.ScriptReferrer:
                    return scriptReferrer;
                case Tag.Module:
                    return Module();
                default:
                    throw new InvalidDataException("code cache table: tag " + tag);
            }
        }

        string Utf16()
        {
            int length = r.ReadInt32();
            return new string(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(r.ReadBytes(length * 2)));
        }

        LiteralTemplate Template()
        {
            int n = r.ReadInt32();
            var keys = r.ReadBoolean() ? new string[n] : null;
            var values = new JsValue[n];
            LiteralTemplate[] nested = null;
            for (int i = 0; i < n; i++)
            {
                if (keys is not null)
                    keys[i] = Utf16();
                switch ((ValueTag)r.ReadByte())
                {
                    case ValueTag.Nested:
                        (nested ??= new LiteralTemplate[n])[i] = Template();
                        break;
                    case ValueTag.Number:
                        values[i] = new JsValue(r.ReadDouble());
                        break;
                    case ValueTag.String:
                        values[i] = new JsValue(Utf16());
                        break;
                    case var tag:
                        values[i] = tag switch
                        {
                            ValueTag.Undefined => JsValue.Undefined,
                            ValueTag.Null => JsValue.Null,
                            ValueTag.True => JsValue.True,
                            ValueTag.False => JsValue.False,
                            ValueTag.Hole => JsValue.Hole,
                            _ => throw new InvalidDataException("code cache table: template value " + tag),
                        };
                        break;
                }
            }
            return new LiteralTemplate(realm, keys, values, nested);
        }

        FunctionCode Code()
        {
            var code = new FunctionCode
            {
                Name = Str(),
                Kind = (FunctionKind)r.ReadByte(),
                Source = source,
                SourceName = sourceName,
            };
            var flags = (CodeFlags)r.ReadByte();
            code.Strict = flags.HasFlag(CodeFlags.Strict);
            code.IsGenerator = flags.HasFlag(CodeFlags.Generator);
            code.IsAsync = flags.HasFlag(CodeFlags.Async);
            if (flags.HasFlag(CodeFlags.Chunk))
            {
                int chunkOf = r.ReadInt32();
                fixups.Add(() => code.ChunkOf = (FunctionCode)At(chunkOf));
            }
            code.Length = r.ReadInt32();
            code.Signature = r.ReadInt32();
            code.SourceStart = r.ReadInt32();
            code.SourceEnd = r.ReadInt32();
            code.ThisProperties = r.ReadInt32();
            var f = new Function
            {
                Code = code,
                Duplicate = r.ReadInt32(),
                Tier0 = r.ReadInt32(),
                Optimized = r.ReadInt32(),
                Body = r.ReadInt32(),
                Promotable = flags.HasFlag(CodeFlags.Promotable),
            };
            code.Constants = Refs(n => new object[n]);
            code.BodyConstants = Refs(n => new object[n]);
            Functions.Add(f);
            return code;
        }

        ModuleCode Module()
        {
            var m = new ModuleCode();
            int body = r.ReadInt32();
            fixups.Add(() => m.Body = (FunctionCode)At(body));
            m.EnvironmentSize = r.ReadInt32();
            m.HasTopLevelAwait = r.ReadBoolean();
            int count = r.ReadInt32();
            var slots = new (int Slot, ModuleSlotKind Kind, int Function, string Name)[count];
            for (int i = 0; i < count; i++)
                slots[i] = (r.ReadInt32(), (ModuleSlotKind)r.ReadByte(), r.ReadInt32(), Str());
            fixups.Add(() =>
            {
                foreach (var s in slots)
                    m.Slots.Add((s.Slot, s.Kind, (FunctionCode)At(s.Function), s.Name));
            });
            for (int n = r.ReadInt32(); n > 0; n--)
                m.RequestedModules.Add(Request());
            count = r.ReadInt32();
            var imports = new (ModuleRequest Request, string Name, int Cell)[count];
            for (int i = 0; i < count; i++)
                imports[i] = (Request(), Str(), r.ReadInt32());
            fixups.Add(() =>
            {
                foreach (var i in imports)
                    m.Imports.Add(new ImportEntry(i.Request, i.Name, (ImportCell)At(i.Cell)));
            });
            for (int n = r.ReadInt32(); n > 0; n--)
                m.NamespaceImports.Add((Request(), r.ReadInt32()));
            foreach (var list in (List<ExportEntry>[])[m.LocalExports, m.IndirectExports, m.StarExports])
                for (int n = r.ReadInt32(); n > 0; n--)
                    list.Add(Export());
            return m;
        }
    }
}
