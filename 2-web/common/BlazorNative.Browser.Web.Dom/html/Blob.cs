using System.Text;
using BlazorNative.Browser.JavaScript;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>A <c>Blob</c> (File API §3): immutable bytes and a type, held in memory.</summary>
public class BlobNative : DomNative
{
    public byte[] Bytes = [];
    public string Type = "";
}

/// <summary>A <c>File</c> (File API §4): a blob with a name and a modification time.</summary>
public sealed class FileNative : BlobNative
{
    public string Name = "";
    public long LastModified;
}

public static class BlobImpl
{
    /// <summary>A type as the Blob constructor keeps it (§3.1): lower case, or empty when it holds anything outside U+0020–U+007E.</summary>
    internal static string NormalizeType(string type) => type.All(c => c is >= ' ' and <= '~') ? type.ToLowerInvariant() : "";

    /// <summary>"Process blob parts" (§3.1.1): strings as UTF-8 (line endings native with <c>endings: "native"</c>), buffers copied, blobs' bytes.</summary>
    internal static byte[] Parts(Union_BufferSource_or_Blob_or_USVString[] parts, string endings)
    {
        using var bytes = new MemoryStream();
        foreach (Union_BufferSource_or_Blob_or_USVString part in parts ?? [])
        {
            switch (part.Which)
            {
                case 0:
                    bytes.Write(Idl.CopyOf(part.V0));
                    break;
                case 1:
                    bytes.Write(part.V1.Bytes);
                    break;
                default:
                    string s = endings == "native" ? part.V2.Replace("\r\n", "\n").Replace('\r', '\n') : part.V2;
                    bytes.Write(Encoding.UTF8.GetBytes(s));
                    break;
            }
        }
        return bytes.ToArray();
    }

    public static BlobNative Construct(DomRealm dom, Union_BufferSource_or_Blob_or_USVString[] parts, Dict_BlobPropertyBag options)
        => new BlobNative { Bytes = Parts(parts, options.Endings), Type = NormalizeType(options.Type) };

    internal static BlobNative Make(DomRealm dom, byte[] bytes, string type) => Host.Make(dom, new BlobNative { Bytes = bytes, Type = NormalizeType(type ?? "") }, InterfaceIds.Blob);

    public static ulong get_size(DomRealm dom, BlobNative self) => (ulong)self.Bytes.Length;
    public static string get_type(DomRealm dom, BlobNative self) => self.Type;

    /// <summary>slice (§3.3.1): negative positions from the end, clamped; the new blob's type as given.</summary>
    public static BlobNative slice(DomRealm dom, BlobNative self, long? start, long? end, string contentType)
    {
        long size = self.Bytes.Length;
        long from = start is long s ? (s < 0 ? Math.Max(size + s, 0) : Math.Min(s, size)) : 0;
        long to = end is long e ? (e < 0 ? Math.Max(size + e, 0) : Math.Min(e, size)) : size;
        byte[] bytes = to > from ? self.Bytes[(int)from..(int)to] : [];
        return Make(dom, bytes, contentType ?? "");
    }

    public static ReadableStreamNative stream(DomRealm dom, BlobNative self) => ReadableStreamImpl.FromBytes(dom, self.Bytes);

    public static JsValue text(DomRealm dom, BlobNative self) => Promised(dom, new JsValue((object)BodyImpl.Decode(self.Bytes)));
    public static JsValue arrayBuffer(DomRealm dom, BlobNative self) => Promised(dom, new JsValue(ArrayBufferObject.Create(dom.Realm, self.Bytes.AsSpan())));
    public static JsValue bytes(DomRealm dom, BlobNative self) => Promised(dom, new JsValue(BodyImpl.Uint8Array(dom, self.Bytes)));

    internal static JsValue Promised(DomRealm dom, JsValue value)
    {
        PromiseCapability capability = Promises.NewPromiseCapability(dom.Realm);
        capability.Resolve(value);
        return new JsValue(capability.Promise);
    }
}

public static class FileImpl
{
    public static FileNative Construct(DomRealm dom, Union_BufferSource_or_Blob_or_USVString[] parts, string name, Dict_FilePropertyBag options)
        => new FileNative
        {
            Bytes = BlobImpl.Parts(parts, options.Endings), Type = BlobImpl.NormalizeType(options.Type), Name = name,
            LastModified = options.LastModified ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };

    internal static FileNative Make(DomRealm dom, byte[] bytes, string name, string type)
        => Host.Make(dom, new FileNative { Bytes = bytes, Name = name, Type = BlobImpl.NormalizeType(type ?? ""), LastModified = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }, InterfaceIds.File);

    public static string get_name(DomRealm dom, FileNative self) => self.Name;
    public static long get_lastModified(DomRealm dom, FileNative self) => self.LastModified;
}

/// <summary>A <c>FileReader</c> (File API §6): one read at a time, its events fired as tasks.</summary>
public sealed class FileReaderNative : DomNative
{
    public ushort ReadyState;
    public object Result;
    public DomExceptionNative Error;
    public int Generation;
}

public static class FileReaderImpl
{
    public static FileReaderNative Construct(DomRealm dom) => new FileReaderNative();

    public static ushort get_readyState(DomRealm dom, FileReaderNative self) => self.ReadyState;

    public static Union_DOMString_or_ArrayBuffer_Nullable get_result(DomRealm dom, FileReaderNative self) => self.Result switch
    {
        string s => new Union_DOMString_or_ArrayBuffer_Nullable { Which = 0, V0 = s },
        ArrayBufferObject b => new Union_DOMString_or_ArrayBuffer_Nullable { Which = 1, V1 = b },
        _ => new Union_DOMString_or_ArrayBuffer_Nullable { Which = -1 },
    };

    public static DomExceptionNative get_error(DomRealm dom, FileReaderNative self) => self.Error;

    private static void Fire(DomRealm dom, FileReaderNative self, string type, long loaded, long total)
    {
        ProgressEventNative e = EventImpl.Make(dom, new ProgressEventNative(), InterfaceIds.ProgressEvent, type);
        (e.LengthComputable, e.Loaded, e.Total) = (true, loaded, total);
        EventTargetImpl.Dispatch(dom, self.Wrapper, e);
    }

    /// <summary>"Read operation" (§6.4): LOADING at once, then as tasks <c>loadstart</c>, <c>progress</c>, the result, <c>load</c> and <c>loadend</c>.</summary>
    private static void Read(DomRealm dom, FileReaderNative self, BlobNative blob, Func<byte[], object> result)
    {
        if (self.ReadyState == 1)
            throw DomError.InvalidState(dom, "The object is already busy reading Blobs.");
        (self.ReadyState, self.Result, self.Error) = (1, null, null);
        int generation = ++self.Generation;
        byte[] bytes = blob.Bytes;
        dom.Host?.QueueTask(() =>
        {
            if (self.Generation != generation)
                return;
            Fire(dom, self, "loadstart", 0, bytes.Length);
            dom.Host?.QueueTask(() =>
            {
                if (self.Generation != generation)
                    return;
                Fire(dom, self, "progress", bytes.Length, bytes.Length);
                (self.ReadyState, self.Result) = (2, result(bytes));
                Fire(dom, self, "load", bytes.Length, bytes.Length);
                if (self.ReadyState != 1)
                    Fire(dom, self, "loadend", bytes.Length, bytes.Length);
            });
        });
    }

    public static void readAsArrayBuffer(DomRealm dom, FileReaderNative self, BlobNative blob) => Read(dom, self, blob, bytes => ArrayBufferObject.Create(dom.Realm, bytes.AsSpan()));
    public static void readAsBinaryString(DomRealm dom, FileReaderNative self, BlobNative blob) => Read(dom, self, blob, bytes => string.Create(bytes.Length, bytes, static (span, b) => { for (int i = 0; i < b.Length; i++) span[i] = (char)b[i]; }));

    /// <summary>readAsText (§6.5.3): decoded by the label given, else the blob's type's charset, else UTF-8; a BOM wins over both.</summary>
    public static void readAsText(DomRealm dom, FileReaderNative self, BlobNative blob, string label)
        => Read(dom, self, blob, bytes => TextDecoderImpl.DecodeAll(bytes, TextEncodings.Find(label) ?? TextEncodings.Find(Charset(blob.Type)) ?? TextEncodings.Utf8));

    private static string Charset(string type)
    {
        int at = type.IndexOf("charset=", StringComparison.OrdinalIgnoreCase);
        return at < 0 ? null : type[(at + 8)..].Split(';')[0].Trim().Trim('"');
    }

    public static void readAsDataURL(DomRealm dom, FileReaderNative self, BlobNative blob)
        => Read(dom, self, blob, bytes => "data:" + (blob.Type.Length > 0 ? blob.Type : "application/octet-stream") + ";base64," + Convert.ToBase64String(bytes));

    /// <summary>abort (§6.5.5): the read in progress dropped, then <c>abort</c> and <c>loadend</c>.</summary>
    public static void abort(DomRealm dom, FileReaderNative self)
    {
        if (self.ReadyState is 0 or 2)
        {
            self.Result = null;
            return;
        }
        (self.ReadyState, self.Result) = (2, null);
        self.Generation++;
        Fire(dom, self, "abort", 0, 0);
        if (self.ReadyState != 1)
            Fire(dom, self, "loadend", 0, 0);
    }
}

/// <summary>
/// The blob URL store (File API §8.3): <c>blob:</c> URLs that <c>URL.createObjectURL</c> made, each to the bytes and type
/// of its blob, until revoked; one store for the process, as browsers keep one per user agent.
/// </summary>
/// <remarks>
/// An entry holds the blob's bytes, not its object, so it keeps no realm alive. Entries are not removed when the document
/// that made them unloads (§8.3.3's environment cleanup, Tech-Debt W43).
/// </remarks>
public static class BlobUrls
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (byte[] Bytes, string Type)> Entries = new(StringComparer.Ordinal);

    /// <summary>"Add an entry to the blob URL store" (§8.3.1): <c>blob:ORIGIN/UUID</c>, an opaque origin serialized as <c>null</c>.</summary>
    public static string Add(BlobNative blob, string origin)
    {
        string url = $"blob:{origin}/{Guid.NewGuid():D}";
        Entries[url] = (blob.Bytes, blob.Type);
        return url;
    }

    public static void Revoke(string url) => Entries.TryRemove(Key(url), out _);

    /// <summary>"Resolve a blob URL" and its fetch (§8.3.2, Fetch's scheme fetch): a 200 with the blob's type and size; null for no entry.</summary>
    public static FetchResponse Fetch(Uri url)
    {
        if (!Entries.TryGetValue(Key(url.OriginalString), out var entry))
            return null;
        return new FetchResponse(url, 200, "OK",
            [new KeyValuePair<string, string>("Content-Type", entry.Type), new KeyValuePair<string, string>("Content-Length", entry.Bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))],
            entry.Bytes);
    }

    private static string Key(string url)
    {
        int hash = url.IndexOf('#');
        return hash < 0 ? url : url[..hash];
    }
}
