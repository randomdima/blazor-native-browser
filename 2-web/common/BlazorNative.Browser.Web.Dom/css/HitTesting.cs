using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>A <c>CaretPosition</c> (CSSOM View §6): a node and an offset in it, a text node's or a text control's value's.</summary>
public sealed class CaretPositionNative : DomNative
{
    public Node OffsetNode;
    public int Offset;
}

/// <summary>
/// CSSOM View's hit testing (§6: <c>elementFromPoint</c>, <c>elementsFromPoint</c>, <c>caretPositionFromPoint</c>, and
/// WebKit's <c>caretRangeFromPoint</c>, which Chromium keeps) over the engine's painted boxes (Browser-Requirements WR28):
/// the view brought up to date first, a point in CSS px of the viewport. A page not shown hits nothing.
/// </summary>
public static class HitTesting
{
    /// <summary>The view of <paramref name="document"/>, painted as it is now; null when it is not the shown page's.</summary>
    private static BlazorNative.DocumentView Painted(DomRealm dom, Document document)
    {
        if (dom.Host?.View is not { } view || view.Document != document)
            return null;
        view.EnsurePainted();
        return view;
    }

    private static bool Device(BlazorNative.DocumentView view, double x, double y, out int dx, out int dy)
    {
        (dx, dy) = (0, 0);
        if (!double.IsFinite(x) || !double.IsFinite(y) || x < 0 || y < 0)
            return false;
        float scale = view.DeviceScale;
        (dx, dy) = ((int)Math.Floor(x * scale), (int)Math.Floor(y * scale));
        return true;
    }

    /// <summary>The elements at a point in the viewport, topmost first, the root element last even when it is not hit (§6); none outside the viewport.</summary>
    public static List<Element> ElementsAt(DomRealm dom, Document document, double x, double y)
    {
        var hits = new List<Element>();
        if (Painted(dom, document) is not { } view || !Device(view, x, y, out int dx, out int dy) || dx >= view.List.Width || dy >= view.List.Height)
            return hits;
        view.ElementsAt(dx, dy, hits);
        // An element of a shadow tree is retargeted to its host, as the DOM's retargeting against the document (no shadow tree is exposed through a document's hit test).
        for (int i = 0; i < hits.Count; i++)
        {
            Element e = hits[i];
            while (Tree.Root(e) is BlazorNative.Dom.ShadowRoot shadow)
                e = shadow.Host;
            hits[i] = e;
        }
        for (int i = hits.Count - 1; i > 0; i--)
        {
            if (hits.IndexOf(hits[i]) < i)
                hits.RemoveAt(i);
        }
        if (document.DocumentElement is { } root && (hits.Count == 0 || hits[^1] != root))
            hits.Add(root);
        return hits;
    }

    public static Element ElementAt(DomRealm dom, Document document, double x, double y)
        => ElementsAt(dom, document, x, y) is { Count: > 0 } hits ? hits[0] : null;

    /// <summary>
    /// The caret position at the point (§6's "caret position"): in a text control hit, its value's offset with the control as
    /// the node; else the nearest boundary in the text of the element hit, the element itself at 0 when it holds no text.
    /// </summary>
    public static (Node Node, int Offset)? CaretAt(DomRealm dom, Document document, double x, double y)
    {
        if (Painted(dom, document) is not { } view || !Device(view, x, y, out int dx, out int dy))
            return null;
        var hits = new List<Element>();
        view.ElementsAt(dx, dy, hits);
        if (hits.Count == 0)
            return null;
        Element hit = hits[0];
        if (FormControl.Of(hit) is { IsText: true } control)
            return (hit, view.ControlPositionAt(control, dx, dy));
        if (view.TextPositionAt(dx, dy, hit) is { } text)
            return (text.Node, text.Offset);
        return (hit, 0);
    }

    public static CaretPositionNative CaretPosition(DomRealm dom, Document document, double x, double y)
        => CaretAt(dom, document, x, y) is { } at ? Host.Make(dom, new CaretPositionNative { OffsetNode = at.Node, Offset = at.Offset }, InterfaceIds.CaretPosition) : null;

    /// <summary>
    /// <c>caretRangeFromPoint</c> (WebKit's, kept by Chromium and the editors that read it first): a collapsed range at the
    /// caret position; inside a text control, collapsed before the control, as Chromium gives it.
    /// </summary>
    public static RangeNative CaretRange(DomRealm dom, Document document, double x, double y)
    {
        if (CaretAt(dom, document, x, y) is not { } at)
            return null;
        (Node node, int offset) = at.Node is Element control && FormControl.Of(control) is { IsText: true } && control.Parent is { } parent ? (parent, Tree.Index(control)) : at;
        RangeNative range = RangeImpl.Make(dom, RangeImpl.New(document));
        RangeImpl.setStart(dom, range, node, (uint)offset);
        RangeImpl.collapse(dom, range, true);
        return range;
    }

    /// <summary>Installs <c>caretRangeFromPoint</c> on <c>Document.prototype</c>: no specification's IDL has it.</summary>
    internal static void Install(DomRealm dom)
    {
        JsObject proto = dom.Interfaces[InterfaceIds.Document].Prototype;
        Host.Operation(dom, proto, "caretRangeFromPoint", 2, (t, a) =>
        {
            Document document = t.O is PlatformObject { Native: Document d } ? d : Host.Illegal<Document>("Document");
            RangeNative range = CaretRange(dom, document, Conversions.ToNumber(Idl.Arg(a, 0)), Conversions.ToNumber(Idl.Arg(a, 1)));
            return range == null ? JsValue.Null : new JsValue(range.Wrapper);
        });
    }
}

public static class CaretPositionImpl
{
    public static Node get_offsetNode(DomRealm dom, CaretPositionNative self) => self.OffsetNode;
    public static uint get_offset(DomRealm dom, CaretPositionNative self) => (uint)self.Offset;

    /// <summary>getClientRect (§6): the caret's rectangle, approximated by its node's box (or its element's), with no width.</summary>
    public static DomRectNative getClientRect(DomRealm dom, CaretPositionNative self)
    {
        Element e = self.OffsetNode as Element ?? self.OffsetNode?.Parent as Element;
        if (e == null || Geometry.BoundingBox(dom, e) is not { } box)
            return null;
        return Host.Make(dom, new DomRectNative { X = box.X, Y = box.Y, Width = 0, Height = box.Height }, InterfaceIds.DOMRect);
    }
}
