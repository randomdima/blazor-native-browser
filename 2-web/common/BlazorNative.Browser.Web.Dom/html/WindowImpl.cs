using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// The window's bound members (HTML §7.2, CSSOM View §4): <c>document</c>, the viewport's size and scroll position,
/// <c>getComputedStyle</c>, <c>event</c>, its event handlers. The rest of the window (timers, <c>console</c>,
/// <c>location</c>, <c>navigator</c>) is the scripting slice's.
/// </summary>
public static partial class WindowImpl
{
    /// <summary>The window's prototype chain (Web IDL §3.7.2): the global object inherits Window.prototype, then EventTarget's.</summary>
    internal static void Install(DomRealm dom) => dom.Global.SetPrototypeOf(dom.Interfaces[dom.IsWorker ? InterfaceIds.DedicatedWorkerGlobalScope : InterfaceIds.Window].Prototype);

    private static BlazorNative.DocumentView View(DomRealm dom) => dom.Host?.View;

    public static Document get_document(DomRealm dom, JsObject self) => dom.Host?.Document;

    public static LocationNative get_location(DomRealm dom, JsObject self) => dom.Location ??= Host.Make(dom, new LocationNative(), InterfaceIds.Location);
    public static HistoryNative get_history(DomRealm dom, JsObject self) => dom.History ??= Host.Make(dom, new HistoryNative(), InterfaceIds.History);

    public static CssStyleDeclarationNative getComputedStyle(DomRealm dom, JsObject self, Element element, string pseudo)
    {
        View(dom)?.EnsureLayout();
        return Host.Make(dom, new CssStyleDeclarationNative(element, computed: true), InterfaceIds.CSSStyleProperties);
    }

    private static int Css(DomRealm dom, int units) => View(dom) is { } v ? (int)Math.Round(units / (float)BlazorNative.Layout.LayoutUnits.PerPixel / v.DeviceScale) : 0;

    public static int get_innerWidth(DomRealm dom, JsObject self) => View(dom) is { } v ? Css(dom, v.Layout.ViewportWidth) : 0;
    public static int get_innerHeight(DomRealm dom, JsObject self) => View(dom) is { } v ? Css(dom, v.Layout.ViewportHeight) : 0;
    public static double get_scrollX(DomRealm dom, JsObject self) => Geometry.ScrollOf(dom).X;
    public static double get_scrollY(DomRealm dom, JsObject self) => Geometry.ScrollOf(dom).Y;
    public static double get_pageXOffset(DomRealm dom, JsObject self) => get_scrollX(dom, self);
    public static double get_pageYOffset(DomRealm dom, JsObject self) => get_scrollY(dom, self);
    public static double get_devicePixelRatio(DomRealm dom, JsObject self) => View(dom)?.DeviceScale ?? 1;

    private static Element Root(DomRealm dom) => dom.Host?.Document?.DocumentElement;

    internal static void ScrollNow(DomRealm dom, JsObject self, Dict_ScrollToOptions options)
    {
        if (Root(dom) is { } root)
            Geometry.ScrollTo(dom, root, options.Left, options.Top);
    }

    internal static void ScrollNow(DomRealm dom, JsObject self, double x, double y)
    {
        if (Root(dom) is { } root)
            Geometry.ScrollTo(dom, root, x, y);
    }

    internal static void ScrollToNow(DomRealm dom, JsObject self, Dict_ScrollToOptions options) => ScrollNow(dom, self, options);
    internal static void ScrollToNow(DomRealm dom, JsObject self, double x, double y) => ScrollNow(dom, self, x, y);

    internal static void ScrollByNow(DomRealm dom, JsObject self, Dict_ScrollToOptions options)
    {
        (double x, double y) = Geometry.ScrollOf(dom);
        ScrollNow(dom, self, x + (options.Left ?? 0), y + (options.Top ?? 0));
    }

    internal static void ScrollByNow(DomRealm dom, JsObject self, double x, double y)
    {
        (double sx, double sy) = Geometry.ScrollOf(dom);
        ScrollNow(dom, self, sx + x, sy + y);
    }

    public static JsValue get_event(DomRealm dom, JsObject self) => dom.CurrentEvent;

    public static string get_name(DomRealm dom, JsObject self) => dom.WindowName;
    public static void set_name(DomRealm dom, JsObject self, string value) => dom.WindowName = value;
    public static uint get_length(DomRealm dom, JsObject self) => (uint)(dom.Host?.Frames?.Count ?? 0);

    /// <summary>frameElement (§7.2.2.1): the container, null for a top-level page or one whose parent is of another origin.</summary>
    public static Element get_frameElement(DomRealm dom, JsObject self)
        => dom.Host?.Frames is { FrameElement: { } frame, Parent: { } parent } && MessagePortImpl.OriginOf(parent) == MessagePortImpl.OriginOf(DomRealm.Of(Realm.CurrentOrNull) ?? dom) ? frame : null;
    public static JsValue get_opener(DomRealm dom, JsObject self) => JsValue.Null;

    public static void set_opener(DomRealm dom, JsObject self, JsValue value)
    {
    }

    public static bool get_closed(DomRealm dom, JsObject self) => false;

    public static void focus(DomRealm dom, JsObject self)
    {
    }

    public static void blur(DomRealm dom, JsObject self)
    {
    }

    // CSSOM View's scrolls return a promise of their ScrollResult; scrolling is instant here, so it is settled at once.
    public static JsValue scroll(DomRealm dom, JsObject self, Dict_ScrollToOptions options) => Geometry.Scrolled(dom, () => ScrollNow(dom, self, options));
    public static JsValue scroll(DomRealm dom, JsObject self, double x, double y) => Geometry.Scrolled(dom, () => ScrollNow(dom, self, x, y));
    public static JsValue scrollTo(DomRealm dom, JsObject self, Dict_ScrollToOptions options) => Geometry.Scrolled(dom, () => ScrollToNow(dom, self, options));
    public static JsValue scrollTo(DomRealm dom, JsObject self, double x, double y) => Geometry.Scrolled(dom, () => ScrollToNow(dom, self, x, y));
    public static JsValue scrollBy(DomRealm dom, JsObject self, Dict_ScrollToOptions options) => Geometry.Scrolled(dom, () => ScrollByNow(dom, self, options));
    public static JsValue scrollBy(DomRealm dom, JsObject self, double x, double y) => Geometry.Scrolled(dom, () => ScrollByNow(dom, self, x, y));

    public static SelectionNative getSelection(DomRealm dom, JsObject self) => dom.Host?.Document is { } document ? SelectionNative.Of(dom, document) : null;

    // The simple dialogs (HTML §8.8.1): no dialog is drawn; the message goes to the console, and the answers are a
    // person's dismissal (confirm false, prompt null), so a page waiting on one goes on (Tech-Debt W30).
    public static void alert(DomRealm dom, JsObject self) => alert(dom, self, "");
    public static void alert(DomRealm dom, JsObject self, string message) => dom.Host?.Warn("alert: " + message);

    public static bool confirm(DomRealm dom, JsObject self, string message)
    {
        dom.Host?.Warn("confirm (answered no): " + message);
        return false;
    }

    public static string prompt(DomRealm dom, JsObject self, string message, string defaultValue)
    {
        dom.Host?.Warn("prompt (dismissed): " + message);
        return null;
    }

    public static void print(DomRealm dom, JsObject self)
    {
    }

    public static ScreenNative get_screen(DomRealm dom, JsObject self) => dom.Screen ??= Host.Make(dom, new ScreenNative(), InterfaceIds.Screen);

    // The window is the whole screen: no frame, at the screen's origin (CSSOM View §4).
    public static int get_outerWidth(DomRealm dom, JsObject self) => get_innerWidth(dom, self);
    public static int get_outerHeight(DomRealm dom, JsObject self) => get_innerHeight(dom, self);
    public static int get_screenX(DomRealm dom, JsObject self) => 0;
    public static int get_screenY(DomRealm dom, JsObject self) => 0;
    public static int get_screenLeft(DomRealm dom, JsObject self) => 0;
    public static int get_screenTop(DomRealm dom, JsObject self) => 0;
}

/// <summary>The window's <c>screen</c> (CSSOM View §4.3): the view's size in CSS px (1280 × 800 for a page not shown), 24-bit colour.</summary>
public sealed class ScreenNative : DomNative
{
}

public static class ScreenImpl
{
    public static int get_width(DomRealm dom, ScreenNative self) => WindowImpl.get_innerWidth(dom, dom.Global) is > 0 and var w ? w : 1280;
    public static int get_height(DomRealm dom, ScreenNative self) => WindowImpl.get_innerHeight(dom, dom.Global) is > 0 and var h ? h : 800;
    public static int get_availWidth(DomRealm dom, ScreenNative self) => get_width(dom, self);
    public static int get_availHeight(DomRealm dom, ScreenNative self) => get_height(dom, self);
    public static uint get_colorDepth(DomRealm dom, ScreenNative self) => 24;
    public static uint get_pixelDepth(DomRealm dom, ScreenNative self) => 24;
}

/// <summary>SVG's <c>SVGAnimatedString</c> (SVG 2 §4.4): bound so that pages' checks of an SVG element's <c>className</c> find the interface; no element gives one yet (SVG's DOM is not bound).</summary>
public sealed class SvgAnimatedStringNative : DomNative
{
    public string Value = "";
}

public static class SVGAnimatedStringImpl
{
    public static string get_baseVal(DomRealm dom, SvgAnimatedStringNative self) => self.Value;
    public static void set_baseVal(DomRealm dom, SvgAnimatedStringNative self, string value) => self.Value = value;
    public static string get_animVal(DomRealm dom, SvgAnimatedStringNative self) => self.Value;
}
