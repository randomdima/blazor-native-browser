using System.Runtime.InteropServices;
using BlazorNative.Browser.JavaScript;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// StructuredSerializeWithTransfer and StructuredDeserializeWithTransfer (HTML §2.7.3–§2.7.7) for what a page keeps in
/// its session history, passes to <c>structuredClone</c> and posts to ports and workers: primitives (BigInt included),
/// their wrappers, dates, regular expressions, errors, arrays, plain objects, Maps and Sets, ArrayBuffers, typed arrays
/// and DataViews, Blobs and Files, identity and cycles kept; ArrayBuffers and MessagePorts transferred. The serialized form
/// holds no realm's objects, so it outlives the page that made it and crosses to a worker's thread.
/// </summary>
/// <remarks>
/// Not yet: SharedArrayBuffer (the engine makes no shared buffer over an existing block; JS agent request), resizable
/// buffers (cloned fixed). Functions, symbols and other platform objects throw <c>DataCloneError</c>. Maps and Sets are read
/// and made through the realm's <c>Map</c> and <c>Set</c> globals: the engine's tables are internal to it.
/// </remarks>
public static class StructuredClone
{
    private sealed class Composite(Composite.Kinds kind)
    {
        public enum Kinds { Object, Array, Date, Boxed, Error, RegExp, Map, Set, Buffer, View, Blob, Port }

        public readonly Kinds Kind = kind;
        public readonly List<(string Key, object Value)> Properties = new List<(string, object)>();
        public readonly List<(object Key, object Value)> Entries = new List<(object, object)>();
        public double Number;
        public JsValue Primitive;
        public string Name, Message;
        public byte[] Bytes;
        public Composite Buffer;
        public int Offset, Length;
        public BlobNative Blob;
        public TypedArrayKind? ViewKind;

        /// <summary>A transferred buffer's block, which its one deserialization takes as its own.</summary>
        public bool Transferred;
    }

    /// <summary>The serialized form of <paramref name="value"/>: a boxed primitive <see cref="JsValue"/>, or a graph of private records.</summary>
    public static object Serialize(DomRealm dom, JsValue value) => Serialize(dom, value, new Dictionary<JsObject, Composite>(ReferenceEqualityComparer.Instance));

    /// <summary>
    /// StructuredSerializeWithTransfer (§2.7.5): <paramref name="value"/> serialized, the ArrayBuffers in
    /// <paramref name="transfer"/> moved into it (detached here) and its MessagePorts' ends in <paramref name="ports"/>.
    /// </summary>
    public static object SerializeWithTransfer(DomRealm dom, JsValue value, JsObject[] transfer, out PortEnd[] ports)
    {
        var memory = new Dictionary<JsObject, Composite>(ReferenceEqualityComparer.Instance);
        var portList = new List<MessagePortNative>();
        var buffers = new List<ArrayBufferObject>();
        foreach (JsObject o in transfer ?? [])
        {
            if (memory.ContainsKey(o))
                throw DomError.DataClone(dom, "An object could not be transferred: it is in the transfer list twice.");
            switch (o)
            {
                case ArrayBufferObject { IsShared: false, IsDetached: false } b:
                    memory[o] = new Composite(Composite.Kinds.Buffer);
                    buffers.Add(b);
                    break;
                case PlatformObject { Native: MessagePortNative { Detached: false } p }:
                    memory[o] = new Composite(Composite.Kinds.Port) { Offset = portList.Count };
                    portList.Add(p);
                    break;
                default:
                    throw DomError.DataClone(dom, "An object could not be transferred: only unshared, undetached ArrayBuffers and MessagePorts can be.");
            }
        }
        object serialized = Serialize(dom, value, memory);
        foreach (ArrayBufferObject b in buffers)
        {
            (memory[b].Bytes, memory[b].Transferred) = (Take(b), true);
            b.Detach();
        }
        ports = new PortEnd[portList.Count];
        for (int i = 0; i < ports.Length; i++)
        {
            ports[i] = portList[i].End;
            portList[i].Detached = true;
            ports[i].Unbind();
        }
        return serialized;
    }

    /// <summary>A transferred buffer's block: its array itself when the buffer spans all of it, else a copy.</summary>
    private static byte[] Take(ArrayBufferObject b)
        => MemoryMarshal.TryGetArray<byte>(b.Memory, out ArraySegment<byte> segment) && segment.Offset == 0 && segment.Count == segment.Array.Length ? segment.Array : b.Bytes.ToArray();

    private static object Serialize(DomRealm dom, JsValue value, Dictionary<JsObject, Composite> memory)
    {
        if (value.O is JsSymbol)
            throw DomError.DataClone(dom, "A symbol could not be cloned.");
        if (value.O is not JsObject o)
            return value;
        if (memory.TryGetValue(o, out Composite seen))
            return seen;
        switch (o)
        {
            case JsFunction:
                throw DomError.DataClone(dom, "A function could not be cloned.");
            case PlatformObject { Native: BlobNative blob }:
                return memory[o] = new Composite(Composite.Kinds.Blob) { Blob = blob };
            case PlatformObject p:
                throw DomError.DataClone(dom, $"{p.Info.Name} object could not be cloned.");
            case PrimitiveObject boxed:
                if (boxed.Primitive.O is JsSymbol)
                    throw DomError.DataClone(dom, "A symbol could not be cloned.");
                return memory[o] = new Composite(Composite.Kinds.Boxed) { Primitive = boxed.Primitive };
            case DateObject date:
                return memory[o] = new Composite(Composite.Kinds.Date) { Number = date.Time };
            case RegExpObject { Program: { } program }:
                return memory[o] = new Composite(Composite.Kinds.RegExp) { Name = program.Source, Message = program.FlagsText };
            case ArrayBufferObject buffer:
                if (buffer.IsShared)
                    throw DomError.DataClone(dom, "A SharedArrayBuffer could not be cloned.");
                if (buffer.IsDetached)
                    throw DomError.DataClone(dom, "An ArrayBuffer is detached and could not be cloned.");
                return memory[o] = new Composite(Composite.Kinds.Buffer) { Bytes = buffer.Bytes.ToArray() };
            case ArrayBufferView view:
                if (view.IsOutOfBounds)
                    throw DomError.DataClone(dom, "An ArrayBuffer view is out of bounds and could not be cloned.");
                var c = memory[o] = new Composite(Composite.Kinds.View)
                {
                    ViewKind = view is TypedArrayObject t ? t.Kind : null,
                    Offset = view.ByteOffset,
                    Length = view is TypedArrayObject ta ? ta.Length : view.ByteLength,
                };
                c.Buffer = (Composite)Serialize(dom, new JsValue(view.Buffer), memory);
                return c;
            case ErrorObject:
                return memory[o] = new Composite(Composite.Kinds.Error)
                {
                    Name = o.Get("name").O is string name && name is "EvalError" or "RangeError" or "ReferenceError" or "SyntaxError" or "TypeError" or "URIError" ? name : "Error",
                    Message = Own(o, "message") is { } message ? Conversions.ToString(message) : null,
                };
        }
        switch (o.GetType().Name)
        {
            case "MapObject":
                return SerializeEntries(dom, o, new Composite(Composite.Kinds.Map), "Map", memory);
            case "SetObject":
                return SerializeEntries(dom, o, new Composite(Composite.Kinds.Set), "Set", memory);
        }
        var composite = memory[o] = new Composite(o is JsArray ? Composite.Kinds.Array : Composite.Kinds.Object);
        if (o is JsArray)
            composite.Number = Conversions.ToNumber(o.Get("length"));
        foreach (object key in o.OwnPropertyKeys())
        {
            if (key is string name && o.TryGetOwnSlot(name, out _, out PropertyFlags flags) && (flags & PropertyFlags.Enumerable) != 0)
                composite.Properties.Add((name, Serialize(dom, o.Get(name), memory)));
        }
        return composite;
    }

    /// <summary>A Map's or Set's entries (§2.7.3 steps 18–19), copied first so serializing them cannot change what is walked.</summary>
    private static Composite SerializeEntries(DomRealm dom, JsObject o, Composite c, string constructor, Dictionary<JsObject, Composite> memory)
    {
        memory[o] = c;
        var forEach = (JsFunction)((JsObject)((JsObject)dom.Realm.GlobalObject.Get(constructor).O).Get("prototype").O).Get("forEach").O;
        var copied = new List<(JsValue, JsValue)>();
        forEach.Call(new JsValue(o), [new JsValue(dom.Realm.Function("", 2, (_, a) =>
        {
            copied.Add((Realm.Arg(a, 1), Realm.Arg(a, 0)));
            return JsValue.Undefined;
        }))]);
        foreach ((JsValue key, JsValue value) in copied)
            c.Entries.Add((Serialize(dom, key, memory), c.Kind == Composite.Kinds.Map ? Serialize(dom, value, memory) : null));
        return c;
    }

    private static JsValue? Own(JsObject o, string key) => o.TryGetOwnSlot(key, out _, out _) ? o.Get(key) : (JsValue?)null;

    /// <summary>The value <paramref name="serialized"/> describes, made in <paramref name="realm"/>; null is JavaScript's null.</summary>
    public static JsValue Deserialize(Realm realm, object serialized)
        => serialized == null ? JsValue.Null : Deserialize(realm, null, serialized, [], new Dictionary<Composite, JsObject>(ReferenceEqualityComparer.Instance));

    /// <summary>StructuredDeserializeWithTransfer (§2.7.7): the value made in <paramref name="dom"/>'s realm, the ends in <paramref name="ends"/> held by new ports there.</summary>
    public static JsValue Deserialize(DomRealm dom, object serialized, PortEnd[] ends, out MessagePortNative[] ports)
    {
        ports = new MessagePortNative[ends?.Length ?? 0];
        for (int i = 0; i < ports.Length; i++)
            ports[i] = MessagePortImpl.Make(dom, ends[i]);
        return serialized == null ? JsValue.Null : Deserialize(dom.Realm, dom, serialized, ports, new Dictionary<Composite, JsObject>(ReferenceEqualityComparer.Instance));
    }

    private static JsValue Deserialize(Realm realm, DomRealm dom, object serialized, MessagePortNative[] ports, Dictionary<Composite, JsObject> memory)
    {
        if (serialized is JsValue primitive)
            return primitive;
        var c = (Composite)serialized;
        if (memory.TryGetValue(c, out JsObject made))
            return new JsValue(made);
        JsObject o;
        switch (c.Kind)
        {
            case Composite.Kinds.Boxed:
                o = (JsObject)((JsFunction)realm.GlobalObject.Get("Object").O).Call1(JsValue.Undefined, c.Primitive).O;
                break;
            case Composite.Kinds.Date:
                o = Construct(realm, "Date", new JsValue(c.Number));
                break;
            case Composite.Kinds.RegExp:
                o = Construct(realm, "RegExp", new JsValue(c.Name), new JsValue(c.Message));
                break;
            case Composite.Kinds.Error:
                o = c.Message == null ? Construct(realm, c.Name) : Construct(realm, c.Name, new JsValue(c.Message));
                break;
            case Composite.Kinds.Array:
                JsArray array = realm.NewArray();
                array.Set("length", new JsValue(c.Number), new JsValue(array));
                o = array;
                break;
            case Composite.Kinds.Buffer:
                // A cloned block was copied when serialized; each deserialization (a history entry's, again and again) owns a copy of it.
                o = c.Transferred ? ArrayBufferObject.Create(realm, c.Bytes) : ArrayBufferObject.Create(realm, c.Bytes.AsSpan());
                break;
            case Composite.Kinds.View:
                var buffer = (ArrayBufferObject)Deserialize(realm, dom, c.Buffer, ports, memory).O;
                o = c.ViewKind is { } kind
                    ? TypedArrayObject.Create(realm, kind, buffer, c.Offset, c.Length)
                    : Construct(realm, "DataView", new JsValue(buffer), new JsValue(c.Offset), new JsValue(c.Length));
                break;
            case Composite.Kinds.Blob:
                if (dom == null)
                    throw JsException.TypeError("A Blob could not be deserialized here.");
                o = c.Blob is FileNative f ? FileImpl.Make(dom, f.Bytes, f.Name, f.Type).Wrapper : BlobImpl.Make(dom, c.Blob.Bytes, c.Blob.Type).Wrapper;
                break;
            case Composite.Kinds.Port:
                o = ports[c.Offset].Wrapper;
                break;
            case Composite.Kinds.Map:
            case Composite.Kinds.Set:
                bool map = c.Kind == Composite.Kinds.Map;
                o = Construct(realm, map ? "Map" : "Set");
                memory[c] = o;
                var add = (JsFunction)o.Get(map ? "set" : "add").O;
                foreach ((object key, object value) in c.Entries)
                {
                    JsValue k = Deserialize(realm, dom, key, ports, memory);
                    if (map)
                        add.Call(new JsValue(o), [k, Deserialize(realm, dom, value, ports, memory)]);
                    else
                        add.Call(new JsValue(o), [k]);
                }
                return new JsValue(o);
            default:
                o = realm.NewObject();
                break;
        }
        memory[c] = o;
        foreach ((string key, object value) in c.Properties)
            o.CreateDataProperty(key, Deserialize(realm, dom, value, ports, memory));
        return new JsValue(o);
    }

    private static JsObject Construct(Realm realm, string constructor, params JsValue[] args)
    {
        var f = (JsFunction)realm.GlobalObject.Get(constructor).O;
        return f.Construct(args, f);
    }
}

public static partial class WindowOrWorkerGlobalScopeImpl
{
    /// <summary>structuredClone (§2.7.8): serialized with its transfers and deserialized at once, in this realm.</summary>
    public static JsValue structuredClone(DomRealm dom, JsObject self, JsValue value, Dict_StructuredSerializeOptions options)
    {
        object serialized = StructuredClone.SerializeWithTransfer(dom, value, options.Transfer, out PortEnd[] ends);
        return StructuredClone.Deserialize(dom, serialized, ends, out _);
    }
}
