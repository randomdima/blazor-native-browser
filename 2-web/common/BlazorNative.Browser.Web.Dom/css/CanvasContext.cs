using BlazorNative.Browser.JavaScript;
using BlazorNative.Canvas;
using BlazorNative.Dom;
using BlazorNative.Images;
using BlazorNative.Paint;

namespace BlazorNative.Browser.Web.Dom;

// CanvasRenderingContext2D's members (HTML §4.12.5.1), a static class per mixin as the bindings call them, each over
// Blazor Native's Canvas2D. Values script assigns that are not valid are ignored, as the standard says.

public static class CanvasRenderingContext2DImpl
{
    public static Element get_canvas(DomRealm dom, Context2DNative self) => self.Canvas;
}

public static class CanvasSettingsImpl
{
    public static Dict_CanvasRenderingContext2DSettings getContextAttributes(DomRealm dom, Context2DNative self) => new Dict_CanvasRenderingContext2DSettings();
}

public static class CanvasStateImpl
{
    public static void save(DomRealm dom, Context2DNative self) => self.Context.Save();
    public static void restore(DomRealm dom, Context2DNative self) => self.Context.Restore();
    public static void reset(DomRealm dom, Context2DNative self) => self.Context.Reset();
    public static bool isContextLost(DomRealm dom, Context2DNative self) => false;
}

public static class CanvasTransformImpl
{
    public static void scale(DomRealm dom, Context2DNative self, double x, double y) => self.Context.Scale((float)x, (float)y);
    public static void rotate(DomRealm dom, Context2DNative self, double angle) => self.Context.Rotate((float)angle);
    public static void translate(DomRealm dom, Context2DNative self, double x, double y) => self.Context.Translate((float)x, (float)y);

    public static void transform(DomRealm dom, Context2DNative self, double a, double b, double c, double d, double e, double f)
        => self.Context.TransformBy((float)a, (float)b, (float)c, (float)d, (float)e, (float)f);

    public static void setTransform(DomRealm dom, Context2DNative self, double a, double b, double c, double d, double e, double f)
        => self.Context.SetTransform((float)a, (float)b, (float)c, (float)d, (float)e, (float)f);

    public static void setTransform(DomRealm dom, Context2DNative self, Dict_DOMMatrix2DInit transform)
    {
        Affine m = Matrix(transform);
        self.Context.SetTransform(m.A, m.B, m.C, m.D, m.E, m.F);
    }

    public static void resetTransform(DomRealm dom, Context2DNative self) => self.Context.ResetTransform();

    /// <summary>A DOMMatrix2DInit as a transform (Geometry 1 §6.1's validate and fixup, in 2D): each mNN, else its a–f alias, else the identity's.</summary>
    internal static Affine Matrix(Dict_DOMMatrix2DInit init)
    {
        if (init == null)
            return Affine.Identity;
        static float Pick(double? m, double? alias, double fallback, string name)
        {
            if (m is { } x && alias is { } y && !(x == y || double.IsNaN(x) && double.IsNaN(y)))
                throw JsException.TypeError($"Failed to execute 'setTransform': the {name} member and its alias differ.");
            return (float)(m ?? alias ?? fallback);
        }
        return new Affine(Pick(init.M11, init.A, 1, "m11"), Pick(init.M12, init.B, 0, "m12"), Pick(init.M21, init.C, 0, "m21"),
            Pick(init.M22, init.D, 1, "m22"), Pick(init.M41, init.E, 0, "m41"), Pick(init.M42, init.F, 0, "m42"));
    }
}

public static class CanvasCompositingImpl
{
    public static double get_globalAlpha(DomRealm dom, Context2DNative self) => self.Context.GlobalAlpha;
    public static void set_globalAlpha(DomRealm dom, Context2DNative self, double value) => self.Context.GlobalAlpha = (float)value;
    public static string get_globalCompositeOperation(DomRealm dom, Context2DNative self) => CanvasNames.Name(self.Context.GlobalCompositeOperation);

    public static void set_globalCompositeOperation(DomRealm dom, Context2DNative self, string value)
    {
        if (CanvasNames.TryParse(value, out CanvasComposite op))
            self.Context.GlobalCompositeOperation = op;
    }
}

public static class CanvasImageSmoothingImpl
{
    public static bool get_imageSmoothingEnabled(DomRealm dom, Context2DNative self) => self.Context.ImageSmoothingEnabled;
    public static void set_imageSmoothingEnabled(DomRealm dom, Context2DNative self, bool value) => self.Context.ImageSmoothingEnabled = value;
    public static string get_imageSmoothingQuality(DomRealm dom, Context2DNative self) => self.Context.ImageSmoothingQuality;
    public static void set_imageSmoothingQuality(DomRealm dom, Context2DNative self, string value) => self.Context.ImageSmoothingQuality = value;
}

public static class CanvasFillStrokeStylesImpl
{
    public static Union_DOMString_or_CanvasGradient_or_CanvasPattern get_strokeStyle(DomRealm dom, Context2DNative self) => Style(self.Context.StrokeStyle);
    public static Union_DOMString_or_CanvasGradient_or_CanvasPattern get_fillStyle(DomRealm dom, Context2DNative self) => Style(self.Context.FillStyle);

    public static void set_strokeStyle(DomRealm dom, Context2DNative self, Union_DOMString_or_CanvasGradient_or_CanvasPattern value)
        => self.Context.StrokeStyle = Paint(value);

    public static void set_fillStyle(DomRealm dom, Context2DNative self, Union_DOMString_or_CanvasGradient_or_CanvasPattern value)
        => self.Context.FillStyle = Paint(value);

    /// <summary>A colour serialized, or the gradient's or pattern's object.</summary>
    private static Union_DOMString_or_CanvasGradient_or_CanvasPattern Style(CanvasPaint paint) => paint switch
    {
        CanvasGradient gradient => new Union_DOMString_or_CanvasGradient_or_CanvasPattern { Which = 1, V1 = (CanvasGradientNative)gradient.HostData },
        CanvasPattern pattern => new Union_DOMString_or_CanvasGradient_or_CanvasPattern { Which = 2, V2 = (CanvasPatternNative)pattern.HostData },
        CanvasColor color => new Union_DOMString_or_CanvasGradient_or_CanvasPattern { Which = 0, V0 = CanvasNames.Serialize(color.Rgba) },
        _ => new Union_DOMString_or_CanvasGradient_or_CanvasPattern { Which = 0, V0 = "#000000" },
    };

    /// <summary>The paint assigned; null (the context keeps its own) for text that is not a colour.</summary>
    private static CanvasPaint Paint(in Union_DOMString_or_CanvasGradient_or_CanvasPattern value) => value.Which switch
    {
        1 => value.V1.Gradient,
        2 => value.V2.Pattern,
        _ => CanvasNames.TryParseColor(value.V0, out uint rgba) ? new CanvasColor(rgba) : null,
    };

    public static CanvasGradientNative createLinearGradient(DomRealm dom, Context2DNative self, double x0, double y0, double x1, double y1)
        => Gradient(dom, CanvasGradient.Linear((float)x0, (float)y0, (float)x1, (float)y1));

    public static CanvasGradientNative createRadialGradient(DomRealm dom, Context2DNative self, double x0, double y0, double r0, double x1, double y1, double r1)
        => CanvasGradient.Radial((float)x0, (float)y0, (float)r0, (float)x1, (float)y1, (float)r1) is { } radial
            ? Gradient(dom, radial)
            : throw DomError.IndexSize(dom, $"The {(r0 < 0 ? "r0" : "r1")} provided is less than 0.");

    public static CanvasGradientNative createConicGradient(DomRealm dom, Context2DNative self, double startAngle, double x, double y)
        => Gradient(dom, CanvasGradient.Conic((float)startAngle, (float)x, (float)y));

    private static CanvasGradientNative Gradient(DomRealm dom, CanvasGradient gradient)
    {
        CanvasGradientNative native = Host.Make(dom, new CanvasGradientNative { Gradient = gradient }, InterfaceIds.CanvasGradient);
        gradient.HostData = native;
        return native;
    }

    /// <summary>
    /// <c>createPattern()</c>: SyntaxError for a repetition not of the four (null and "" are "repeat"); null for an image
    /// with nothing to draw yet.
    /// </summary>
    public static CanvasPatternNative createPattern(DomRealm dom, Context2DNative self, Union_HTMLImageElement_or_HTMLVideoElement_or_HTMLCanvasElement image, string repetition)
    {
        CanvasRepetition repeat = repetition switch
        {
            "" or "repeat" => CanvasRepetition.Repeat,
            "repeat-x" => CanvasRepetition.RepeatX,
            "repeat-y" => CanvasRepetition.RepeatY,
            "no-repeat" => CanvasRepetition.NoRepeat,
            _ => throw DomError.Syntax(dom, $"The provided type ('{repetition}') is not one of 'repeat', 'no-repeat', 'repeat-x', or 'repeat-y'."),
        };
        if (CanvasDrawImageImpl.Source(dom, image) is not { } source)
            return null;
        var pattern = new CanvasPattern(source, repeat);
        CanvasPatternNative native = Host.Make(dom, new CanvasPatternNative { Pattern = pattern }, InterfaceIds.CanvasPattern);
        pattern.HostData = native;
        return native;
    }
}

/// <summary>Shadows are kept and read back; Blazor Native does not draw them yet (its Tech-Debt E41).</summary>
public static class CanvasShadowStylesImpl
{
    public static double get_shadowOffsetX(DomRealm dom, Context2DNative self) => self.Context.ShadowOffsetX;
    public static void set_shadowOffsetX(DomRealm dom, Context2DNative self, double value) => self.Context.ShadowOffsetX = (float)value;
    public static double get_shadowOffsetY(DomRealm dom, Context2DNative self) => self.Context.ShadowOffsetY;
    public static void set_shadowOffsetY(DomRealm dom, Context2DNative self, double value) => self.Context.ShadowOffsetY = (float)value;
    public static double get_shadowBlur(DomRealm dom, Context2DNative self) => self.Context.ShadowBlur;
    public static void set_shadowBlur(DomRealm dom, Context2DNative self, double value) => self.Context.ShadowBlur = (float)value;
    public static string get_shadowColor(DomRealm dom, Context2DNative self) => CanvasNames.Serialize(self.Context.ShadowColor);

    public static void set_shadowColor(DomRealm dom, Context2DNative self, string value)
    {
        if (CanvasNames.TryParseColor(value, out uint rgba))
            self.Context.ShadowColor = rgba;
    }
}

/// <summary>Filters are kept and read back; Blazor Native does not draw them yet (its Tech-Debt E41).</summary>
public static class CanvasFiltersImpl
{
    public static string get_filter(DomRealm dom, Context2DNative self) => self.Context.Filter;
    public static void set_filter(DomRealm dom, Context2DNative self, string value) => self.Context.Filter = value;
}

public static class CanvasRectImpl
{
    public static void clearRect(DomRealm dom, Context2DNative self, double x, double y, double w, double h) => self.Context.ClearRect((float)x, (float)y, (float)w, (float)h);
    public static void fillRect(DomRealm dom, Context2DNative self, double x, double y, double w, double h) => self.Context.FillRect((float)x, (float)y, (float)w, (float)h);
    public static void strokeRect(DomRealm dom, Context2DNative self, double x, double y, double w, double h) => self.Context.StrokeRect((float)x, (float)y, (float)w, (float)h);
}

public static class CanvasDrawPathImpl
{
    public static void beginPath(DomRealm dom, Context2DNative self) => self.Context.BeginPath();
    public static void fill(DomRealm dom, Context2DNative self, string fillRule) => self.Context.Fill(null, fillRule == "evenodd");
    public static void fill(DomRealm dom, Context2DNative self, Path2DNative path, string fillRule) => self.Context.Fill(path.Value, fillRule == "evenodd");
    public static void stroke(DomRealm dom, Context2DNative self) => self.Context.Stroke();
    public static void stroke(DomRealm dom, Context2DNative self, Path2DNative path) => self.Context.Stroke(path.Value);
    public static void clip(DomRealm dom, Context2DNative self, string fillRule) => self.Context.Clip(null, fillRule == "evenodd");
    public static void clip(DomRealm dom, Context2DNative self, Path2DNative path, string fillRule) => self.Context.Clip(path.Value, fillRule == "evenodd");

    public static bool isPointInPath(DomRealm dom, Context2DNative self, double x, double y, string fillRule)
        => self.Context.IsPointInPath(null, (float)x, (float)y, fillRule == "evenodd");

    public static bool isPointInPath(DomRealm dom, Context2DNative self, Path2DNative path, double x, double y, string fillRule)
        => self.Context.IsPointInPath(path.Value, (float)x, (float)y, fillRule == "evenodd");

    public static bool isPointInStroke(DomRealm dom, Context2DNative self, double x, double y) => self.Context.IsPointInStroke(null, (float)x, (float)y);

    public static bool isPointInStroke(DomRealm dom, Context2DNative self, Path2DNative path, double x, double y)
        => self.Context.IsPointInStroke(path.Value, (float)x, (float)y);
}

public static class CanvasTextImpl
{
    public static void fillText(DomRealm dom, Context2DNative self, string text, double x, double y, double? maxWidth)
        => self.Context.FillText(text, (float)x, (float)y, (float?)maxWidth);

    public static void strokeText(DomRealm dom, Context2DNative self, string text, double x, double y, double? maxWidth)
        => self.Context.StrokeText(text, (float)x, (float)y, (float?)maxWidth);

    public static TextMetricsNative measureText(DomRealm dom, Context2DNative self, string text)
        => Host.Make(dom, new TextMetricsNative { Metrics = self.Context.MeasureText(text) }, InterfaceIds.TextMetrics);
}

public static class CanvasDrawImageImpl
{
    /// <summary>
    /// What a canvas draws from an image argument: an img's decoded pixels (null while it is not available, or in a format
    /// the engine does not decode), or a canvas's bitmap as it is now; InvalidStateError for a broken image or a canvas
    /// with no pixels (§4.12.5.1.14's "check the usability of the image argument"). A video never has a frame (Tech-Debt
    /// W28), so it is always "bad" and draws nothing.
    /// </summary>
    internal static CanvasImageSource Source(DomRealm dom, in Union_HTMLImageElement_or_HTMLVideoElement_or_HTMLCanvasElement image)
    {
        if (image.Which == 1)
            return null;
        if (image.Which == 2)
        {
            CanvasBitmap bitmap = HTMLCanvasElementImpl.SurfaceOf(image.V2).Bitmap;
            if (bitmap.Width == 0 || bitmap.Height == 0)
                throw DomError.InvalidState(dom, "The image argument is a canvas element with a width or height of 0.");
            return CanvasImageSource.From(bitmap);
        }
        if (HTMLImageElementImpl.IsBroken(image.V0))
            throw DomError.InvalidState(dom, "The HTMLImageElement provided is in the 'broken' state.");
        return HTMLImageElementImpl.Decoded(image.V0) is { } decoded ? CanvasImageSource.From(decoded) : null;
    }

    public static void drawImage(DomRealm dom, Context2DNative self, Union_HTMLImageElement_or_HTMLVideoElement_or_HTMLCanvasElement image, double dx, double dy)
    {
        if (Source(dom, image) is { } source)
            self.Context.DrawImage(source, 0, 0, source.Width, source.Height, (float)dx, (float)dy, source.Width, source.Height);
    }

    public static void drawImage(DomRealm dom, Context2DNative self, Union_HTMLImageElement_or_HTMLVideoElement_or_HTMLCanvasElement image, double dx, double dy, double dw, double dh)
    {
        if (Source(dom, image) is { } source)
            self.Context.DrawImage(source, 0, 0, source.Width, source.Height, (float)dx, (float)dy, (float)dw, (float)dh);
    }

    public static void drawImage(DomRealm dom, Context2DNative self, Union_HTMLImageElement_or_HTMLVideoElement_or_HTMLCanvasElement image, double sx, double sy, double sw, double sh, double dx, double dy, double dw, double dh)
    {
        if (Source(dom, image) is { } source)
            self.Context.DrawImage(source, (float)sx, (float)sy, (float)sw, (float)sh, (float)dx, (float)dy, (float)dw, (float)dh);
    }
}

public static class CanvasImageDataImpl
{
    public static ImageDataNative createImageData(DomRealm dom, Context2DNative self, int sw, int sh, Dict_ImageDataSettings settings)
    {
        if (sw == 0 || sh == 0)
            throw DomError.IndexSize(dom, $"The {(sw == 0 ? "source width" : "source height")} is 0.");
        (long width, long height) = (Math.Abs((long)sw), Math.Abs((long)sh));
        if (width * height * 4 > int.MaxValue)
            throw JsException.RangeError("Out of memory at ImageData creation");
        return ImageDataNative.Make(dom, (int)width, (int)height);
    }

    public static ImageDataNative createImageData(DomRealm dom, Context2DNative self, ImageDataNative imagedata) => ImageDataNative.Make(dom, imagedata.Width, imagedata.Height);

    /// <summary><c>getImageData()</c>: the rectangle's pixels as straight RGBA, a negative size taken from the other side; IndexSizeError for a side of 0.</summary>
    public static ImageDataNative getImageData(DomRealm dom, Context2DNative self, int sx, int sy, int sw, int sh, Dict_ImageDataSettings settings)
    {
        if (sw == 0 || sh == 0)
            throw DomError.IndexSize(dom, $"The {(sw == 0 ? "source width" : "source height")} is 0.");
        long x = sx, y = sy, w = sw, h = sh;
        if (w < 0)
            (x, w) = (x + w, -w);
        if (h < 0)
            (y, h) = (y + h, -h);
        if (w * h * 4 > int.MaxValue)
            throw JsException.RangeError("Out of memory at ImageData creation");
        var pixels = new byte[w * h * 4];
        self.Context.Bitmap.GetImageData((int)x, (int)y, (int)w, (int)h, pixels);
        return ImageDataNative.Make(dom, (int)w, (int)h, pixels);
    }

    public static void putImageData(DomRealm dom, Context2DNative self, ImageDataNative imagedata, int dx, int dy)
        => putImageData(dom, self, imagedata, dx, dy, 0, 0, imagedata.Width, imagedata.Height);

    public static void putImageData(DomRealm dom, Context2DNative self, ImageDataNative imagedata, int dx, int dy, int dirtyX, int dirtyY, int dirtyWidth, int dirtyHeight)
    {
        if (imagedata.Data.IsOutOfBounds)
            throw DomError.InvalidState(dom, "The source data has been detached.");
        self.Context.Bitmap.PutImageData(imagedata.Data.Bytes, imagedata.Width, imagedata.Height, dx, dy, dirtyX, dirtyY, dirtyWidth, dirtyHeight);
    }
}

public static class CanvasPathDrawingStylesImpl
{
    public static double get_lineWidth(DomRealm dom, Context2DNative self) => self.Context.LineWidth;
    public static void set_lineWidth(DomRealm dom, Context2DNative self, double value) => self.Context.LineWidth = (float)value;
    public static string get_lineCap(DomRealm dom, Context2DNative self) => self.Context.LineCap switch { CanvasLineCap.Round => "round", CanvasLineCap.Square => "square", _ => "butt" };

    public static void set_lineCap(DomRealm dom, Context2DNative self, string value)
        => self.Context.LineCap = value switch { "round" => CanvasLineCap.Round, "square" => CanvasLineCap.Square, _ => CanvasLineCap.Butt };

    public static string get_lineJoin(DomRealm dom, Context2DNative self) => self.Context.LineJoin switch { CanvasLineJoin.Round => "round", CanvasLineJoin.Bevel => "bevel", _ => "miter" };

    public static void set_lineJoin(DomRealm dom, Context2DNative self, string value)
        => self.Context.LineJoin = value switch { "round" => CanvasLineJoin.Round, "bevel" => CanvasLineJoin.Bevel, _ => CanvasLineJoin.Miter };

    public static double get_miterLimit(DomRealm dom, Context2DNative self) => self.Context.MiterLimit;
    public static void set_miterLimit(DomRealm dom, Context2DNative self, double value) => self.Context.MiterLimit = (float)value;
    public static void setLineDash(DomRealm dom, Context2DNative self, double[] segments) => self.Context.SetLineDash(Array.ConvertAll(segments, s => (float)s));
    public static double[] getLineDash(DomRealm dom, Context2DNative self) => Array.ConvertAll(self.Context.LineDash, s => (double)s);
    public static double get_lineDashOffset(DomRealm dom, Context2DNative self) => self.Context.LineDashOffset;
    public static void set_lineDashOffset(DomRealm dom, Context2DNative self, double value) => self.Context.LineDashOffset = (float)value;
}

public static class CanvasTextDrawingStylesImpl
{
    private static readonly string[] Aligns = ["start", "end", "left", "right", "center"];
    private static readonly string[] Baselines = ["alphabetic", "top", "hanging", "middle", "ideographic", "bottom"];

    public static string get_lang(DomRealm dom, Context2DNative self) => self.Context.Lang;
    public static void set_lang(DomRealm dom, Context2DNative self, string value) => self.Context.Lang = value;
    public static string get_font(DomRealm dom, Context2DNative self) => self.Context.Font.Text;

    public static void set_font(DomRealm dom, Context2DNative self, string value)
    {
        if (CanvasFont.TryParse(value, out CanvasFont font))
            self.Context.Font = font;
    }

    public static string get_textAlign(DomRealm dom, Context2DNative self) => Aligns[(int)self.Context.TextAlign];
    public static void set_textAlign(DomRealm dom, Context2DNative self, string value) => self.Context.TextAlign = (CanvasTextAlign)Array.IndexOf(Aligns, value);
    public static string get_textBaseline(DomRealm dom, Context2DNative self) => Baselines[(int)self.Context.TextBaseline];
    public static void set_textBaseline(DomRealm dom, Context2DNative self, string value) => self.Context.TextBaseline = (CanvasTextBaseline)Array.IndexOf(Baselines, value);
    public static string get_direction(DomRealm dom, Context2DNative self) => self.Context.Direction;
    public static void set_direction(DomRealm dom, Context2DNative self, string value) => self.Context.Direction = value;
    public static string get_letterSpacing(DomRealm dom, Context2DNative self) => self.Context.LetterSpacing;
    public static void set_letterSpacing(DomRealm dom, Context2DNative self, string value) => self.Context.LetterSpacing = value;
    public static string get_fontKerning(DomRealm dom, Context2DNative self) => self.Context.FontKerning;
    public static void set_fontKerning(DomRealm dom, Context2DNative self, string value) => self.Context.FontKerning = value;
    public static string get_fontStretch(DomRealm dom, Context2DNative self) => self.Context.FontStretch;
    public static void set_fontStretch(DomRealm dom, Context2DNative self, string value) => self.Context.FontStretch = value;
    public static string get_fontVariantCaps(DomRealm dom, Context2DNative self) => self.Context.FontVariantCaps;
    public static void set_fontVariantCaps(DomRealm dom, Context2DNative self, string value) => self.Context.FontVariantCaps = value;
    public static string get_textRendering(DomRealm dom, Context2DNative self) => self.Context.TextRendering;
    public static void set_textRendering(DomRealm dom, Context2DNative self, string value) => self.Context.TextRendering = value;
    public static string get_wordSpacing(DomRealm dom, Context2DNative self) => self.Context.WordSpacing;
    public static void set_wordSpacing(DomRealm dom, Context2DNative self, string value) => self.Context.WordSpacing = value;
}
