using System.Runtime.CompilerServices;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.Web.Url;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// A storage area (HTML §12.2.1, a storage bottle's map): an origin's <c>localStorage</c> for the browser's life, or a
/// top-level traversable's <c>sessionStorage</c>; the <see cref="StorageNative"/>s of every realm that uses it.
/// </summary>
/// <remarks>Thread-safe: realms on other threads (other pages) share it. In memory only (Tech-Debt N3).</remarks>
public sealed class StorageArea
{
    /// <summary>The quota, in UTF-16 code units of keys and values, as the engines that count so (HTML §12.2.1's suggested 5 MiB).</summary>
    public const long QuotaUnits = 5 * 1024 * 1024;

    internal readonly Lock Gate = new Lock();
    internal readonly OrderedDictionary<string, string> Items = new OrderedDictionary<string, string>(StringComparer.Ordinal);
    internal long Units;
}

/// <summary>The browser's storage areas: <c>localStorage</c> by origin, <c>sessionStorage</c> by top-level traversable and origin.</summary>
public static class StorageAreas
{
    private static readonly Dictionary<(object Partition, string Origin), StorageArea> Local = new Dictionary<(object, string), StorageArea>();
    private static readonly ConditionalWeakTable<object, Dictionary<string, StorageArea>> Session = new ConditionalWeakTable<object, Dictionary<string, StorageArea>>();
    private static readonly List<WeakReference<DomRealm>> Windows = new List<WeakReference<DomRealm>>();

    /// <summary>A window's realm, which storage events reach whether or not it has used its storage yet.</summary>
    internal static void Register(DomRealm dom)
    {
        lock (Windows)
        {
            Windows.RemoveAll(w => !w.TryGetTarget(out _));
            Windows.Add(new WeakReference<DomRealm>(dom));
        }
    }

    internal static DomRealm[] LiveWindows()
    {
        lock (Windows)
            return [.. Windows.Select(w => w.TryGetTarget(out DomRealm d) ? d : null).Where(d => d != null)];
    }

    internal static StorageArea LocalOf(object partition, string origin)
    {
        lock (Local)
            return Local.TryGetValue((partition, origin), out StorageArea area) ? area : Local[(partition, origin)] = new StorageArea();
    }

    internal static StorageArea SessionOf(object traversable, string origin)
    {
        Dictionary<string, StorageArea> areas = Session.GetValue(traversable, static _ => new Dictionary<string, StorageArea>(StringComparer.Ordinal));
        lock (areas)
            return areas.TryGetValue(origin, out StorageArea area) ? area : areas[origin] = new StorageArea();
    }

    /// <summary>Forgets every origin's <c>localStorage</c> (the settings' "clear browsing data", tests).</summary>
    public static void ClearLocal()
    {
        lock (Local)
            Local.Clear();
    }
}

/// <summary>A <c>Storage</c> object (HTML §12.2.2): a realm's view of a storage area, its items as named properties.</summary>
public sealed class StorageNative(DomRealm dom, StorageArea area, bool local) : LegacyNative
{
    public readonly DomRealm Dom = dom;
    public readonly StorageArea Area = area;
    public readonly bool IsLocal = local;

    public override bool HasNamedProperties => true;
    public override bool HasNamedSetter => true;
    public override bool HasNamedDeleter => true;

    public override bool IsSupportedName(string name)
    {
        lock (Area.Gate)
            return Area.Items.ContainsKey(name);
    }

    public override bool TryGetNamed(string name, out JsValue value)
    {
        string item = StorageImpl.getItem(Dom, this, name);
        value = item == null ? default : new JsValue(item);
        return item != null;
    }

    public override void SetNamed(string name, JsValue value) => StorageImpl.setItem(Dom, this, name, Idl.ToDomString(value));

    public override bool DeleteNamed(string name)
    {
        StorageImpl.removeItem(Dom, this, name);
        return true;
    }

    public override IEnumerable<string> SupportedNames()
    {
        lock (Area.Gate)
            return [.. Area.Items.Keys];
    }
}

public static class StorageImpl
{
    public static uint get_length(DomRealm dom, StorageNative self)
    {
        lock (self.Area.Gate)
            return (uint)self.Area.Items.Count;
    }

    public static string key(DomRealm dom, StorageNative self, uint index)
    {
        lock (self.Area.Gate)
            return index < self.Area.Items.Count ? self.Area.Items.GetAt((int)index).Key : null;
    }

    public static string getItem(DomRealm dom, StorageNative self, string key)
    {
        lock (self.Area.Gate)
            return self.Area.Items.TryGetValue(key, out string value) ? value : null;
    }

    /// <summary>setItem (§12.2.2): past the quota a <c>QuotaExceededError</c> and nothing stored; a change broadcast.</summary>
    public static void setItem(DomRealm dom, StorageNative self, string key, string value)
    {
        string old;
        lock (self.Area.Gate)
        {
            self.Area.Items.TryGetValue(key, out old);
            if (old == value)
                return;
            long units = self.Area.Units + value.Length - (old?.Length ?? -key.Length);
            if (units > StorageArea.QuotaUnits)
                throw DomError.Make(dom, "QuotaExceededError", "Setting the value of '" + key + "' exceeded the quota.");
            self.Area.Items[key] = value;
            self.Area.Units = units;
        }
        Broadcast(dom, self, key, old, value);
    }

    public static void removeItem(DomRealm dom, StorageNative self, string key)
    {
        string old;
        lock (self.Area.Gate)
        {
            if (!self.Area.Items.Remove(key, out old))
                return;
            self.Area.Units -= key.Length + old.Length;
        }
        Broadcast(dom, self, key, old, null);
    }

    public static void clear(DomRealm dom, StorageNative self)
    {
        lock (self.Area.Gate)
        {
            if (self.Area.Items.Count == 0)
                return;
            self.Area.Items.Clear();
            self.Area.Units = 0;
        }
        Broadcast(dom, self, null, null, null);
    }

    /// <summary>"Broadcast" (§12.2.1): a <c>storage</c> event, as a task, at each other window whose storage is the area, its view made there if need be.</summary>
    private static void Broadcast(DomRealm dom, StorageNative self, string key, string oldValue, string newValue)
    {
        string url = dom.Host?.Url?.AbsoluteUri ?? "";
        foreach (DomRealm target in StorageAreas.LiveWindows())
        {
            if (target == dom || AreaOf(target, self.IsLocal) != self.Area)
                continue;
            target.Host?.QueueTask(() =>
            {
                StorageNative view = self.IsLocal ? WindowLocalStorageImpl.get_localStorage(target, null) : WindowSessionStorageImpl.get_sessionStorage(target, null);
                StorageEventNative e = EventImpl.Make(target, new StorageEventNative(), InterfaceIds.StorageEvent, "storage");
                (e.Key, e.OldValue, e.NewValue, e.Url, e.StorageArea) = (key, oldValue, newValue, url, view);
                EventTargetImpl.Dispatch(target, target.Global, e);
            });
        }
    }

    private static StorageArea AreaOf(DomRealm dom, bool local)
        => OriginOf(dom) is not { } origin ? null : local ? StorageAreas.LocalOf(dom.Host?.StoragePartition, origin) : StorageAreas.SessionOf(dom.Host?.Navigable ?? (object)dom, origin);

    /// <summary>The origin a realm's storage is keyed by; null for an opaque one, whose storage is refused (§12.2.3).</summary>
    internal static string OriginOf(DomRealm dom)
    {
        Uri url = dom.Host?.Url ?? dom.WindowUrl;
        if (url == null)
            return null;
        // File URLs' origin is opaque by the URL Standard; like the engines, file pages share one storage here.
        if (url.Scheme == "file")
            return "file://";
        string origin = WebUrl.Parse(url.AbsoluteUri)?.Origin;
        return origin is null or "null" ? null : origin;
    }

    internal static StorageNative Make(DomRealm dom, bool local)
    {
        StorageArea area = AreaOf(dom, local) ?? throw DomError.Security(dom, $"Failed to read the '{(local ? "localStorage" : "sessionStorage")}' property from 'Window': Access is denied for this document.");
        return Host.Make(dom, new StorageNative(dom, area, local), InterfaceIds.Storage);
    }
}

public static class WindowLocalStorageImpl
{
    public static StorageNative get_localStorage(DomRealm dom, JsObject self) => dom.LocalStorage ??= StorageImpl.Make(dom, local: true);
}

public static class WindowSessionStorageImpl
{
    public static StorageNative get_sessionStorage(DomRealm dom, JsObject self) => dom.SessionStorage ??= StorageImpl.Make(dom, local: false);
}

/// <summary>A <c>StorageEvent</c> (HTML §12.2.4).</summary>
public sealed class StorageEventNative : EventNative
{
    public string Key, OldValue, NewValue, Url = "";
    public StorageNative StorageArea;
}

public static class StorageEventImpl
{
    public static StorageEventNative Construct(DomRealm dom, string type, Dict_StorageEventInit init)
    {
        StorageEventNative e = EventImpl.Init(new StorageEventNative(), type, init);
        (e.Key, e.OldValue, e.NewValue, e.Url, e.StorageArea) = (init.Key, init.OldValue, init.NewValue, init.Url, init.StorageArea);
        return e;
    }

    public static string get_key(DomRealm dom, StorageEventNative self) => self.Key;
    public static string get_oldValue(DomRealm dom, StorageEventNative self) => self.OldValue;
    public static string get_newValue(DomRealm dom, StorageEventNative self) => self.NewValue;
    public static string get_url(DomRealm dom, StorageEventNative self) => self.Url;
    public static StorageNative get_storageArea(DomRealm dom, StorageEventNative self) => self.StorageArea;

    public static void initStorageEvent(DomRealm dom, StorageEventNative self, string type, bool bubbles, bool cancelable, string key, string oldValue, string newValue, string url, StorageNative storageArea)
    {
        if (self.Dispatching)
            return;
        self.Init(type, bubbles, cancelable);
        (self.Key, self.OldValue, self.NewValue, self.Url, self.StorageArea) = (key, oldValue, newValue, url, storageArea);
    }
}

public static partial class DocumentImpl
{
    /// <summary>
    /// <c>document.cookie</c> (HTML §3.1.5): the cookies the jar would send to the document's URL that are not
    /// <c>HttpOnly</c>; empty for a cookie-averse document (no browsing context, not HTTP(S)) or a page with no fetcher.
    /// </summary>
    public static string get_cookie(DomRealm dom, Document self)
        => CookieUrl(dom, self) is { } url && dom.Host?.Fetcher is { } fetcher ? fetcher.ScriptCookies(url) ?? "" : "";

    public static void set_cookie(DomRealm dom, Document self, string value)
    {
        if (CookieUrl(dom, self) is { } url)
            dom.Host?.Fetcher?.StoreScriptCookie(url, value);
    }

    private static Uri CookieUrl(DomRealm dom, Document document)
    {
        DocumentState state = dom.StateOf(document);
        return state.HasBrowsingContext && state.Url.Scheme is "http" or "https" ? state.Url : null;
    }
}
