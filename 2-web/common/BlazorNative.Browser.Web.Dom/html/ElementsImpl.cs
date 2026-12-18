using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.Web.Url;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// The URL decomposition attributes of links (HTML §4.6.4, HTMLHyperlinkElementUtils): <c>href</c> parsed against the base
/// URL by the URL Standard's parser; setting a part runs the URL API's setter on a copy and writes <c>href</c> back.
/// </summary>
public static class HTMLHyperlinkElementUtilsImpl
{
    internal static WebUrl WebUrlOf(DomRealm dom, Element e)
        => e.GetAttribute(KnownAtoms.Href) is { } href ? WebUrl.Parse(href, dom.BaseWebUrl(e.Document)) : null;

    internal static Uri Url(DomRealm dom, Element e) => WebUrlOf(dom, e)?.ToUri();

    public static string get_href(DomRealm dom, Element self) => WebUrlOf(dom, self)?.Href ?? self.GetAttribute(KnownAtoms.Href) ?? "";
    public static void set_href(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, KnownAtoms.Href, value);
}

public static class HyperlinkElementUtilsImpl
{
    private static string Part(DomRealm dom, Element e, Func<WebUrl, string> part) => HTMLHyperlinkElementUtilsImpl.WebUrlOf(dom, e) is { } url ? part(url) : "";

    private static void Change(DomRealm dom, Element e, Action<WebUrl> change, Func<WebUrl, bool> applies = null)
    {
        if (HTMLHyperlinkElementUtilsImpl.WebUrlOf(dom, e) is not { } url || applies != null && !applies(url))
            return;
        change(url);
        Mutations.SetAttribute(e, KnownAtoms.Href, url.Href);
    }

    public static string get_origin(DomRealm dom, Element self) => Part(dom, self, u => u.Origin) is { Length: > 0 } o ? o : "";
    public static string get_protocol(DomRealm dom, Element self) => Part(dom, self, u => u.Protocol) is { Length: > 0 } p ? p : ":";
    public static void set_protocol(DomRealm dom, Element self, string value) => Change(dom, self, u => u.Protocol = value);
    public static string get_username(DomRealm dom, Element self) => Part(dom, self, u => u.Username);
    public static void set_username(DomRealm dom, Element self, string value) => Change(dom, self, u => u.SetUsername(value));
    public static string get_password(DomRealm dom, Element self) => Part(dom, self, u => u.Password);
    public static void set_password(DomRealm dom, Element self, string value) => Change(dom, self, u => u.SetPassword(value));
    public static string get_host(DomRealm dom, Element self) => Part(dom, self, u => u.HostAndPort);
    public static void set_host(DomRealm dom, Element self, string value) => Change(dom, self, u => u.HostAndPort = value, u => !u.HasOpaquePath);
    public static string get_hostname(DomRealm dom, Element self) => Part(dom, self, u => u.Hostname);
    public static void set_hostname(DomRealm dom, Element self, string value) => Change(dom, self, u => u.Hostname = value, u => !u.HasOpaquePath);
    public static string get_port(DomRealm dom, Element self) => Part(dom, self, u => u.PortString);
    public static void set_port(DomRealm dom, Element self, string value) => Change(dom, self, u => u.PortString = value);
    public static string get_pathname(DomRealm dom, Element self) => Part(dom, self, u => u.Pathname);
    public static void set_pathname(DomRealm dom, Element self, string value) => Change(dom, self, u => u.Pathname = value, u => !u.HasOpaquePath);
    public static string get_search(DomRealm dom, Element self) => Part(dom, self, u => u.Search);
    public static void set_search(DomRealm dom, Element self, string value) => Change(dom, self, u => u.Search = value);
    public static string get_hash(DomRealm dom, Element self) => Part(dom, self, u => u.Hash);
    public static void set_hash(DomRealm dom, Element self, string value) => Change(dom, self, u => u.Hash = value);
}

public static class HTMLAnchorElementImpl
{
    public static string get_text(DomRealm dom, Element self) => Tree.DescendantText(self);
    public static void set_text(DomRealm dom, Element self, string value) => NodeImpl.set_textContent(dom, self, value);
}

public static class HTMLTitleElementImpl
{
    public static string get_text(DomRealm dom, Element self) => Tree.DescendantText(self);
    public static void set_text(DomRealm dom, Element self, string value) => NodeImpl.set_textContent(dom, self, value);
}

/// <summary>
/// The script element (HTML §4.12.1) as the bindings see it, and the flags its preparation keeps (§4.12.1.1). A script
/// element script made (<c>createElement</c>, a clone of one, <c>createContextualFragment</c>'s) or the page's parser met
/// has flags; one the fragment parser made (<c>innerHTML</c> and its kin) or a parser with no page made (DOMParser's) has
/// none and never runs, as HTML marks those already started. One with flags not yet started is prepared by its page
/// (<see cref="IDomHost.PrepareScript"/>) when it becomes connected, when its children change while it is connected, and
/// when it gets a <c>src</c> while connected.
/// </summary>
public static class HTMLScriptElementImpl
{
    /// <summary>§4.12.1.1's "already started" and "force async" (true for a script element script made, until <c>async</c> is set).</summary>
    public sealed class ScriptFlags
    {
        public bool AlreadyStarted;
        public bool ForceAsync = true;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Element, ScriptFlags> Flags = new System.Runtime.CompilerServices.ConditionalWeakTable<Element, ScriptFlags>();

    public static bool IsScript(Node node) => node is Element { Tag: KnownAtoms.Script, Namespace: ElementNamespace.Html };

    /// <summary>The flags of a script element that may run; null for one that never runs.</summary>
    public static ScriptFlags FlagsOf(Element script) => Flags.TryGetValue(script, out ScriptFlags flags) ? flags : null;

    /// <summary>The flags of <paramref name="script"/>, given now if it had none (<paramref name="forceAsync"/>: made by script, not by the parser).</summary>
    public static ScriptFlags Track(Element script, bool forceAsync) => Flags.GetValue(script, _ => new ScriptFlags { ForceAsync = forceAsync });

    /// <summary>An element the bindings made (<c>createElement</c>, <c>createElementNS</c>).</summary>
    internal static void Created(Element e)
    {
        if (IsScript(e))
            Track(e, forceAsync: true);
    }

    /// <summary>The cloning steps: the copy is already started when the original is.</summary>
    internal static void Cloned(Element original, Element copy)
    {
        if (IsScript(copy) && FlagsOf(original) is { } flags)
            Track(copy, forceAsync: true).AlreadyStarted = flags.AlreadyStarted;
    }

    /// <summary><c>createContextualFragment</c>'s scripts are not marked already started (HTML §8.5), so they run once inserted.</summary>
    internal static void Runnable(DocumentFragment fragment)
    {
        foreach (Node n in Tree.Descendants(fragment))
        {
            if (IsScript(n))
                Track((Element)n, forceAsync: false);
        }
    }

    /// <summary>The post-connection steps of the script elements an insertion of <paramref name="nodes"/> connected, in tree order, after the whole insertion.</summary>
    internal static void Connected(Node[] nodes)
    {
        List<Element> scripts = null;
        foreach (Node node in nodes)
        {
            if (!node.IsConnected)
                continue;
            for (Node n = node; n != null; n = Tree.Next(n, node))
            {
                if (IsScript(n) && FlagsOf((Element)n) is { AlreadyStarted: false })
                    (scripts ??= new List<Element>()).Add((Element)n);
            }
        }
        foreach (Element script in scripts ?? [])
            Prepare(script);
    }

    /// <summary>The children changed steps of an insertion (a removal prepares nothing): a connected script element that has not started is prepared again.</summary>
    internal static void ChildrenChanged(Node parent)
    {
        if (IsScript(parent) && parent.IsConnected && FlagsOf((Element)parent) is { AlreadyStarted: false })
            Prepare((Element)parent);
    }

    /// <summary>The attribute change steps: <c>async</c> ends force async; a <c>src</c> given to a connected script element prepares it.</summary>
    internal static void AttributeChanged(Element e, string name)
    {
        if (FlagsOf(e) is not { } flags)
            return;
        if (name == "async" && e.GetAttribute("async") != null)
            flags.ForceAsync = false;
        else if (name == "src" && e.GetAttribute(KnownAtoms.Src) != null && e.IsConnected && !flags.AlreadyStarted)
            Prepare(e);
    }

    private static void Prepare(Element script)
    {
        if ((script.Document?.HostData as PlatformObject)?.Info.Dom is { Host: { } host, IsWorker: false } && host.Document == script.Document)
            host.PrepareScript(script);
    }

    /// <summary>The script's source when it has no <c>src</c>: its child text content, not its descendants' (§4.12.1).</summary>
    public static string ChildText(Element script)
    {
        if (script.FirstChild is TextNode only && only.NextSibling == null)
            return only.Data;
        var text = new System.Text.StringBuilder();
        for (Node c = script.FirstChild; c != null; c = c.NextSibling)
        {
            if (c is TextNode t)
                text.Append(t.Data);
        }
        return text.ToString();
    }

    /// <summary>Fires <c>load</c> or <c>error</c> at the script element (§4.12.1.1 "execute the script element").</summary>
    public static void Fire(DomRealm dom, Element script, string type) => UiEvents.Fire(dom, script, type);

    public static string get_src(DomRealm dom, Element self) => Reflection.GetUrl(dom, self, KnownAtoms.Src, "src");

    public static void set_src(DomRealm dom, Element self, string value)
    {
        Mutations.SetAttribute(self, KnownAtoms.Src, value);
        AttributeChanged(self, "src");
    }

    public static bool get_async(DomRealm dom, Element self) => FlagsOf(self) is { ForceAsync: true } || self.GetAttribute("async") != null;

    public static void set_async(DomRealm dom, Element self, bool value)
    {
        if (FlagsOf(self) is { } flags)
            flags.ForceAsync = false;
        if (value)
            Mutations.SetAttribute(self, "async", "");
        else
            Mutations.RemoveAttribute(self, "async");
    }

    public static string get_text(DomRealm dom, Element self) => ChildText(self);
    public static void set_text(DomRealm dom, Element self, string value) => NodeImpl.set_textContent(dom, self, value);

    /// <summary>The script types this browser runs (§4.12.1): classic and module scripts and import maps.</summary>
    public static bool static_supports(DomRealm dom, string type) => type is "classic" or "module" or "importmap";
}

/// <summary>
/// The img element (HTML §4.8.4) as script sees it: "update the image data" (§4.8.4.3.4) when its <c>src</c>,
/// <c>srcset</c>, <c>sizes</c>, <c>crossorigin</c> or <c>referrerpolicy</c> changes through the bindings, when the parser
/// made it (<see cref="DocumentParsed"/>) and when script connects one it has not seen; the image fetched through the page's
/// <see cref="IFetcher"/> whether or not it is in the document (preloads, tracking pixels), its natural size read from the
/// bytes' header, then <c>load</c> or <c>error</c>. A page document's images delay its <c>load</c> event. The engine
/// fetches and draws the images it shows by itself (its resource port): two requests, the network's cache between them.
/// </summary>
public static class HTMLImageElementImpl
{
    private enum RequestState
    {
        Unavailable,
        Pending,
        Available,
        Broken,
    }

    /// <summary>The image's current request (§4.8.4.3.1): its state and URL, the natural size once available, and the <c>decode()</c> promises waiting.</summary>
    private sealed class ImageRequest
    {
        public int Generation;
        public RequestState State;
        public string CurrentUrl = "";
        public int Width, Height;
        public List<PromiseCapability> Decodes;
        public bool DelaysLoad;
        public byte[] Bytes;                            // a format the engine decodes, for a canvas to draw (WP7)
        public BlazorNative.Images.DecodedImage Decoded;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Element, ImageRequest> Requests = new System.Runtime.CompilerServices.ConditionalWeakTable<Element, ImageRequest>();

    private static (float Width, float Height) Box(DomRealm dom, Element e) => Geometry.BoundingBox(dom, e) is { } r ? (r.Width, r.Height) : (0, 0);

    private static ImageRequest Available(Element e) => Requests.TryGetValue(e, out ImageRequest r) && r.State == RequestState.Available ? r : null;

    /// <summary>Whether the image's request is broken: a canvas drawing it throws (HTML §4.12.5.1.14).</summary>
    internal static bool IsBroken(Element e) => Requests.TryGetValue(e, out ImageRequest r) && r.State == RequestState.Broken;

    /// <summary>The image's pixels for a canvas (Browser-Plan WP7), decoded once; null while not available or in a format the engine does not decode (Tech-Debt W32).</summary>
    internal static BlazorNative.Images.DecodedImage Decoded(Element e)
    {
        if (Available(e) is not { Bytes: { } bytes } r)
            return null;
        try
        {
            return r.Decoded ??= BlazorNative.Images.ImageStore.Decode(bytes);
        }
        catch (InvalidDataException)
        {
            r.Bytes = null;
            return null;
        }
    }

    /// <summary>The rendered width, else the <c>width</c> attribute, else the natural width once available (§4.8.4.3, the IDL attributes).</summary>
    public static uint get_width(DomRealm dom, Element self) => Box(dom, self).Width is > 0 and var w ? (uint)w : self.GetAttribute(KnownAtoms.Width) != null ? Reflection.GetUnsignedLong(self, KnownAtoms.Width, "width", 0, false) : (uint)(Available(self)?.Width ?? 0);
    public static void set_width(DomRealm dom, Element self, uint value) => Reflection.SetUnsignedLong(self, KnownAtoms.Width, "width", value, 0, false);
    public static uint get_height(DomRealm dom, Element self) => Box(dom, self).Height is > 0 and var h ? (uint)h : self.GetAttribute(KnownAtoms.Height) != null ? Reflection.GetUnsignedLong(self, KnownAtoms.Height, "height", 0, false) : (uint)(Available(self)?.Height ?? 0);
    public static void set_height(DomRealm dom, Element self, uint value) => Reflection.SetUnsignedLong(self, KnownAtoms.Height, "height", value, 0, false);

    public static uint get_naturalWidth(DomRealm dom, Element self) => (uint)(Available(self)?.Width ?? 0);
    public static uint get_naturalHeight(DomRealm dom, Element self) => (uint)(Available(self)?.Height ?? 0);

    /// <summary>
    /// True with neither <c>src</c> nor <c>srcset</c>, with an empty <c>src</c> and no <c>srcset</c>, or once the request
    /// settled; an image the parser made and nothing has asked about yet counts as settled (the engine shows it).
    /// </summary>
    public static bool get_complete(DomRealm dom, Element self)
    {
        string src = self.GetAttribute(KnownAtoms.Src), srcset = self.GetAttribute("srcset");
        if (srcset == null && string.IsNullOrEmpty(src))
            return true;
        return !Requests.TryGetValue(self, out ImageRequest r) || r.State is RequestState.Available or RequestState.Broken or RequestState.Unavailable;
    }

    public static string get_currentSrc(DomRealm dom, Element self) => Requests.TryGetValue(self, out ImageRequest r) ? r.CurrentUrl : "";

    /// <summary><c>decode()</c> (§4.8.4.2): resolved once the image is available, rejected with an <c>EncodingError</c> when it is broken or replaced.</summary>
    public static JsValue decode(DomRealm dom, Element self)
    {
        PromiseCapability capability = Promises.NewPromiseCapability(dom.Realm);
        if (!Requests.TryGetValue(self, out ImageRequest r) && IsImage(self) && RealmOf(self) is { } owner)
        {
            Update(owner, self);
            Requests.TryGetValue(self, out r);
        }
        switch (r?.State)
        {
            case RequestState.Available:
                capability.Resolve(JsValue.Undefined);
                break;
            case RequestState.Pending:
                (r.Decodes ??= new List<PromiseCapability>()).Add(capability);
                break;
            default:
                capability.Reject(DomError.Make(dom, "EncodingError", "The source image cannot be decoded.").GetValue(dom.Realm));
                break;
        }
        return new JsValue(capability.Promise);
    }

    /// <summary><c>new Image(width, height)</c> (§4.8.4.1): an img of the current document, its dimension attributes set.</summary>
    public static Element Image(DomRealm dom, uint? width, uint? height)
    {
        Element img = CustomElements.Created(dom, dom.CurrentDocument.CreateElement("img", ElementNamespace.Html));
        if (width is { } w)
            Mutations.SetAttribute(img, KnownAtoms.Width, w.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (height is { } h)
            Mutations.SetAttribute(img, KnownAtoms.Height, h.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return img;
    }

    /// <summary>A content attribute changed through the bindings: the attributes that select or fetch the image update its data.</summary>
    internal static void AttributeChanged(Element e, string name)
    {
        if (name is "src" or "srcset" or "sizes" or "crossorigin" or "referrerpolicy" && e.Namespace == ElementNamespace.Html && RealmOf(e) is { } dom)
            Update(dom, e);
    }

    /// <summary>The parser ended: each image it made updates its data, as it would have at its creation.</summary>
    internal static void DocumentParsed(DomRealm dom, Document document)
    {
        for (Element e = SelectorQuery.Next(document, document); e != null; e = SelectorQuery.Next(e, document))
        {
            if (IsImage(e) && !Requests.TryGetValue(e, out _))
                Update(dom, e);
        }
    }

    /// <summary>
    /// <paramref name="node"/> was connected by script: images in it the bindings have not seen (an <c>innerHTML</c>'s, a
    /// clone's), whose creation the spec's update follows, update their data now.
    /// </summary>
    internal static void Inserted(Node node)
    {
        if (!node.IsConnected || node is not ParentNode root)
            return;
        DomRealm dom = null;
        for (Node n = root; n != null; n = Tree.Next(n, root))
        {
            if (n is Element e && IsImage(e) && !Requests.TryGetValue(e, out _) && (dom ??= RealmOf(e)) != null)
                Update(dom, e);
        }
    }

    private static bool IsLazy(Element e) => e.GetAttribute("loading") is { } loading && loading.Equals("lazy", StringComparison.OrdinalIgnoreCase);

    private static bool IsImage(Element e) => e.Tag == KnownAtoms.Img && e.Namespace == ElementNamespace.Html && (e.GetAttribute(KnownAtoms.Src) != null || e.GetAttribute("srcset") != null);

    /// <summary>The realm of the page whose document holds <paramref name="e"/>; null for a document with no browsing context (DOMParser's), whose images are not fetched.</summary>
    private static DomRealm RealmOf(Element e)
        => (e.Document.HostData as PlatformObject)?.Info.Dom is { Host: not null, IsWorker: false } dom && dom.StateOf(e.Document).HasBrowsingContext ? dom : null;

    /// <summary>"Update the image data" (§4.8.4.3.4), as far as script observes it: a new request replaces the current one.</summary>
    private static void Update(DomRealm dom, Element e)
    {
        ImageRequest r = Requests.GetValue(e, static _ => new ImageRequest());
        int generation = ++r.Generation;
        Settle(dom, r, ok: false);
        string selected = SelectSource(dom, e);
        if (selected == null)
        {
            // No source: broken, an error only for an empty src (or a srcset that gave nothing).
            r.CurrentUrl = "";
            Finish(dom, e, r, generation, ok: false, fire: e.GetAttribute(KnownAtoms.Src) != null || e.GetAttribute("srcset") != null);
            return;
        }
        WebUrl url = WebUrl.Parse(selected, dom.BaseWebUrl(e.Document));
        r.State = RequestState.Pending;
        r.CurrentUrl = url?.Href ?? "";
        // A lazy image does not delay the load event (§4.8.4.3.4 step 9's "will lazy load element"); it is still fetched
        // at once, as the engine fetches what it lays out whatever its loading attribute (Tech-Debt W29).
        if (!r.DelaysLoad && e.Document == dom.Host.Document && dom.Host.ReadyState != "complete" && !IsLazy(e))
        {
            r.DelaysLoad = true;
            dom.LoadDelays++;
        }
        if (url?.ToUri() is not { } uri)
        {
            Finish(dom, e, r, generation, ok: false);
            return;
        }
        var request = new FetchRequest(uri) { Mode = "no-cors", Credentials = "include", Destination = "image", Client = Navigation.UrlOf(dom) };
        DataUrls.Fetch(dom.Host.Fetcher, request, CancellationToken.None).ContinueWith(t =>
        {
            (int Width, int Height)? size = t.IsCompletedSuccessfully && t.Result.Status is >= 200 and < 300 ? NaturalSize(t.Result.Body) : null;
            byte[] decodable = size != null && (BlazorNative.Images.PngDecoder.Recognises(t.Result.Body) || BlazorNative.Images.SvgDocument.Recognises(t.Result.Body)) ? t.Result.Body : null;
            dom.Host.QueueTask(() =>
            {
                if (r.Generation != generation)
                    return;
                if (size is { } natural)
                    (r.Width, r.Height) = natural;
                (r.Bytes, r.Decoded) = (decodable, null);
                Finish(dom, e, r, generation, size != null);
            });
        }, TaskScheduler.Default);
    }

    /// <summary>The request settled: its state, the <c>decode()</c> promises, the load delay released, then <c>load</c> or <c>error</c> as a task.</summary>
    private static void Finish(DomRealm dom, Element e, ImageRequest r, int generation, bool ok, bool fire = true)
    {
        r.State = ok ? RequestState.Available : RequestState.Broken;
        Settle(dom, r, ok);
        dom.Host.QueueTask(() =>
        {
            if (fire && r.Generation == generation)
                EventTargetImpl.Dispatch(dom, Host.WrapperOf(dom, e), EventImpl.Make(dom, new EventNative(), InterfaceIds.Event, ok ? "load" : "error"));
            if (r.DelaysLoad && (r.Generation == generation || r.State != RequestState.Pending))
            {
                r.DelaysLoad = false;
                if (--dom.LoadDelays == 0)
                    dom.LoadDelaysEnded?.Invoke();
            }
        });
    }

    private static void Settle(DomRealm dom, ImageRequest r, bool ok)
    {
        if (r.Decodes is not { } waiting)
            return;
        r.Decodes = null;
        foreach (PromiseCapability c in waiting)
        {
            if (ok)
                c.Resolve(JsValue.Undefined);
            else
                c.Reject(DomError.Make(dom, "EncodingError", "The source image cannot be decoded.").GetValue(dom.Realm));
        }
    }

    /// <summary>
    /// "Select an image source" (§4.8.4.3.6) at its simplest: <c>srcset</c>'s candidates (<c>src</c> among them as 1x when
    /// none is), by density the smallest at least the device pixel ratio, by width the smallest at least the viewport's
    /// (<c>sizes</c> taken as 100vw); null for none.
    /// </summary>
    private static string SelectSource(DomRealm dom, Element e)
    {
        string src = e.GetAttribute(KnownAtoms.Src);
        List<(string Url, double Density, double Width)> candidates = e.GetAttribute("srcset") is { } srcset ? ParseSrcset(srcset) : [];
        if (candidates.Count == 0)
            return string.IsNullOrEmpty(src) ? null : src;
        bool widths = candidates.Any(c => c.Width > 0);
        if (!widths && !string.IsNullOrEmpty(src) && !candidates.Any(c => c.Density == 1))
            candidates.Add((src, 1, 0));
        double ratio = WindowImpl.get_devicePixelRatio(dom, dom.Global);
        double viewport = WindowImpl.get_innerWidth(dom, dom.Global) is > 0 and var w ? w : 1280;
        double DensityOf((string Url, double Density, double Width) c) => c.Width > 0 ? c.Width / viewport : c.Density;
        var ordered = candidates.OrderBy(DensityOf).ToList();
        return (ordered.FirstOrDefault(c => DensityOf(c) >= ratio) is { Url: not null } fit ? fit : ordered[^1]).Url;
    }

    /// <summary>"Parse a srcset attribute" (§4.8.4.3.10): each candidate's URL and its density (<c>x</c>) or width (<c>w</c>) descriptor; invalid ones dropped.</summary>
    internal static List<(string Url, double Density, double Width)> ParseSrcset(string text)
    {
        var list = new List<(string, double, double)>();
        int i = 0;
        while (true)
        {
            while (i < text.Length && (Ascii.IsSpace(text[i]) || text[i] == ','))
                i++;
            if (i >= text.Length)
                return list;
            int start = i;
            while (i < text.Length && !Ascii.IsSpace(text[i]))
                i++;
            string url = text[start..i];
            var descriptors = new List<string>();
            if (url.EndsWith(','))
                url = url.TrimEnd(',');
            else
            {
                var current = new System.Text.StringBuilder();
                bool parens = false;
                for (; i < text.Length; i++)
                {
                    char c = text[i];
                    if (!parens && c == ',')
                    {
                        i++;
                        break;
                    }
                    if (!parens && Ascii.IsSpace(c))
                    {
                        if (current.Length > 0)
                            descriptors.Add(current.ToString());
                        current.Clear();
                        continue;
                    }
                    parens = c == '(' || parens && c != ')';
                    current.Append(c);
                }
                if (current.Length > 0)
                    descriptors.Add(current.ToString());
            }
            double density = 0, width = 0;
            bool valid = true;
            foreach (string d in descriptors)
            {
                if (d.Length < 2 || !double.TryParse(d[..^1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value) || value <= 0 || density > 0 || width > 0)
                    valid = d.Length >= 2 && d[^1] == 'h';
                else if (d[^1] == 'x')
                    density = value;
                else if (d[^1] == 'w' && value == Math.Floor(value))
                    width = value;
                else if (d[^1] != 'h')
                    valid = false;
                if (!valid)
                    break;
            }
            if (valid && url.Length > 0)
                list.Add((url, width > 0 ? 0 : density > 0 ? density : 1, width));
        }
    }

    /// <summary>
    /// An image's natural size from its header: PNG, GIF, JPEG, WebP, BMP, ICO and AVIF by their signatures, SVG through
    /// the engine's decoder; null for bytes that are none of them (a broken image).
    /// </summary>
    internal static (int Width, int Height)? NaturalSize(byte[] b)
    {
        static int Be16(byte[] b, int i) => b[i] << 8 | b[i + 1];
        static int Le16(byte[] b, int i) => b[i] | b[i + 1] << 8;
        static int Be32(byte[] b, int i) => b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3];
        static int Le24(byte[] b, int i) => b[i] | b[i + 1] << 8 | b[i + 2] << 16;
        bool Starts(ReadOnlySpan<byte> signature, int at = 0) => b.Length >= at + signature.Length && b.AsSpan(at, signature.Length).SequenceEqual(signature);
        if (b == null || b.Length < 10)
            return null;
        if (Starts([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]) && b.Length >= 24)
            return (Be32(b, 16), Be32(b, 20));
        if (Starts("GIF87a"u8) || Starts("GIF89a"u8))
            return (Le16(b, 6), Le16(b, 8));
        if (Starts("BM"u8) && b.Length >= 26)
            return (BitConverter.ToInt32(b, 18), Math.Abs(BitConverter.ToInt32(b, 22)));
        if (Starts([0, 0, 1, 0]))
            return (b[6] == 0 ? 256 : b[6], b[7] == 0 ? 256 : b[7]);
        if (Starts("RIFF"u8) && Starts("WEBP"u8, 8) && b.Length >= 30)
        {
            if (Starts("VP8 "u8, 12))
                return (Le16(b, 26) & 0x3FFF, Le16(b, 28) & 0x3FFF);
            if (Starts("VP8L"u8, 12))
                return (1 + (b[21] | (b[22] & 0x3F) << 8), 1 + (b[22] >> 6 | b[23] << 2 | (b[24] & 0x0F) << 10));
            if (Starts("VP8X"u8, 12))
                return (1 + Le24(b, 24), 1 + Le24(b, 27));
            return null;
        }
        if (b[0] == 0xFF && b[1] == 0xD8)
        {
            for (int i = 2; i + 9 < b.Length;)
            {
                if (b[i] != 0xFF)
                    return null;
                byte marker = b[i + 1];
                if (marker == 0xFF)
                {
                    i++;
                    continue;
                }
                if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                    return (Be16(b, i + 7), Be16(b, i + 5));
                i += 2 + (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7) ? 0 : Be16(b, i + 2));
            }
            return null;
        }
        if (Starts("ftyp"u8, 4) && (Starts("avif"u8, 8) || Starts("avis"u8, 8)))
        {
            int at = b.AsSpan().IndexOf("ispe"u8);
            return at > 0 && at + 16 <= b.Length ? (Be32(b, at + 8), Be32(b, at + 12)) : null;
        }
        try
        {
            BlazorNative.Images.DecodedImage svg = BlazorNative.Images.ImageStore.Decode(b);
            return (svg.Width, svg.Height);
        }
        catch (Exception x) when (x is not OutOfMemoryException)
        {
            return null;                                // not an SVG, or a malformed one: a broken image
        }
    }
}

/// <summary>The media elements (HTML §4.8.11) as created and reflected; nothing plays (Tech-Debt W28).</summary>
public static class HTMLMediaElementImpl
{
    /// <summary>No type can be played: "" (§4.8.11.3), which feature tests read as no support.</summary>
    public static string canPlayType(DomRealm dom, Element self, string type) => "";
}

public static class HTMLAudioElementImpl
{
    /// <summary><c>new Audio(src)</c> (§4.8.10): an audio element of the current document, <c>preload</c> "auto", its <c>src</c> set when given.</summary>
    public static Element Audio(DomRealm dom, string src)
    {
        Element audio = CustomElements.Created(dom, dom.CurrentDocument.CreateElement("audio", ElementNamespace.Html));
        audio.SetAttribute("preload", "auto");
        if (src != null)
            audio.SetAttribute("src", src);
        return audio;
    }
}

/// <summary>The video element as an element only (Tech-Debt W28): nothing is decoded, so it has no intrinsic size.</summary>
public static class HTMLVideoElementImpl
{
    public static uint get_videoWidth(DomRealm dom, Element self) => 0;
    public static uint get_videoHeight(DomRealm dom, Element self) => 0;
}

public static class HTMLTemplateElementImpl
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Element, DocumentFragment> Contents = new System.Runtime.CompilerServices.ConditionalWeakTable<Element, DocumentFragment>();

    /// <summary>
    /// A template's contents as a <c>DocumentFragment</c> (HTML §4.12.3), the same each time. The engine keeps a parsed
    /// template's in a detached element (Blazor Native's E29): they move into the fragment the first time script asks,
    /// as templating libraries clone the content (<c>importNode(template.content, true)</c>) and must get its children.
    /// </summary>
    public static DocumentFragment get_content(DomRealm dom, Element self)
    {
        if (Contents.TryGetValue(self, out DocumentFragment content))
            return content;
        content = self.Document.CreateDocumentFragment();
        if (self.Document.TemplateContent(self) is { } parsed)
        {
            while (parsed.FirstChild is { } child)
                content.InsertBefore(child, null);
        }
        Contents.AddOrUpdate(self, content);
        return content;
    }
}

/// <summary>HTMLBaseElement (HTML §4.2.3): <c>href</c> its frozen base URL, parsed against the document's URL.</summary>
public static class HTMLBaseElementImpl
{
    public static string get_href(DomRealm dom, Element self)
    {
        string href = self.GetAttribute(KnownAtoms.Href) ?? "";
        WebUrl documentUrl = WebUrl.Parse(dom.StateOf(self.Document).Url.AbsoluteUri);
        return WebUrl.Parse(href, documentUrl)?.Href ?? href;
    }

    public static void set_href(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, KnownAtoms.Href, value);
}

/// <summary>
/// The dialog element (HTML §4.11.4) as far as BR1's target sites need it: <c>open</c> shown and hidden by the user agent
/// sheet, <c>close</c> fired as a task. No top layer, modality or focus steps: a modal dialog shows in place (Tech-Debt W25).
/// </summary>
public static class HTMLDialogElementImpl
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Element, string> ReturnValues = new System.Runtime.CompilerServices.ConditionalWeakTable<Element, string>();

    public static string get_returnValue(DomRealm dom, Element self) => ReturnValues.TryGetValue(self, out string value) ? value : "";
    public static void set_returnValue(DomRealm dom, Element self, string value) => ReturnValues.AddOrUpdate(self, value);

    public static void show(DomRealm dom, Element self)
    {
        if (self.GetAttribute("open") == null)
            Mutations.SetAttribute(self, "open", "");
    }

    public static void showModal(DomRealm dom, Element self)
    {
        if (self.GetAttribute("open") != null)
            return;
        if (!self.IsConnected)
            throw DomError.InvalidState(dom, "Failed to execute 'showModal' on 'HTMLDialogElement': The element is not in a Document.");
        Mutations.SetAttribute(self, "open", "");
    }

    public static void close(DomRealm dom, Element self, string returnValue)
    {
        if (self.GetAttribute("open") == null)
            return;
        Mutations.RemoveAttribute(self, "open");
        if (returnValue != null)
            set_returnValue(dom, self, returnValue);
        dom.Host?.QueueTask(() => EventTargetImpl.Dispatch(dom, Host.WrapperOf(dom, self), EventImpl.Make(dom, new EventNative(), InterfaceIds.Event, "close")));
    }

    public static void requestClose(DomRealm dom, Element self, string returnValue) => close(dom, self, returnValue);
}
