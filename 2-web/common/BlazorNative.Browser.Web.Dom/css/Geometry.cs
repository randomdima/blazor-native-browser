using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;
using BlazorNative.Layout;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// CSSOM View's geometry (§6–§7) over the page's view (Browser-Requirements WR28): its layout brought up to date by the
/// engine on each read, in CSS px. A page not shown (none yet, or a test's) has no layout, and every box is empty.
/// </summary>
public static class Geometry
{
    private static BlazorNative.DocumentView View(DomRealm dom, Element e) => dom.Host?.View is { } view && view.Document == e.Document ? view : null;

    private static float Scale(BlazorNative.DocumentView view) => view.DeviceScale;

    /// <summary>The page's view once it is shown; null before, and for a page never shown.</summary>
    internal static BlazorNative.DocumentView ViewOf(DomRealm dom) => dom.Host?.View;

    /// <summary>
    /// <paramref name="e"/>'s principal box in the view's last layout, which is not brought up to date (the rendering steps
    /// read it right after an update); default for an element not laid out with a box of its own.
    /// </summary>
    internal static (LayoutBox Box, BlazorNative.DocumentView View) LaidOutBox(DomRealm dom, Element e)
        => View(dom, e) is { } view && e.IsConnected && view.Layout.BoxFor(e) is { } box ? (box, view) : default;

    public static (float X, float Y, float Width, float Height)? BoundingBox(DomRealm dom, Element e)
        => View(dom, e) is { } view && view.TryGetBoundingClientRect(e, out var bounds) ? bounds : null;

    public static DomRectNative BoundingClientRect(DomRealm dom, Element e)
    {
        var rect = BoundingBox(dom, e) ?? default;
        return Host.Make(dom, new DomRectNative { X = rect.X, Y = rect.Y, Width = rect.Width, Height = rect.Height }, InterfaceIds.DOMRect);
    }

    /// <summary>
    /// A range's rectangles (CSSOM View §6.2's <c>getClientRects</c> for a range), in CSS px: the border boxes of the
    /// elements it selects whose parents it does not, and each piece of the text it selects or partly selects, a line at a
    /// time from the painted glyphs (a caret's place, with no width, for a collapsed range in text).
    /// </summary>
    internal static List<(float X, float Y, float Width, float Height)> RangeRects(DomRealm dom, RangeNative range)
    {
        var rects = new List<(float X, float Y, float Width, float Height)>();
        if (dom.Host?.View is not { } view || view.Document != range.StartContainer.Document && range.StartContainer != view.Document)
            return rects;
        view.EnsurePainted();
        Node common = RangeImpl.get_commonAncestorContainer(dom, range);
        for (Node n = common; n != null; n = Tree.Next(n, common))
        {
            if (n is TextNode text)
            {
                bool start = n == range.StartContainer, end = n == range.EndContainer;
                if (start || end || BoundaryPoints.Contains(range, n))
                    view.TextRects(text, start ? range.StartOffset : 0, end ? range.EndOffset : text.Data.Length, rects);
            }
            else if (n is Element e && BoundaryPoints.Contains(range, e) && !(e.Parent is { } parent && BoundaryPoints.Contains(range, parent))
                && view.TryGetBoundingClientRect(e, out var box))
            {
                float scale = view.DeviceScale;
                rects.Add((box.X * scale, box.Y * scale, box.Width * scale, box.Height * scale));
            }
        }
        float css = view.DeviceScale;
        for (int i = 0; i < rects.Count; i++)
            rects[i] = (rects[i].X / css, rects[i].Y / css, rects[i].Width / css, rects[i].Height / css);
        return rects;
    }

    public static DomRectListNative RangeClientRects(DomRealm dom, RangeNative range)
    {
        var list = new DomRectListNative();
        foreach ((float x, float y, float width, float height) in RangeRects(dom, range))
            list.Rects.Add(Host.Make(dom, new DomRectNative { X = x, Y = y, Width = width, Height = height }, InterfaceIds.DOMRect));
        return Host.Make(dom, list, InterfaceIds.DOMRectList);
    }

    /// <summary>A range's bounding rectangle (§6.2): the union of its rectangles that are not empty, else the first, else an empty one.</summary>
    public static DomRectNative RangeBoundingClientRect(DomRealm dom, RangeNative range)
    {
        List<(float X, float Y, float Width, float Height)> rects = RangeRects(dom, range);
        (float X, float Y, float Width, float Height) bounds = rects.Count > 0 ? rects[0] : default;
        bool any = false;
        foreach (var r in rects)
        {
            if (r.Width == 0 && r.Height == 0)
                continue;
            if (!any)
            {
                (bounds, any) = (r, true);
                continue;
            }
            float left = Math.Min(bounds.X, r.X), top = Math.Min(bounds.Y, r.Y);
            float right = Math.Max(bounds.X + bounds.Width, r.X + r.Width), bottom = Math.Max(bounds.Y + bounds.Height, r.Y + r.Height);
            bounds = (left, top, right - left, bottom - top);
        }
        return Host.Make(dom, new DomRectNative { X = bounds.X, Y = bounds.Y, Width = bounds.Width, Height = bounds.Height }, InterfaceIds.DOMRect);
    }

    public static DomRectListNative ClientRects(DomRealm dom, Element e)
    {
        var list = new DomRectListNative();
        if (BoundingBox(dom, e) is { } rect)
            list.Rects.Add(Host.Make(dom, new DomRectNative { X = rect.X, Y = rect.Y, Width = rect.Width, Height = rect.Height }, InterfaceIds.DOMRect));
        return Host.Make(dom, list, InterfaceIds.DOMRectList);
    }

    /// <summary>The border box in layout units, and the view, for the offset and client measurements.</summary>
    private static (LayoutBox Box, BlazorNative.DocumentView View) BoxOf(DomRealm dom, Element e)
    {
        if (View(dom, e) is not { } view || !e.IsConnected)
            return default;
        view.EnsureLayout();
        return (view.Layout.BoxFor(e), view);
    }

    private static int Css(int units, BlazorNative.DocumentView view) => (int)Math.Round(units / (float)LayoutUnits.PerPixel / Scale(view));

    public static (int Top, int Left, int Width, int Height) Offset(DomRealm dom, Element e)
    {
        if (BoundingBox(dom, e) is not { } rect)
            return default;
        Element parent = OffsetParent(dom, e);
        (float px, float py) = parent != null && BoundingBox(dom, parent) is { } p ? (p.X, p.Y) : (0, 0);
        return ((int)Math.Round(rect.Y - py), (int)Math.Round(rect.X - px), (int)Math.Round(rect.Width), (int)Math.Round(rect.Height));
    }

    /// <summary>offsetParent (§7.1), simplified: the nearest positioned ancestor, else the body; null when not rendered.</summary>
    public static Element OffsetParent(DomRealm dom, Element e)
    {
        if (BoundingBox(dom, e) == null || e.Tag == KnownAtoms.Body)
            return null;
        for (Element a = e.Parent as Element; a != null; a = a.Parent as Element)
        {
            if (a.Tag == KnownAtoms.Body || a.Style is { } style && style.Position.Keyword != BlazorNative.Css.CssKeywords.Static)
                return a;
        }
        return null;
    }

    public static (int Top, int Left, int Width, int Height) ClientBox(DomRealm dom, Element e)
    {
        (LayoutBox box, BlazorNative.DocumentView view) = BoxOf(dom, e);
        if (box == null)
            return default;
        if (box == view.Layout.Root)
            return (0, 0, Css(view.Layout.ViewportWidth, view), Css(view.Layout.ViewportHeight, view));
        return (Css(box.BorderTop, view), Css(box.BorderLeft, view), Css(box.Width - box.BorderLeft - box.BorderRight, view), Css(box.Height - box.BorderTop - box.BorderBottom, view));
    }

    public static (int Width, int Height) ScrollSize(DomRealm dom, Element e)
    {
        (LayoutBox box, BlazorNative.DocumentView view) = BoxOf(dom, e);
        if (box == null)
            return default;
        (int rx, int ry) = view.Scroll.Range(e);
        (int _, int _, int w, int h) = ClientBox(dom, e);
        return (w + (int)Math.Round(rx / Scale(view)), h + (int)Math.Round(ry / Scale(view)));
    }

    public static (double X, double Y) ScrollOffset(DomRealm dom, Element e)
    {
        if (View(dom, e) is not { } view)
            return default;
        (int x, int y) = view.Scroll.Offset(e);
        return (x / Scale(view), y / Scale(view));
    }

    public static void ScrollTo(DomRealm dom, Element e, double? x, double? y)
    {
        if (View(dom, e) is not { } view)
            return;
        (double cx, double cy) = ScrollOffset(dom, e);
        float scale = Scale(view);
        view.Scroll.ScrollTo(e, (int)Math.Round((Finite(x) ?? cx) * scale), (int)Math.Round((Finite(y) ?? cy) * scale));
    }

    private static double? Finite(double? d) => d is double v && double.IsFinite(v) ? v : d is null ? null : 0;

    /// <summary>scrollIntoView, simplified: the viewport scrolled so the box's top is at the top.</summary>
    public static void ScrollIntoView(DomRealm dom, Element e)
    {
        if (View(dom, e) is not { } view || BoundingBox(dom, e) is not { } rect || e.Document.DocumentElement is not { } root)
            return;
        (double x, double y) = ScrollOffset(dom, root);
        ScrollTo(dom, root, x, y + rect.Y);
    }

    /// <summary>The viewport's scroll position (the root's), CSS px.</summary>
    public static (double X, double Y) ScrollOf(DomRealm dom)
        => dom.Host?.Document?.DocumentElement is { } root ? ScrollOffset(dom, root) : default;

    public static (double X, double Y) TargetOrigin(DomRealm dom, JsObject target)
        => target is PlatformObject { Native: Element e } && BoundingBox(dom, e) is { } r ? (r.X, r.Y) : default;

    /// <summary>Runs an instant scroll and gives the promise of its ScrollResult (CSSOM View §4), resolved: never interrupted.</summary>
    public static JsValue Scrolled(DomRealm dom, Action scroll)
    {
        scroll();
        PromiseCapability capability = Promises.NewPromiseCapability(dom.Realm);
        JsObject result = dom.Realm.NewObject();
        result.CreateDataProperty("interrupted", JsValue.False);
        capability.Resolve(new JsValue(result));
        return new JsValue(capability.Promise);
    }
}

/// <summary>A <c>DOMRect</c> or <c>DOMRectReadOnly</c> (Geometry §4).</summary>
public sealed class DomRectNative : DomNative
{
    public double X, Y, Width, Height;
}

public static class DOMRectReadOnlyImpl
{
    public static DomRectNative Construct(DomRealm dom, double x, double y, double width, double height) => new DomRectNative { X = x, Y = y, Width = width, Height = height };
    public static double get_x(DomRealm dom, DomRectNative self) => self.X;
    public static double get_y(DomRealm dom, DomRectNative self) => self.Y;
    public static double get_width(DomRealm dom, DomRectNative self) => self.Width;
    public static double get_height(DomRealm dom, DomRectNative self) => self.Height;
    public static double get_top(DomRealm dom, DomRectNative self) => Math.Min(self.Y, self.Y + self.Height);
    public static double get_right(DomRealm dom, DomRectNative self) => Math.Max(self.X, self.X + self.Width);
    public static double get_bottom(DomRealm dom, DomRectNative self) => Math.Max(self.Y, self.Y + self.Height);
    public static double get_left(DomRealm dom, DomRectNative self) => Math.Min(self.X, self.X + self.Width);

    public static JsObject toJSON(DomRealm dom, DomRectNative self)
    {
        JsObject o = dom.Realm.NewObject();
        foreach ((string name, double value) in (ReadOnlySpan<(string, double)>)[("x", self.X), ("y", self.Y), ("width", self.Width), ("height", self.Height), ("top", get_top(dom, self)), ("right", get_right(dom, self)), ("bottom", get_bottom(dom, self)), ("left", get_left(dom, self))])
            o.CreateDataProperty(name, value);
        return o;
    }
}

public static class DOMRectImpl
{
    public static DomRectNative Construct(DomRealm dom, double x, double y, double width, double height) => new DomRectNative { X = x, Y = y, Width = width, Height = height };
    public static double get_x(DomRealm dom, DomRectNative self) => self.X;
    public static void set_x(DomRealm dom, DomRectNative self, double value) => self.X = value;
    public static double get_y(DomRealm dom, DomRectNative self) => self.Y;
    public static void set_y(DomRealm dom, DomRectNative self, double value) => self.Y = value;
    public static double get_width(DomRealm dom, DomRectNative self) => self.Width;
    public static void set_width(DomRealm dom, DomRectNative self, double value) => self.Width = value;
    public static double get_height(DomRealm dom, DomRectNative self) => self.Height;
    public static void set_height(DomRealm dom, DomRectNative self, double value) => self.Height = value;
}

public sealed class DomRectListNative : LegacyNative
{
    public readonly List<DomRectNative> Rects = new List<DomRectNative>();
    public override bool HasIndexedProperties => true;
    public override int Length => Rects.Count;

    public override bool TryGetIndexed(uint index, out JsValue value)
    {
        value = index < Rects.Count ? new JsValue(Rects[(int)index].Wrapper) : default;
        return index < Rects.Count;
    }
}

public static class DOMRectListImpl
{
    public static uint get_length(DomRealm dom, DomRectListNative self) => (uint)self.Rects.Count;
    public static DomRectNative item(DomRealm dom, DomRectListNative self, uint index) => index < self.Rects.Count ? self.Rects[(int)index] : null;

}
