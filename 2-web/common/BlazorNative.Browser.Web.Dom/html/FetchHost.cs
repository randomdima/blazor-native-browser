using System.Text;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.Web.Url;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// A request the page's <c>fetch</c> or <c>XMLHttpRequest</c> makes (Fetch §2.2.5), as the browser's network layer takes it:
/// the modes are kept (request mode, credentials mode, cache mode, redirect mode) though CORS is not enforced (security
/// is deferred, Browser-Plan §1.1).
/// </summary>
public sealed record FetchRequest(Uri Url)
{
    public string Method { get; init; } = "GET";
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];
    public byte[] Body { get; init; }
    public string Mode { get; init; } = "cors";
    public string Credentials { get; init; } = "same-origin";
    public string Cache { get; init; } = "default";
    public string Redirect { get; init; } = "follow";

    /// <summary>The page that makes the request: its URL, the <c>Referer</c> and the initiator's origin; null for none.</summary>
    public Uri Client { get; init; }

    /// <summary>The Fetch standard's destination: "" for <c>fetch</c> and <c>XMLHttpRequest</c>.</summary>
    public string Destination { get; init; } = "";
}

/// <summary>A response from the network layer: status, the URL after redirects, headers, and the body read whole.</summary>
public sealed record FetchResponse(Uri Url, int Status, string StatusText, IReadOnlyList<KeyValuePair<string, string>> Headers, byte[] Body)
{
    public bool Redirected { get; init; }
}

/// <summary>What fetches for a page: the browser's network layer, or a test's files. Its failure is a network error.</summary>
public interface IFetcher
{
    Task<FetchResponse> FetchAsync(FetchRequest request, CancellationToken cancellation);
}

/// <summary>A <c>Headers</c> object (Fetch §5.1): a header list in order, its guard, combined and sorted when iterated.</summary>
public sealed class HeadersNative : DomNative
{
    public readonly List<KeyValuePair<string, string>> List = new List<KeyValuePair<string, string>>();

    /// <summary>none, request, request-no-cors, response or immutable.</summary>
    public string Guard = "none";

    public string Get(string name)
    {
        string[] values = [.. List.Where(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value)];
        return values.Length == 0 ? null : string.Join(", ", values);
    }

    public bool Has(string name) => List.Any(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase));
}

public static class HeadersImpl
{
    private static readonly char[] HttpWhitespace = [' ', '\t', '\n', '\r'];

    internal static bool IsToken(string s) => s.Length > 0 && s.All(c => c < 0x7F && c > 0x20 && !"\"(),/:;<=>?@[\\]{}".Contains(c));

    /// <summary>A header value (Fetch §2.2.2): no NUL, CR or LF, already normalized.</summary>
    private static bool IsValue(string s) => s.IndexOfAny(['\0', '\r', '\n']) < 0 && s.All(c => c <= 0xFF);

    /// <summary>The forbidden request-header names (Fetch §2.2.2), which a request's headers ignore.</summary>
    private static readonly HashSet<string> Forbidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "accept-charset", "accept-encoding", "access-control-request-headers", "access-control-request-method", "connection",
        "content-length", "cookie", "cookie2", "date", "dnt", "expect", "host", "keep-alive", "origin", "referer", "set-cookie",
        "te", "trailer", "transfer-encoding", "upgrade", "via",
    };

    internal static bool IsForbiddenRequestHeader(string name, string value)
        => Forbidden.Contains(name) || name.StartsWith("proxy-", StringComparison.OrdinalIgnoreCase) || name.StartsWith("sec-", StringComparison.OrdinalIgnoreCase)
            || name.ToLowerInvariant() is "x-http-method" or "x-http-method-override" or "x-method-override"
                && value.Split(',').Any(m => m.Trim().ToUpperInvariant() is "CONNECT" or "TRACE" or "TRACK");

    /// <summary>The headers object's validate steps (§5.1): a TypeError for a bad name or value; false when the guard ignores it.</summary>
    private static bool Validate(HeadersNative self, string name, string value)
    {
        if (!IsToken(name))
            throw JsException.TypeError($"'{name}' is not a valid HTTP header field name.");
        if (!IsValue(value))
            throw JsException.TypeError($"'{value}' is not a valid HTTP header field value.");
        if (self.Guard == "immutable")
            throw JsException.TypeError("Headers are immutable.");
        if (self.Guard is "request" && IsForbiddenRequestHeader(name, value))
            return false;
        if (self.Guard == "response" && name.Equals("set-cookie", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    public static void Append(HeadersNative self, string name, string value)
    {
        value = value.Trim(HttpWhitespace);
        if (Validate(self, name, value))
            self.List.Add(new KeyValuePair<string, string>(name, value));
    }

    /// <summary>"Fill" (§5.1) from a HeadersInit.</summary>
    internal static void Fill(HeadersNative self, Union_SequenceSequenceByteString_or_RecordByteStringByteString init)
    {
        // A missing init is default(union): Which 0 with no sequence.
        if (init.Which == 0 && init.V0 != null)
        {
            foreach (string[] pair in init.V0)
            {
                if (pair.Length != 2)
                    throw JsException.TypeError("A header's sequence must have exactly two items.");
                Append(self, pair[0], pair[1]);
            }
        }
        else if (init.Which == 1 && init.V1 != null)
        {
            foreach ((string k, string v) in init.V1)
                Append(self, k, v);
        }
    }

    public static HeadersNative Construct(DomRealm dom, Union_SequenceSequenceByteString_or_RecordByteStringByteString init)
    {
        var headers = new HeadersNative();
        Fill(headers, init);
        return headers;
    }

    internal static HeadersNative Make(DomRealm dom, string guard, IEnumerable<KeyValuePair<string, string>> list = null)
    {
        HeadersNative headers = Host.Make(dom, new HeadersNative(), InterfaceIds.Headers);
        if (list != null)
            headers.List.AddRange(list);
        headers.Guard = guard;
        return headers;
    }

    public static void append(DomRealm dom, HeadersNative self, string name, string value) => Append(self, name, value);

    public static void delete(DomRealm dom, HeadersNative self, string name)
    {
        if (!Validate(self, name, ""))
            return;
        self.List.RemoveAll(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase));
    }

    public static string get(DomRealm dom, HeadersNative self, string name)
    {
        if (!IsToken(name))
            throw JsException.TypeError($"'{name}' is not a valid HTTP header field name.");
        return self.Get(name);
    }

    public static string[] getSetCookie(DomRealm dom, HeadersNative self)
        => [.. self.List.Where(h => h.Key.Equals("set-cookie", StringComparison.OrdinalIgnoreCase)).Select(h => h.Value)];

    public static bool has(DomRealm dom, HeadersNative self, string name)
    {
        if (!IsToken(name))
            throw JsException.TypeError($"'{name}' is not a valid HTTP header field name.");
        return self.Has(name);
    }

    public static void set(DomRealm dom, HeadersNative self, string name, string value)
    {
        value = value.Trim(HttpWhitespace);
        if (!Validate(self, name, value))
            return;
        int first = self.List.FindIndex(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase));
        if (first < 0)
        {
            self.List.Add(new KeyValuePair<string, string>(name, value));
            return;
        }
        self.List[first] = new KeyValuePair<string, string>(self.List[first].Key, value);
        for (int i = self.List.Count - 1; i > first; i--)
        {
            if (string.Equals(self.List[i].Key, name, StringComparison.OrdinalIgnoreCase))
                self.List.RemoveAt(i);
        }
    }

    /// <summary>"Sort and combine" (§2.2.2): names lowercased and sorted, values combined, <c>set-cookie</c> kept apart.</summary>
    public static IReadOnlyList<KeyValuePair<JsValue, JsValue>> Pairs(DomRealm dom, HeadersNative self)
    {
        var output = new List<KeyValuePair<JsValue, JsValue>>();
        foreach (string name in self.List.Select(h => h.Key.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal))
        {
            if (name == "set-cookie")
            {
                foreach (string v in getSetCookie(dom, self))
                    output.Add(new KeyValuePair<JsValue, JsValue>(new JsValue((object)name), new JsValue((object)v)));
            }
            else
                output.Add(new KeyValuePair<JsValue, JsValue>(new JsValue((object)name), new JsValue((object)self.Get(name))));
        }
        return output;
    }
}

/// <summary>What a Request and a Response share (Fetch §5.3, the Body mixin): the body, read once, and its headers.</summary>
public abstract class BodyNative : DomNative
{
    /// <summary>The body's bytes; null for none.</summary>
    public byte[] Body;
    public bool Used;
    public HeadersNative Headers;
}

public static class BodyImpl
{
    public static bool get_bodyUsed(DomRealm dom, BodyNative self) => self.Used;

    /// <summary>"Consume body" (§5.3): rejected once used, else the bytes taken.</summary>
    private static JsValue Consume(DomRealm dom, BodyNative self, Func<byte[], JsValue> convert)
    {
        PromiseCapability capability = Promises.NewPromiseCapability(dom.Realm);
        if (self.Used)
        {
            capability.Reject(JsException.TypeError("The body has already been read.").GetValue(dom.Realm));
            return new JsValue(capability.Promise);
        }
        if (self.Body != null)
            self.Used = true;
        try
        {
            capability.Resolve(convert(self.Body ?? []));
        }
        catch (JsException e)
        {
            capability.Reject(e.GetValue(dom.Realm));
        }
        return new JsValue(capability.Promise);
    }

    public static JsValue text(DomRealm dom, BodyNative self) => Consume(dom, self, bytes => new JsValue((object)Decode(bytes)));

    public static JsValue json(DomRealm dom, BodyNative self) => Consume(dom, self, bytes =>
    {
        var json = (JsObject)dom.Global.Get("JSON").O;
        return ((JsFunction)json.Get("parse").O).Call1(new JsValue(json), new JsValue((object)Decode(bytes)));
    });

    /// <summary>formData (§5.3): a urlencoded body's entries; multipart bodies are parsed for their string parts (files wait for Blob, WP4b).</summary>
    public static JsValue formData(DomRealm dom, BodyNative self) => Consume(dom, self, bytes =>
    {
        string type = self.Headers?.Get("content-type") ?? "";
        FormDataNative data = Host.Make(dom, new FormDataNative(), InterfaceIds.FormData);
        if (type.StartsWith(FormSubmission.UrlEncoded, StringComparison.OrdinalIgnoreCase))
            data.Entries.AddRange(UrlEncoded.Parse(Decode(bytes)).Select(p => new FormEntry(p.Key, p.Value)));
        else if (type.StartsWith(FormSubmission.Multipart, StringComparison.OrdinalIgnoreCase) && Boundary(type) is { } boundary)
            data.Entries.AddRange(FormDataImpl.ParseMultipart(Encoding.UTF8.GetString(bytes), boundary));
        else
            throw JsException.TypeError("The body is not form data.");
        return new JsValue(data.Wrapper);
    });

    private static string Boundary(string type)
    {
        int at = type.IndexOf("boundary=", StringComparison.OrdinalIgnoreCase);
        return at < 0 ? null : type[(at + 9)..].Split(';')[0].Trim().Trim('"');
    }

    /// <summary>"UTF-8 decode" (Encoding §6): a BOM dropped, invalid bytes as U+FFFD.</summary>
    internal static string Decode(byte[] bytes) => bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? PercentEncoding.Utf8DecodeWithoutBom(bytes.AsSpan(3)) : PercentEncoding.Utf8DecodeWithoutBom(bytes);

    /// <summary>"Extract" a body (§5.2) from what WP4a can take: a string, URLSearchParams or FormData; its bytes and type.</summary>
    internal static (byte[] Body, string Type) Extract(DomRealm dom, JsValue init)
    {
        if (init.IsNullish)
            return (null, null);
        if (init.O is PlatformObject { Native: UrlSearchParamsNative search })
            return (Encoding.UTF8.GetBytes(UrlEncoded.Serialize(search.List)), FormSubmission.UrlEncoded + ";charset=UTF-8");
        if (init.O is PlatformObject { Native: FormDataNative form })
        {
            (byte[] content, string type) = FormSubmission.Encode(form.Entries, FormSubmission.Multipart);
            return (content, type);
        }
        if (init.O is PlatformObject p)
            throw JsException.TypeError($"A {p.Info.Name} body waits for binary bodies (Browser-Plan WP4b).");
        return (Encoding.UTF8.GetBytes(Conversions.ToString(init)), "text/plain;charset=UTF-8");
    }
}

/// <summary>A <c>FormData</c> (XHR §5): an entry list of strings (files wait for Blob, WP4b).</summary>
public sealed class FormDataNative : DomNative
{
    public readonly List<FormEntry> Entries = new List<FormEntry>();
}

public static class FormDataImpl
{
    public static FormDataNative Construct(DomRealm dom, Element form, Element submitter)
    {
        var data = new FormDataNative();
        if (form != null)
        {
            if (submitter != null && (!FormSubmission.IsSubmitButton(submitter) || Forms.Owner(submitter) != form))
                throw submitter is { } s && !FormSubmission.IsSubmitButton(s) ? JsException.TypeError("The submitter is not a submit button.") : DomError.NotFound(dom, "The submitter is not owned by the form.");
            data.Entries.AddRange(FormSubmission.Entries(form, submitter ?? form));
        }
        return data;
    }

    public static void append(DomRealm dom, FormDataNative self, string name, string value) => self.Entries.Add(new FormEntry(name, value));
    public static void delete(DomRealm dom, FormDataNative self, string name) => self.Entries.RemoveAll(e => e.Name == name);
    public static string get(DomRealm dom, FormDataNative self, string name) => self.Entries.FirstOrDefault(e => e.Name == name)?.Value;
    public static string[] getAll(DomRealm dom, FormDataNative self, string name) => [.. self.Entries.Where(e => e.Name == name).Select(e => e.Value)];
    public static bool has(DomRealm dom, FormDataNative self, string name) => self.Entries.Any(e => e.Name == name);

    public static void set(DomRealm dom, FormDataNative self, string name, string value)
    {
        int first = self.Entries.FindIndex(e => e.Name == name);
        if (first < 0)
        {
            self.Entries.Add(new FormEntry(name, value));
            return;
        }
        self.Entries[first] = new FormEntry(name, value);
        for (int i = self.Entries.Count - 1; i > first; i--)
        {
            if (self.Entries[i].Name == name)
                self.Entries.RemoveAt(i);
        }
    }

    public static IReadOnlyList<KeyValuePair<JsValue, JsValue>> Pairs(DomRealm dom, FormDataNative self)
        => [.. self.Entries.Select(e => new KeyValuePair<JsValue, JsValue>(new JsValue((object)e.Name), new JsValue((object)e.Value)))];

    /// <summary>A multipart/form-data body's parts (RFC 7578) as entries; a file part keeps its text for now.</summary>
    internal static List<FormEntry> ParseMultipart(string body, string boundary)
    {
        var entries = new List<FormEntry>();
        string delimiter = "--" + boundary;
        foreach (string part in body.Split(delimiter).Skip(1))
        {
            if (part.StartsWith("--", StringComparison.Ordinal))
                break;
            int split = part.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (split < 0)
                throw JsException.TypeError("A multipart part has no headers.");
            string headers = part[..split], content = part[(split + 4)..];
            if (content.EndsWith("\r\n", StringComparison.Ordinal))
                content = content[..^2];
            int name = headers.IndexOf("name=\"", StringComparison.OrdinalIgnoreCase);
            if (name < 0)
                throw JsException.TypeError("A multipart part has no name.");
            int end = headers.IndexOf('"', name + 6);
            entries.Add(new FormEntry(headers[(name + 6)..end].Replace("%22", "\"").Replace("%0D", "\r").Replace("%0A", "\n"), content));
        }
        return entries;
    }
}
