using System.Globalization;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Css;
using BlazorNative.Dom;
using BlazorNative.Layout;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// A window's resize and intersection observers (Resize Observer §3.4's <c>[[resizeObservers]]</c>, Intersection Observer
/// §3.1's <c>IntersectionObservers</c>) and the steps HTML's "update the rendering" (§8.1.7.3) runs for them once the page
/// is styled and laid out: the page's event loop calls <see cref="Update"/> after each update of its view (Jsfiddle-Plan JF2).
/// </summary>
/// <remarks>
/// Sizes and rectangles are read from the view's last layout, which the update has just made; layout is brought up to date
/// again only after observers' callbacks ran, as <c>getBoundingClientRect</c> would. While no observation changed nothing is
/// allocated: each keeps what it last reported as numbers, and entries are made only for those that changed.
/// </remarks>
internal sealed class RenderingObservers
{
    internal const string LoopError = "ResizeObserver loop completed with undelivered notifications.";

    /// <summary>Observers with observations, in the order they were made; one left with none is dropped at the next update.</summary>
    private readonly List<ResizeObserverNative> _resize = new List<ResizeObserverNative>();
    private readonly List<IntersectionObserverNative> _intersection = new List<IntersectionObserverNative>();
    private long _made;
    private bool _notifyQueued;
    private Action<Action> _runScript;

    internal static RenderingObservers Of(DomRealm dom) => dom.Observers ??= new RenderingObservers();

    internal long NextOrder() => ++_made;

    internal void Add(DomRealm dom, ResizeObserverNative observer)
    {
        Insert(_resize, observer);
        dom.Host?.RequestRendering();
    }

    internal void Add(DomRealm dom, IntersectionObserverNative observer)
    {
        Insert(_intersection, observer);
        dom.Host?.RequestRendering();
    }

    private static void Insert<T>(List<T> list, T observer) where T : RenderingObserverNative
    {
        if (observer.Listed)
            return;
        observer.Listed = true;
        int at = list.Count;
        while (at > 0 && list[at - 1].Order > observer.Order)
            at--;
        list.Insert(at, observer);
    }

    private static void Prune<T>(List<T> list, Func<T, bool> observing) where T : RenderingObserverNative
    {
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (!observing(list[i]))
            {
                list[i].Listed = false;
                list.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// The observers' steps of "update the rendering", after style and layout: the resize observations gathered and
    /// broadcast depth by depth, then the loop-limit error, then the intersection observations updated (their callbacks a
    /// task). <paramref name="runScript"/> runs a callback as script: its exception reported, the microtask checkpoint
    /// after. True when a callback ran.
    /// </summary>
    internal static bool Update(DomRealm dom, Action<Action> runScript)
    {
        if (dom.Observers is not { } observers)
            return false;
        observers._runScript = runScript;
        bool ran = observers._resize.Count > 0 && observers.UpdateResize(dom, runScript);
        if (observers._intersection.Count > 0)
            observers.UpdateIntersection(dom);
        return ran;
    }

    // ---- Resize Observer §3.4.1 and HTML's steps 16.15–16.16

    private bool UpdateResize(DomRealm dom, Action<Action> runScript)
    {
        Prune(_resize, static o => o.Observations.Count > 0);
        int depth = 0;
        bool ran = false;
        while (Gather(dom, depth))
        {
            depth = Broadcast(dom, runScript);
            ran = true;
            Geometry.ViewOf(dom)?.EnsureLayout();
        }
        if (HasSkipped())
        {
            ReportLoopError(dom, runScript);
            ran = true;
        }
        return ran;
    }

    // Lambdas capturing a parameter live in their own methods: C# makes the closure at the entry of the method that holds
    // one, which would allocate at every update.
    private static void ReportLoopError(DomRealm dom, Action<Action> runScript) => runScript(() => dom.Host?.ReportError(LoopError));

    /// <summary>"Gather active resize observations at depth": true when any is active.</summary>
    private bool Gather(DomRealm dom, int depth)
    {
        bool any = false;
        foreach (ResizeObserverNative observer in _resize)
        {
            observer.Active.Clear();
            observer.Skipped.Clear();
            foreach (ResizeObservation observation in observer.Observations)
            {
                (double inline, double block) = ResizeObserverImpl.SizeOf(dom, observation.Target, observation.Box);
                if (inline == observation.LastInline && block == observation.LastBlock)
                    continue;
                if (Depth(observation.Target) > depth)
                {
                    observer.Active.Add(observation);
                    any = true;
                }
                else
                {
                    observer.Skipped.Add(observation);
                }
            }
        }
        return any;
    }

    private bool HasSkipped()
    {
        foreach (ResizeObserverNative observer in _resize)
        {
            if (observer.Skipped.Count > 0)
                return true;
        }
        return false;
    }

    /// <summary>"Broadcast active resize observations": each observer's entries to its callback; the shallowest target's depth.</summary>
    private int Broadcast(DomRealm dom, Action<Action> runScript)
    {
        int shallowest = int.MaxValue;
        foreach (ResizeObserverNative observer in _resize.ToArray())
        {
            if (observer.Active.Count == 0)
                continue;
            var entries = new ResizeObserverEntryNative[observer.Active.Count];
            for (int i = 0; i < entries.Length; i++)
            {
                ResizeObservation observation = observer.Active[i];
                entries[i] = ResizeObserverImpl.Entry(dom, observation.Target);
                (observation.LastInline, observation.LastBlock) = ResizeObserverImpl.SizeOf(dom, observation.Target, observation.Box);
                shallowest = Math.Min(shallowest, Depth(observation.Target));
            }
            observer.Active.Clear();
            runScript(() =>
            {
                JsValue list = Idl.FromSequence(dom, entries, static (dom, e) => Host.Wrap(dom, e));
                observer.Callback.Call(observer.Wrapper, [list, new JsValue(observer.Wrapper)]);
            });
        }
        return shallowest;
    }

    /// <summary>"Calculate depth for node" (§3.6.3): the nodes from it to its flat tree's root, a shadow root's host counted as its children's parent.</summary>
    private static int Depth(Element target)
    {
        int depth = 1;
        for (Element e = FlatTree.ParentElement(target); e != null; e = FlatTree.ParentElement(e))
            depth++;
        return depth;
    }

    // ---- Intersection Observer §3.2.8 "run the update intersection observations steps"

    private void UpdateIntersection(DomRealm dom)
    {
        Prune(_intersection, static o => o.Targets.Count > 0);
        double time = dom.Now();
        bool queued = false;
        Document shown = Geometry.ViewOf(dom)?.Document;
        foreach (IntersectionObserverNative observer in _intersection)
        {
            foreach (IntersectionRegistration registration in observer.Targets)
            {
                if (observer.Root == null && shown != null && registration.Target.Document != shown)
                    continue;       // as Chromium: the implicit root does not observe another document's target; an explicit root reports it not intersecting
                Intersection now = IntersectionObserverImpl.Compute(dom, observer, registration.Target);
                int index = now.Intersecting ? ThresholdIndex(observer.Thresholds, now.Ratio) : 0;
                if (index == 0)
                    now = now with { Intersecting = false };    // as Chromium: below the lowest threshold is not intersecting
                if (index == registration.PreviousThresholdIndex && now.Intersecting == registration.PreviousIsIntersecting)
                    continue;
                observer.Queue.Add(IntersectionObserverImpl.Entry(dom, registration.Target, now, time));
                (registration.PreviousThresholdIndex, registration.PreviousIsIntersecting) = (index, now.Intersecting);
                queued = true;
            }
        }
        if (queued && !_notifyQueued)
            QueueNotify(dom);
    }

    private void QueueNotify(DomRealm dom)
    {
        _notifyQueued = true;
        dom.Host?.QueueTask(() => Notify(dom));
    }

    /// <summary>The index of the first threshold above <paramref name="ratio"/>, or their count.</summary>
    private static int ThresholdIndex(double[] thresholds, double ratio)
    {
        int i = 0;
        while (i < thresholds.Length && thresholds[i] <= ratio)
            i++;
        return i;
    }

    /// <summary>"Notify intersection observers" (§3.2.4): a task, each observer with entries queued called with them.</summary>
    private void Notify(DomRealm dom)
    {
        _notifyQueued = false;
        foreach (IntersectionObserverNative observer in _intersection.ToArray())
        {
            if (observer.Queue.Count == 0)
                continue;
            IntersectionObserverEntryNative[] records = IntersectionObserverImpl.takeRecords(dom, observer);
            void Call()
            {
                JsValue list = Idl.FromSequence(dom, records, static (dom, e) => Host.Wrap(dom, e));
                observer.Callback.Call(observer.Wrapper, [list, new JsValue(observer.Wrapper)]);
            }
            if (_runScript != null)
                _runScript(Call);
            else
                Call();
        }
    }
}

/// <summary>What the rendering observers share: their callback, and their place in the window's list (the order they were made).</summary>
public abstract class RenderingObserverNative : DomNative
{
    public JsFunction Callback;
    internal long Order;
    internal bool Listed;
}

/// <summary>A target a <c>ResizeObserver</c> observes (§3.5.1): the box observed and the size last reported, -1 before the first.</summary>
internal sealed class ResizeObservation(Element target, ResizeBox box)
{
    public readonly Element Target = target;
    public readonly ResizeBox Box = box;
    public double LastInline = -1, LastBlock = -1;
}

internal enum ResizeBox : byte
{
    Content,
    Border,
    DevicePixelContent,
}

/// <summary>A <c>ResizeObserver</c> (Resize Observer §3): its observations, and those active or skipped at the depth being gathered.</summary>
public sealed class ResizeObserverNative : RenderingObserverNative
{
    internal readonly List<ResizeObservation> Observations = new List<ResizeObservation>();
    internal readonly List<ResizeObservation> Active = new List<ResizeObservation>(), Skipped = new List<ResizeObservation>();
}

public sealed class ResizeObserverEntryNative : DomNative
{
    public Element Target;
    public DomRectNative ContentRect;
    public ResizeObserverSizeNative[] BorderBox = [], ContentBox = [], DevicePixelContentBox = [];
}

public sealed class ResizeObserverSizeNative : DomNative
{
    public double Inline, Block;
}

public static class ResizeObserverImpl
{
    public static ResizeObserverNative Construct(DomRealm dom, JsFunction callback)
        => new ResizeObserverNative { Callback = callback, Order = RenderingObservers.Of(dom).NextOrder() };

    public static void observe(DomRealm dom, ResizeObserverNative self, Element target, Dict_ResizeObserverOptions options)
    {
        ResizeBox box = options.Box switch
        {
            "border-box" => ResizeBox.Border,
            "device-pixel-content-box" => ResizeBox.DevicePixelContent,
            _ => ResizeBox.Content,
        };
        int at = self.Observations.FindIndex(o => o.Target == target);
        if (at >= 0 && self.Observations[at].Box == box)
            return;                                     // as Chromium: observing again with the same box keeps what was reported
        if (at >= 0)
            self.Observations.RemoveAt(at);
        self.Observations.Add(new ResizeObservation(target, box));
        RenderingObservers.Of(dom).Add(dom, self);
    }

    public static void unobserve(DomRealm dom, ResizeObserverNative self, Element target)
    {
        int at = self.Observations.FindIndex(o => o.Target == target);
        if (at >= 0)
            self.Observations.RemoveAt(at);
    }

    public static void disconnect(DomRealm dom, ResizeObserverNative self)
    {
        self.Observations.Clear();
        self.Active.Clear();
        self.Skipped.Clear();
    }

    /// <summary>
    /// "Calculate box size" (§3.5.3) from the last layout, in CSS px (device px for the device-pixel box): 0 × 0 for an
    /// element with no box of its own (not rendered, or a non-replaced inline). An element inside an svg has its bounding
    /// box as every box (§3.5.3's SVG step, Blazor Native's SVG-Plan SV4). Horizontal writing modes only.
    /// </summary>
    internal static (double Inline, double Block) SizeOf(DomRealm dom, Element target, ResizeBox box)
    {
        if (BlazorNative.Images.SvgScene.IsInside(target))
        {
            if (Geometry.ViewOf(dom) is not { } svgView || svgView.Document != target.Document || !svgView.TryGetSvgBox(target, out var bbox))
                return (0, 0);
            return box == ResizeBox.DevicePixelContent
                ? (Math.Round(bbox.Width * svgView.DeviceScale), Math.Round(bbox.Height * svgView.DeviceScale))
                : (bbox.Width, bbox.Height);
        }
        if (Geometry.LaidOutBox(dom, target) is not ({ } b, { } view))
            return (0, 0);
        double device = LayoutUnits.PerPixel, css = device * view.DeviceScale;
        return box switch
        {
            ResizeBox.Border => (b.Width / css, b.Height / css),
            ResizeBox.DevicePixelContent => (Math.Round(b.ContentWidth / device), Math.Round(b.ContentHeight / device)),
            _ => (b.ContentWidth / css, b.ContentHeight / css),
        };
    }

    /// <summary>A <c>ResizeObserverEntry</c> for <paramref name="target"/> as it is laid out now (§3.5.2's constructor).</summary>
    internal static ResizeObserverEntryNative Entry(DomRealm dom, Element target)
    {
        (double borderInline, double borderBlock) = SizeOf(dom, target, ResizeBox.Border);
        (double inline, double block) = SizeOf(dom, target, ResizeBox.Content);
        (double deviceInline, double deviceBlock) = SizeOf(dom, target, ResizeBox.DevicePixelContent);
        double x = 0, y = 0;
        if (Geometry.LaidOutBox(dom, target) is ({ } b, { } view))
        {
            double css = LayoutUnits.PerPixel * view.DeviceScale;
            (x, y) = (b.PaddingLeft / css, b.PaddingTop / css);
        }
        return Host.Make(dom, new ResizeObserverEntryNative
        {
            Target = target,
            ContentRect = Host.Make(dom, new DomRectNative { X = x, Y = y, Width = inline, Height = block }, InterfaceIds.DOMRectReadOnly),
            BorderBox = [Size(dom, borderInline, borderBlock)],
            ContentBox = [Size(dom, inline, block)],
            DevicePixelContentBox = [Size(dom, deviceInline, deviceBlock)],
        }, InterfaceIds.ResizeObserverEntry);
    }

    private static ResizeObserverSizeNative Size(DomRealm dom, double inline, double block)
        => Host.Make(dom, new ResizeObserverSizeNative { Inline = inline, Block = block }, InterfaceIds.ResizeObserverSize);
}

public static class ResizeObserverEntryImpl
{
    public static Element get_target(DomRealm dom, ResizeObserverEntryNative self) => self.Target;
    public static DomRectNative get_contentRect(DomRealm dom, ResizeObserverEntryNative self) => self.ContentRect;
    public static ResizeObserverSizeNative[] get_borderBoxSize(DomRealm dom, ResizeObserverEntryNative self) => self.BorderBox;
    public static ResizeObserverSizeNative[] get_contentBoxSize(DomRealm dom, ResizeObserverEntryNative self) => self.ContentBox;
    public static ResizeObserverSizeNative[] get_devicePixelContentBoxSize(DomRealm dom, ResizeObserverEntryNative self) => self.DevicePixelContentBox;
}

public static class ResizeObserverSizeImpl
{
    public static double get_inlineSize(DomRealm dom, ResizeObserverSizeNative self) => self.Inline;
    public static double get_blockSize(DomRealm dom, ResizeObserverSizeNative self) => self.Block;
}

/// <summary>A target an <c>IntersectionObserver</c> observes (§3.2.2's registration): what it last reported, -1 before the first.</summary>
internal sealed class IntersectionRegistration(Element target)
{
    public readonly Element Target = target;
    public int PreviousThresholdIndex = -1;
    public bool PreviousIsIntersecting;
}

/// <summary>One target's intersection with its observer's root, in CSS px relative to the viewport.</summary>
internal readonly record struct Intersection(bool Intersecting, double Ratio, Rect Target, Rect Clipped, Rect Root);

internal readonly record struct Rect(double Left, double Top, double Right, double Bottom)
{
    public double Width => Right - Left;
    public double Height => Bottom - Top;

    /// <summary>Edge-inclusive: two rectangles that touch intersect, in an empty rectangle; null when they do not.</summary>
    public Rect? Intersect(Rect other)
    {
        var r = new Rect(Math.Max(Left, other.Left), Math.Max(Top, other.Top), Math.Min(Right, other.Right), Math.Min(Bottom, other.Bottom));
        return r.Left <= r.Right && r.Top <= r.Bottom ? r : null;
    }
}

/// <summary>An <c>IntersectionObserver</c> (Intersection Observer §2.2): its root, margin, thresholds, targets and queued entries.</summary>
public sealed class IntersectionObserverNative : RenderingObserverNative
{
    /// <summary>The explicit root, an element or a document; null for the implicit root (the viewport).</summary>
    internal Node Root;

    /// <summary>The root margin's top, right, bottom and left, each in px or, when its flag is set, percent of the root's size.</summary>
    internal (double Value, bool Percent)[] Margin = [(0, false), (0, false), (0, false), (0, false)];
    public double[] Thresholds = [0];
    internal readonly List<IntersectionRegistration> Targets = new List<IntersectionRegistration>();
    public readonly List<IntersectionObserverEntryNative> Queue = new List<IntersectionObserverEntryNative>();
}

public sealed class IntersectionObserverEntryNative : DomNative
{
    public double Time, Ratio;
    public bool Intersecting;
    public DomRectNative Bounds, Intersection, Root;
    public Element Target;
}

public static class IntersectionObserverImpl
{
    public static IntersectionObserverNative Construct(DomRealm dom, JsFunction callback, Dict_IntersectionObserverInit options)
    {
        var observer = new IntersectionObserverNative
        {
            Callback = callback,
            Order = RenderingObservers.Of(dom).NextOrder(),
            Root = options.Root.Which switch { 0 => options.Root.V0, 1 => options.Root.V1, _ => null },
            Margin = ParseMargin(options.RootMargin) ?? throw DomError.Syntax(dom, "Failed to construct 'IntersectionObserver': rootMargin must be specified in pixels or percent."),
        };
        double[] thresholds = options.Threshold.Which == 1 ? [.. options.Threshold.V1] : [options.Threshold.V0];
        foreach (double t in thresholds)
        {
            if (!(t is >= 0 and <= 1))
                throw JsException.RangeError("Failed to construct 'IntersectionObserver': Threshold values must be numbers between 0 and 1");
        }
        Array.Sort(thresholds);
        observer.Thresholds = thresholds.Length == 0 ? [0] : thresholds;
        return observer;
    }

    /// <summary>"Parse a margin" (§2.2): one to four px or percent values, as CSS's <c>margin</c> expands them; null for anything else.</summary>
    internal static (double, bool)[] ParseMargin(string text)
    {
        string[] tokens = text.Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length > 4)
            return null;
        var values = new (double, bool)[tokens.Length];
        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i];
            bool percent = token.EndsWith('%');
            string number = percent ? token[..^1] : token.EndsWith("px", StringComparison.OrdinalIgnoreCase) ? token[..^2] : null;
            if (number is not { Length: > 0 } || !char.IsAsciiDigit(number[^1])
                || !double.TryParse(number, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out double value))
                return null;
            values[i] = (value, percent);
        }
        return values.Length switch
        {
            0 => [(0, false), (0, false), (0, false), (0, false)],
            1 => [values[0], values[0], values[0], values[0]],
            2 => [values[0], values[1], values[0], values[1]],
            3 => [values[0], values[1], values[2], values[1]],
            _ => values,
        };
    }

    public static Union_Element_or_Document_Nullable get_root(DomRealm dom, IntersectionObserverNative self) => self.Root switch
    {
        Element e => new Union_Element_or_Document_Nullable { Which = 0, V0 = e },
        Document d => new Union_Element_or_Document_Nullable { Which = 1, V1 = d },
        _ => new Union_Element_or_Document_Nullable { Which = -1 },
    };

    public static string get_rootMargin(DomRealm dom, IntersectionObserverNative self)
        => string.Join(' ', self.Margin.Select(m => m.Value.ToString(CultureInfo.InvariantCulture) + (m.Percent ? "%" : "px")));

    public static double[] get_thresholds(DomRealm dom, IntersectionObserverNative self) => self.Thresholds;

    public static void observe(DomRealm dom, IntersectionObserverNative self, Element target)
    {
        foreach (IntersectionRegistration registration in self.Targets)
        {
            if (registration.Target == target)
                return;
        }
        self.Targets.Add(new IntersectionRegistration(target));
        RenderingObservers.Of(dom).Add(dom, self);
    }

    public static void unobserve(DomRealm dom, IntersectionObserverNative self, Element target)
    {
        int at = self.Targets.FindIndex(r => r.Target == target);
        if (at >= 0)
            self.Targets.RemoveAt(at);
    }

    public static void disconnect(DomRealm dom, IntersectionObserverNative self)
    {
        self.Targets.Clear();
        self.Queue.Clear();
    }

    public static IntersectionObserverEntryNative[] takeRecords(DomRealm dom, IntersectionObserverNative self)
    {
        IntersectionObserverEntryNative[] records = [.. self.Queue];
        self.Queue.Clear();
        return records;
    }

    /// <summary>
    /// Steps 6–10 of "run the update intersection observations steps" for one target: its bounding box, clipped by the
    /// ancestors in its containing block chain that clip their overflow, then by the root's rectangle grown by the margin.
    /// A page with no view (not shown, or a test's) has every target intersecting, so what waits to be seen still starts.
    /// </summary>
    internal static Intersection Compute(DomRealm dom, IntersectionObserverNative observer, Element target)
    {
        if (Geometry.ViewOf(dom) is not { } view)
            return new Intersection(true, 1, default, default, default);
        Rect root = Grown(RootRect(dom, view, observer.Root), observer.Margin);
        if (!target.IsConnected || target.Document != view.Document || observer.Root is Element r && (r == target || !IsAncestor(r, target))
            || observer.Root is Document d && d != target.Document
            || !view.TryGetBoundingClientRect(target, out var bounds))
            return new Intersection(false, 0, default, default, root);
        var box = new Rect(bounds.X, bounds.Y, bounds.X + bounds.Width, bounds.Y + bounds.Height);
        Rect? clipped = box;
        Element stop = observer.Root as Element;
        int position = target.Style?.Position.Keyword ?? CssKeywords.Static;
        for (Element e = FlatTree.ParentElement(target); e != null && e != stop && clipped != null; e = FlatTree.ParentElement(e))
        {
            if (e.Style is not { } style || e.Tag == KnownAtoms.Body || e.Tag == KnownAtoms.Html)
                continue;
            if (position == CssKeywords.Fixed)
                continue;                                   // fixed: the viewport is its containing block
            bool containing = position != CssKeywords.Absolute || style.Position.Keyword != CssKeywords.Static;
            if (containing)
            {
                if (style.OverflowX.Keyword != CssKeywords.Visible || style.OverflowY.Keyword != CssKeywords.Visible)
                    clipped = clipped.Value.Intersect(PaddingRect(view, e));
                position = style.Position.Keyword;
            }
        }
        clipped = clipped?.Intersect(root);
        if (clipped is not { } area)
            return new Intersection(false, 0, box, default, root);
        double targetArea = box.Width * box.Height, intersectionArea = area.Width * area.Height;
        return new Intersection(true, targetArea > 0 ? intersectionArea / targetArea : 1, box, area, root);
    }

    private static bool IsAncestor(Element ancestor, Element target)
    {
        for (Element e = FlatTree.ParentElement(target); e != null; e = FlatTree.ParentElement(e))
        {
            if (e == ancestor)
                return true;
        }
        return false;
    }

    /// <summary>The root intersection rectangle (§3.2.5): the viewport for a document; an element's padding box when it clips its overflow, else its border box.</summary>
    private static Rect RootRect(DomRealm dom, BlazorNative.DocumentView view, Node root)
    {
        if (root is not Element e)
            return new Rect(0, 0, WindowImpl.get_innerWidth(dom, dom.Global), WindowImpl.get_innerHeight(dom, dom.Global));
        if (!e.IsConnected || e.Document != view.Document || e.Style is not { } style)
            return default;
        if (style.OverflowX.Keyword != CssKeywords.Visible || style.OverflowY.Keyword != CssKeywords.Visible)
            return PaddingRect(view, e);
        return view.TryGetBoundingClientRect(e, out var b) ? new Rect(b.X, b.Y, b.X + b.Width, b.Y + b.Height) : default;
    }

    private static Rect PaddingRect(BlazorNative.DocumentView view, Element e)
    {
        if (!view.TryGetBoundingClientRect(e, out var b))
            return default;
        if (view.Layout.BoxFor(e) is not { } box)
            return new Rect(b.X, b.Y, b.X + b.Width, b.Y + b.Height);
        double css = LayoutUnits.PerPixel * view.DeviceScale;
        return new Rect(b.X + box.BorderLeft / css, b.Y + box.BorderTop / css, b.X + b.Width - box.BorderRight / css, b.Y + b.Height - box.BorderBottom / css);
    }

    private static Rect Grown(Rect root, (double Value, bool Percent)[] margin)
    {
        // In layout units, as the boxes are: a margin of percents that sum to 100 % leaves an empty rectangle, not a negative one.
        static double Of((double Value, bool Percent) m, double size) => Math.Round((m.Percent ? m.Value * size / 100 : m.Value) * LayoutUnits.PerPixel) / LayoutUnits.PerPixel;
        return new Rect(root.Left - Of(margin[3], root.Width), root.Top - Of(margin[0], root.Height), root.Right + Of(margin[1], root.Width), root.Bottom + Of(margin[2], root.Height));
    }

    internal static IntersectionObserverEntryNative Entry(DomRealm dom, Element target, Intersection now, double time) => Host.Make(dom, new IntersectionObserverEntryNative
    {
        Target = target,
        Time = time,
        Intersecting = now.Intersecting,
        Ratio = now.Ratio,
        Bounds = Rectangle(dom, now.Target),
        Intersection = Rectangle(dom, now.Clipped),
        Root = Rectangle(dom, now.Root),
    }, InterfaceIds.IntersectionObserverEntry);

    private static DomRectNative Rectangle(DomRealm dom, Rect r)
        => Host.Make(dom, new DomRectNative { X = r.Left, Y = r.Top, Width = r.Width, Height = r.Height }, InterfaceIds.DOMRectReadOnly);
}

public static class IntersectionObserverEntryImpl
{
    public static double get_time(DomRealm dom, IntersectionObserverEntryNative self) => self.Time;
    public static DomRectNative get_rootBounds(DomRealm dom, IntersectionObserverEntryNative self) => self.Root;
    public static DomRectNative get_boundingClientRect(DomRealm dom, IntersectionObserverEntryNative self) => self.Bounds;
    public static DomRectNative get_intersectionRect(DomRealm dom, IntersectionObserverEntryNative self) => self.Intersection;
    public static bool get_isIntersecting(DomRealm dom, IntersectionObserverEntryNative self) => self.Intersecting;
    public static double get_intersectionRatio(DomRealm dom, IntersectionObserverEntryNative self) => self.Ratio;
    public static Element get_target(DomRealm dom, IntersectionObserverEntryNative self) => self.Target;
}
