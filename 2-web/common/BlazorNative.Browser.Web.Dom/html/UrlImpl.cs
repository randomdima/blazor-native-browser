using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.Web.Url;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>A <c>URL</c> object (URL Standard §6.1): its URL record, and the query object that follows it.</summary>
public sealed class UrlNative : DomNative
{
    public WebUrl Url;
    public UrlSearchParamsNative Query;
}

/// <summary>A <c>URLSearchParams</c> (§6.2): a list of name-value pairs, and the URL object it writes its query back to.</summary>
public sealed class UrlSearchParamsNative : DomNative
{
    public List<KeyValuePair<string, string>> List = new List<KeyValuePair<string, string>>();
    public UrlNative Owner;

    /// <summary>The update steps (§6.2): the owner's query from the list, null when it is empty.</summary>
    public void Update()
    {
        if (Owner == null)
            return;
        string query = UrlEncoded.Serialize(List);
        Owner.Url.Query = query.Length == 0 ? null : query;
    }
}

public static class URLImpl
{
    private static WebUrl ParseWithBase(string url, string baseUrl) => baseUrl == null ? WebUrl.Parse(url) : WebUrl.Parse(url, baseUrl);

    public static UrlNative Construct(DomRealm dom, string url, string baseUrl)
    {
        if (baseUrl != null && WebUrl.Parse(baseUrl) == null)
            throw JsException.TypeError($"Failed to construct 'URL': Invalid base URL '{baseUrl}'.");
        WebUrl parsed = ParseWithBase(url, baseUrl) ?? throw JsException.TypeError($"Failed to construct 'URL': Invalid URL '{url}'.");
        var native = new UrlNative { Url = parsed };
        native.Query = Host.Make(dom, new UrlSearchParamsNative { List = parsed.Query == null ? [] : UrlEncoded.Parse(parsed.Query), Owner = native }, InterfaceIds.URLSearchParams);
        return native;
    }

    public static UrlNative static_parse(DomRealm dom, string url, string baseUrl)
    {
        WebUrl parsed = ParseWithBase(url, baseUrl);
        if (parsed == null)
            return null;
        UrlNative native = Host.Make(dom, new UrlNative { Url = parsed }, InterfaceIds.URL);
        native.Query = Host.Make(dom, new UrlSearchParamsNative { List = parsed.Query == null ? [] : UrlEncoded.Parse(parsed.Query), Owner = native }, InterfaceIds.URLSearchParams);
        return native;
    }

    public static bool static_canParse(DomRealm dom, string url, string baseUrl) => ParseWithBase(url, baseUrl) != null;

    public static string get_href(DomRealm dom, UrlNative self) => self.Url.Href;

    public static void set_href(DomRealm dom, UrlNative self, string value)
    {
        self.Url = WebUrl.Parse(value) ?? throw JsException.TypeError($"Failed to set the 'href' property on 'URL': Invalid URL '{value}'.");
        self.Query.List = self.Url.Query == null ? [] : UrlEncoded.Parse(self.Url.Query);
    }

    public static string toJSON(DomRealm dom, UrlNative self) => self.Url.Href;
    public static string get_origin(DomRealm dom, UrlNative self) => self.Url.Origin;
    public static string get_protocol(DomRealm dom, UrlNative self) => self.Url.Protocol;
    public static void set_protocol(DomRealm dom, UrlNative self, string value) => self.Url.Protocol = value;
    public static string get_username(DomRealm dom, UrlNative self) => self.Url.Username;
    public static void set_username(DomRealm dom, UrlNative self, string value) => self.Url.SetUsername(value);
    public static string get_password(DomRealm dom, UrlNative self) => self.Url.Password;
    public static void set_password(DomRealm dom, UrlNative self, string value) => self.Url.SetPassword(value);
    public static string get_host(DomRealm dom, UrlNative self) => self.Url.HostAndPort;
    public static void set_host(DomRealm dom, UrlNative self, string value) => self.Url.HostAndPort = value;
    public static string get_hostname(DomRealm dom, UrlNative self) => self.Url.Hostname;
    public static void set_hostname(DomRealm dom, UrlNative self, string value) => self.Url.Hostname = value;
    public static string get_port(DomRealm dom, UrlNative self) => self.Url.PortString;
    public static void set_port(DomRealm dom, UrlNative self, string value) => self.Url.PortString = value;
    public static string get_pathname(DomRealm dom, UrlNative self) => self.Url.Pathname;
    public static void set_pathname(DomRealm dom, UrlNative self, string value) => self.Url.Pathname = value;
    public static string get_search(DomRealm dom, UrlNative self) => self.Url.Search;

    public static void set_search(DomRealm dom, UrlNative self, string value)
    {
        self.Url.Search = value;
        self.Query.List = self.Url.Query == null ? [] : UrlEncoded.Parse(self.Url.Query);
    }

    public static UrlSearchParamsNative get_searchParams(DomRealm dom, UrlNative self) => self.Query;
    public static string get_hash(DomRealm dom, UrlNative self) => self.Url.Hash;
    public static void set_hash(DomRealm dom, UrlNative self, string value) => self.Url.Hash = value;
}

public static class URLSearchParamsImpl
{
    public static UrlSearchParamsNative Construct(DomRealm dom, Union_SequenceSequenceUSVString_or_RecordUSVStringUSVString_or_USVString init)
    {
        var native = new UrlSearchParamsNative();
        switch (init.Which)
        {
            case 0:
                foreach (string[] pair in init.V0)
                {
                    if (pair.Length != 2)
                        throw JsException.TypeError("Failed to construct 'URLSearchParams': a sequence's element does not contain exactly two elements.");
                    native.List.Add(new KeyValuePair<string, string>(pair[0], pair[1]));
                }
                break;
            case 1:
                native.List.AddRange(init.V1);
                break;
            case 2:
                string s = init.V2;
                native.List = UrlEncoded.Parse(s.StartsWith('?') ? s[1..] : s);
                break;
        }
        return native;
    }

    public static uint get_size(DomRealm dom, UrlSearchParamsNative self) => (uint)self.List.Count;

    public static void append(DomRealm dom, UrlSearchParamsNative self, string name, string value)
    {
        self.List.Add(new KeyValuePair<string, string>(name, value));
        self.Update();
    }

    public static void delete(DomRealm dom, UrlSearchParamsNative self, string name, string value)
    {
        self.List.RemoveAll(p => p.Key == name && (value == null || p.Value == value));
        self.Update();
    }

    public static string get(DomRealm dom, UrlSearchParamsNative self, string name) => self.List.FirstOrDefault(p => p.Key == name) is { Key: not null } p ? p.Value : null;
    public static string[] getAll(DomRealm dom, UrlSearchParamsNative self, string name) => [.. self.List.Where(p => p.Key == name).Select(p => p.Value)];
    public static bool has(DomRealm dom, UrlSearchParamsNative self, string name, string value) => self.List.Any(p => p.Key == name && (value == null || p.Value == value));

    public static void set(DomRealm dom, UrlSearchParamsNative self, string name, string value)
    {
        int first = self.List.FindIndex(p => p.Key == name);
        if (first < 0)
            self.List.Add(new KeyValuePair<string, string>(name, value));
        else
        {
            self.List[first] = new KeyValuePair<string, string>(name, value);
            for (int i = self.List.Count - 1; i > first; i--)
            {
                if (self.List[i].Key == name)
                    self.List.RemoveAt(i);
            }
        }
        self.Update();
    }

    /// <summary>sort (§6.2): a stable sort by the names' UTF-16 code units.</summary>
    public static void sort(DomRealm dom, UrlSearchParamsNative self)
    {
        self.List = [.. self.List.OrderBy(p => p.Key, StringComparer.Ordinal)];
        self.Update();
    }

    public static string toString(DomRealm dom, UrlSearchParamsNative self) => UrlEncoded.Serialize(self.List);

    public static IReadOnlyList<KeyValuePair<JsValue, JsValue>> Pairs(DomRealm dom, UrlSearchParamsNative self)
        => [.. self.List.Select(p => new KeyValuePair<JsValue, JsValue>(new JsValue((object)p.Key), new JsValue((object)p.Value)))];
}
