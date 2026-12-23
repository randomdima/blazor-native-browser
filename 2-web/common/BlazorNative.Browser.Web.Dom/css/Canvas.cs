using System.Runtime.CompilerServices;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Canvas;
using BlazorNative.Dom;
using BlazorNative.Layout;
using BlazorNative.Paint;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// The canvas element (HTML §4.12.5, Browser-Plan WP7): its bitmap and its 2D context, over Blazor Native's
/// <c>BlazorNative.Canvas</c> (its Web-Pages-Plan WE23), which rasterises, shows the bitmap in the element and parses the
/// context's colours and fonts. The bindings convert arguments and keep what script reads back; nothing is drawn here.
/// </summary>
public static class HTMLCanvasElementImpl
{
    /// <summary>A canvas's bitmap, made at its size the first time script needs it, and its 2D context once asked for.</summary>
    internal sealed class Surface(CanvasBitmap bitmap)
    {
        public readonly CanvasBitmap Bitmap = bitmap;
        public Context2DNative Context;
    }

    private static readonly ConditionalWeakTable<Element, Surface> Surfaces = new ConditionalWeakTable<Element, Surface>();

    internal static void Forget(Element canvas) => Surfaces.Remove(canvas);

    /// <summary>
    /// The fonts a canvas draws text in when its page is not shown yet (its scripts then run off the UI thread, where the
    /// shown page's port is not to be touched): set by the browser app; null draws no text and measures it empty.
    /// </summary>
    public static Func<ITextPort> FallbackFonts { get; set; }

    internal static Surface SurfaceOf(Element canvas) => Surfaces.GetValue(canvas, static e =>
    {
        (int width, int height) = CanvasBitmap.SizeOf(e);
        var bitmap = new CanvasBitmap(width, height);
        bitmap.Attach(e);
        return new Surface(bitmap);
    });

    public static uint get_width(DomRealm dom, Element self) => Reflection.GetUnsignedLong(self, KnownAtoms.Width, "width", 300, false);
    public static void set_width(DomRealm dom, Element self, uint value) => Reflection.SetUnsignedLong(self, KnownAtoms.Width, "width", value, 300, false);
    public static uint get_height(DomRealm dom, Element self) => Reflection.GetUnsignedLong(self, KnownAtoms.Height, "height", 150, false);
    public static void set_height(DomRealm dom, Element self, uint value) => Reflection.SetUnsignedLong(self, KnownAtoms.Height, "height", value, 150, false);

    /// <summary>
    /// The width or height attribute set, to any value, the same one too (§4.12.5): the bitmap is resized and cleared and
    /// the context's state goes back to its defaults.
    /// </summary>
    internal static void AttributeChanged(Element e, string name)
    {
        if (name is not ("width" or "height") || !Surfaces.TryGetValue(e, out Surface surface))
            return;
        (int width, int height) = CanvasBitmap.SizeOf(e);
        surface.Bitmap.Resize(width, height);
        surface.Context?.Context.ResetState();
    }

    /// <summary>
    /// <c>getContext()</c>: the canvas's one 2D context for "2d", the same each time; null for any other kind (WebGL,
    /// WebGPU and bitmap contexts are not offered), which feature tests read as no support.
    /// </summary>
    public static Context2DNative getContext(DomRealm dom, Element self, string contextId, JsValue options)
    {
        if (contextId != "2d")
            return null;
        Surface surface = SurfaceOf(self);
        if (surface.Context == null)
        {
            var context = new Canvas2D(surface.Bitmap) { Fonts = () => FontsFor(dom, self) };
            surface.Context = Host.Make(dom, new Context2DNative { Canvas = self, Context = context }, InterfaceIds.CanvasRenderingContext2D);
        }
        return surface.Context;
    }

    /// <summary>The shown page's fonts (its <c>@font-face</c> faces too) for a canvas of its document; else the fallback's.</summary>
    private static ITextPort FontsFor(DomRealm dom, Element canvas)
        => dom.Host?.View is { } view && view.Document == canvas.Document ? view.Layout.Text : FallbackFonts?.Invoke();

    /// <summary><c>toDataURL()</c>: the bitmap as a PNG, whatever type is asked for (§4.12.5.3 allows it); "data:," for an empty bitmap.</summary>
    public static string toDataURL(DomRealm dom, Element self, string type, JsValue quality)
        => SurfaceOf(self).Bitmap.EncodePng() is { } png ? "data:image/png;base64," + Convert.ToBase64String(png) : "data:,";

    /// <summary><c>toBlob()</c>: the bitmap as a PNG blob, handed to the callback in a task; null for an empty bitmap.</summary>
    public static void toBlob(DomRealm dom, Element self, JsFunction callback, string type, JsValue quality)
    {
        byte[] png = SurfaceOf(self).Bitmap.EncodePng();
        dom.Host.QueueTask(() =>
        {
            JsValue blob = png == null ? JsValue.Null : new JsValue(Host.Make(dom, new BlobNative { Bytes = png, Type = "image/png" }, InterfaceIds.Blob).Wrapper);
            callback.Call(JsValue.Undefined, [blob]);
        });
    }
}

/// <summary>What the <c>CanvasPath</c> mixin's members draw into: a context's current path or a <c>Path2D</c>.</summary>
public abstract class CanvasPathTarget : DomNative
{
    public abstract CanvasPath Path { get; }
}

/// <summary>A canvas's 2D context: its element and Blazor Native's model of it.</summary>
public sealed class Context2DNative : CanvasPathTarget
{
    public Element Canvas;
    public Canvas2D Context;

    public override CanvasPath Path => Context.Path;
}

public sealed class Path2DNative : CanvasPathTarget
{
    public CanvasPath Value = new CanvasPath();

    public override CanvasPath Path => Value;
}

public sealed class CanvasGradientNative : DomNative
{
    public CanvasGradient Gradient;
}

public sealed class CanvasPatternNative : DomNative
{
    public CanvasPattern Pattern;
}

public sealed class TextMetricsNative : DomNative
{
    public CanvasTextMetrics Metrics;
}

/// <summary>An <c>ImageData</c>: straight RGBA in a Uint8ClampedArray, rows packed.</summary>
public sealed class ImageDataNative : DomNative
{
    public int Width, Height;
    public TypedArrayObject Data;

    public static ImageDataNative Make(DomRealm dom, int width, int height, byte[] pixels = null)
    {
        TypedArrayObject data = pixels == null
            ? TypedArrayObject.Create(dom.Realm, TypedArrayKind.Uint8Clamped, width * height * 4)
            : TypedArrayObject.Create(dom.Realm, TypedArrayKind.Uint8Clamped, ArrayBufferObject.Create(dom.Realm, pixels), 0);
        return Host.Make(dom, new ImageDataNative { Width = width, Height = height, Data = data }, InterfaceIds.ImageData);
    }
}

public static class CanvasGradientImpl
{
    /// <summary><c>addColorStop()</c>: IndexSizeError for an offset outside [0, 1], SyntaxError for text that is not a colour.</summary>
    public static void addColorStop(DomRealm dom, CanvasGradientNative self, double offset, string color)
    {
        if (!(offset >= 0 && offset <= 1))
            throw DomError.IndexSize(dom, $"The provided value ({offset}) is outside the range (0.0, 1.0).");
        if (!CanvasNames.TryParseColor(color, out uint rgba))
            throw DomError.Syntax(dom, $"The value provided ('{color}') could not be parsed as a color.");
        self.Gradient.AddColorStop((float)offset, rgba);
    }
}

public static class CanvasPatternImpl
{
}

public static class TextMetricsImpl
{
    public static double get_width(DomRealm dom, TextMetricsNative self) => self.Metrics.Width;
    public static double get_actualBoundingBoxLeft(DomRealm dom, TextMetricsNative self) => self.Metrics.ActualLeft;
    public static double get_actualBoundingBoxRight(DomRealm dom, TextMetricsNative self) => self.Metrics.ActualRight;
    public static double get_fontBoundingBoxAscent(DomRealm dom, TextMetricsNative self) => self.Metrics.FontAscent;
    public static double get_fontBoundingBoxDescent(DomRealm dom, TextMetricsNative self) => self.Metrics.FontDescent;
    public static double get_actualBoundingBoxAscent(DomRealm dom, TextMetricsNative self) => self.Metrics.ActualAscent;
    public static double get_actualBoundingBoxDescent(DomRealm dom, TextMetricsNative self) => self.Metrics.ActualDescent;
    public static double get_emHeightAscent(DomRealm dom, TextMetricsNative self) => self.Metrics.EmAscent;
    public static double get_emHeightDescent(DomRealm dom, TextMetricsNative self) => self.Metrics.EmDescent;
    public static double get_hangingBaseline(DomRealm dom, TextMetricsNative self) => self.Metrics.Hanging;
    public static double get_alphabeticBaseline(DomRealm dom, TextMetricsNative self) => self.Metrics.Alphabetic;
    public static double get_ideographicBaseline(DomRealm dom, TextMetricsNative self) => self.Metrics.Ideographic;
}

public static class Path2DImpl
{
    /// <summary><c>new Path2D()</c>, a copy of another, or one of SVG path data.</summary>
    public static Path2DNative Construct(DomRealm dom, Union_Path2D_or_DOMString path)
    {
        var native = new Path2DNative();
        if (path.Which == 1)
            native.Value = CanvasPath.FromSvg(path.V1);
        else if (path.V0 is { } other)
            native.Value = other.Value.Copy(Affine.Identity);
        return native;
    }

    public static void addPath(DomRealm dom, Path2DNative self, Path2DNative path, Dict_DOMMatrix2DInit transform)
        => self.Value.AddPath(path.Value, CanvasTransformImpl.Matrix(transform));
}

/// <summary>The <c>CanvasPath</c> mixin (§4.12.5.1.6) on a context's current path or a <c>Path2D</c>.</summary>
public static class CanvasPathImpl
{
    public static void closePath(DomRealm dom, CanvasPathTarget self) => self.Path.ClosePath();
    public static void moveTo(DomRealm dom, CanvasPathTarget self, double x, double y) => self.Path.MoveTo((float)x, (float)y);
    public static void lineTo(DomRealm dom, CanvasPathTarget self, double x, double y) => self.Path.LineTo((float)x, (float)y);

    public static void quadraticCurveTo(DomRealm dom, CanvasPathTarget self, double cpx, double cpy, double x, double y)
        => self.Path.QuadraticCurveTo((float)cpx, (float)cpy, (float)x, (float)y);

    public static void bezierCurveTo(DomRealm dom, CanvasPathTarget self, double cp1x, double cp1y, double cp2x, double cp2y, double x, double y)
        => self.Path.BezierCurveTo((float)cp1x, (float)cp1y, (float)cp2x, (float)cp2y, (float)x, (float)y);

    public static void arcTo(DomRealm dom, CanvasPathTarget self, double x1, double y1, double x2, double y2, double radius)
    {
        if (!self.Path.ArcTo((float)x1, (float)y1, (float)x2, (float)y2, (float)radius))
            throw DomError.IndexSize(dom, $"The radius provided ({radius}) is negative.");
    }

    public static void rect(DomRealm dom, CanvasPathTarget self, double x, double y, double w, double h) => self.Path.Rect((float)x, (float)y, (float)w, (float)h);

    /// <summary>
    /// <c>roundRect()</c>: one to four radii, each a number or a point's x and y, spread over the corners as CSS's
    /// border-radius spreads them; RangeError for another count or a negative radius.
    /// </summary>
    public static void roundRect(DomRealm dom, CanvasPathTarget self, double x, double y, double w, double h, Union_UnrestrictedDouble_or_DOMPointInit_or_SequenceUnrestrictedDoubleOrDOMPointInit radii)
    {
        (float X, float Y) Radius(double number, Dict_DOMPointInit point, bool isPoint)
        {
            (double rx, double ry) = isPoint ? (point.X, point.Y) : (number, number);
            if (!double.IsFinite(rx) || !double.IsFinite(ry))
                return (float.NaN, float.NaN);
            if (rx < 0 || ry < 0)
                throw JsException.RangeError($"Failed to execute 'roundRect': a radius ({(rx < 0 ? rx : ry)}) is negative.");
            return ((float)rx, (float)ry);
        }
        var list = new List<(float X, float Y)>();
        switch (radii.Which)
        {
            case 0:
                list.Add(Radius(radii.V0, null, false));
                break;
            case 1:
                list.Add(Radius(0, radii.V1, true));
                break;
            default:
                foreach (Union_UnrestrictedDouble_or_DOMPointInit r in radii.V2 ?? [])
                    list.Add(Radius(r.V0, r.V1, r.Which == 1));
                break;
        }
        if (list.Count is < 1 or > 4)
            throw JsException.RangeError($"Failed to execute 'roundRect': {list.Count} radii provided; between 1 and 4 are allowed.");
        if (list.Exists(r => float.IsNaN(r.X)))
            return;                                     // a radius not finite: nothing, as for the other arguments
        (float X, float Y)[] corners = list.Count switch
        {
            1 => [list[0], list[0], list[0], list[0]],
            2 => [list[0], list[1], list[0], list[1]],
            3 => [list[0], list[1], list[2], list[1]],
            _ => [list[0], list[1], list[2], list[3]],
        };
        self.Path.RoundRect((float)x, (float)y, (float)w, (float)h, corners);
    }

    public static void arc(DomRealm dom, CanvasPathTarget self, double x, double y, double radius, double startAngle, double endAngle, bool counterclockwise)
    {
        if (!self.Path.Arc((float)x, (float)y, (float)radius, (float)startAngle, (float)endAngle, counterclockwise))
            throw DomError.IndexSize(dom, $"The radius provided ({radius}) is negative.");
    }

    public static void ellipse(DomRealm dom, CanvasPathTarget self, double x, double y, double radiusX, double radiusY, double rotation, double startAngle, double endAngle, bool counterclockwise)
    {
        if (!self.Path.Ellipse((float)x, (float)y, (float)radiusX, (float)radiusY, (float)rotation, (float)startAngle, (float)endAngle, counterclockwise))
            throw DomError.IndexSize(dom, $"The radius provided ({(radiusX < 0 ? radiusX : radiusY)}) is negative.");
    }
}

public static class ImageDataImpl
{
    /// <summary><c>new ImageData(sw, sh)</c>: transparent black; IndexSizeError for a side of 0. The constructor over existing data waits (Tech-Debt W32).</summary>
    public static ImageDataNative Construct(DomRealm dom, uint sw, uint sh, Dict_ImageDataSettings settings)
    {
        if (sw == 0 || sh == 0)
            throw DomError.IndexSize(dom, $"The {(sw == 0 ? "source width" : "source height")} is 0.");
        if ((ulong)sw * sh * 4 > int.MaxValue)
            throw JsException.RangeError("Out of memory at ImageData creation");
        return new ImageDataNative { Width = (int)sw, Height = (int)sh, Data = TypedArrayObject.Create(dom.Realm, TypedArrayKind.Uint8Clamped, (int)(sw * sh * 4)) };
    }

    public static uint get_width(DomRealm dom, ImageDataNative self) => (uint)self.Width;
    public static uint get_height(DomRealm dom, ImageDataNative self) => (uint)self.Height;
    public static Union_Uint8ClampedArray_or_Float16Array get_data(DomRealm dom, ImageDataNative self) => new Union_Uint8ClampedArray_or_Float16Array { Which = 0, V0 = self.Data };
    public static string get_pixelFormat(DomRealm dom, ImageDataNative self) => "rgba-unorm8";
    public static string get_colorSpace(DomRealm dom, ImageDataNative self) => "srgb";
}
