using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;
using BlazorNative.Images;
using BlazorNative.Paint;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// SVG's geometry for script (SVG 2 §5.14, §8.10; Blazor Native's SVG-Plan SV4): an element's <c>getBBox</c>,
/// <c>getCTM</c> and <c>getScreenCTM</c> from the engine's scene of its outer svg, in the page's view, its layout brought up
/// to date on each read. A page not shown has no geometry: boxes are empty and the matrices null.
/// </summary>
public static class SVGGraphicsElementImpl
{
    private static BlazorNative.DocumentView View(DomRealm dom, Element e) => Geometry.ViewOf(dom) is { } view && view.Document == e.Document ? view : null;

    public static DomRectNative getBBox(DomRealm dom, Element self, Dict_SVGBoundingBoxOptions options)
    {
        var box = View(dom, self) is { } view && view.TryGetSvgBox(self, out var b) ? b : default;
        return Host.Make(dom, new DomRectNative { X = box.X, Y = box.Y, Width = box.Width, Height = box.Height }, InterfaceIds.DOMRect);
    }

    public static DomMatrixNative getCTM(DomRealm dom, Element self) => Matrix(dom, self, screen: false);

    public static DomMatrixNative getScreenCTM(DomRealm dom, Element self) => Matrix(dom, self, screen: true);

    private static DomMatrixNative Matrix(DomRealm dom, Element self, bool screen)
        => View(dom, self) is { } view && view.TryGetSvgMatrix(self, screen, out Affine m) ? DomMatrixNative.Make(dom, m.A, m.B, m.C, m.D, m.E, m.F) : null;
}

public static class SVGElementImpl
{
    /// <summary>The nearest ancestor <c>svg</c> element; null for the outer one (SVG 2 §4.6).</summary>
    public static Element get_ownerSVGElement(DomRealm dom, Element self)
    {
        for (Element e = self.Parent as Element; e is { Namespace: ElementNamespace.Svg }; e = e.Parent as Element)
        {
            if (e.Document.Atoms.Name(e.Tag) == "svg")
                return e;
        }
        return null;
    }

    /// <summary>The element that gives this one its viewport: the nearest ancestor <c>svg</c> (no <c>symbol</c> is instanced yet).</summary>
    public static Element get_viewportElement(DomRealm dom, Element self) => get_ownerSVGElement(dom, self);
}

public static class SVGSVGElementImpl
{
    public static DomPointNative createSVGPoint(DomRealm dom, Element self) => Host.Make(dom, new DomPointNative(), InterfaceIds.DOMPoint);

    public static DomMatrixNative createSVGMatrix(DomRealm dom, Element self) => DomMatrixNative.Make(dom, 1, 0, 0, 1, 0, 0);

    public static DomRectNative createSVGRect(DomRealm dom, Element self) => Host.Make(dom, new DomRectNative(), InterfaceIds.DOMRect);
}

/// <summary>A point of Geometry Interfaces 1 §4: x, y, z and w, w 1 by default.</summary>
public sealed class DomPointNative : DomNative
{
    public double X, Y, Z, W = 1;
}

public static class DOMPointReadOnlyImpl
{
    public static DomPointNative Construct(DomRealm dom, double x, double y, double z, double w) => new DomPointNative { X = x, Y = y, Z = z, W = w };
    public static double get_x(DomRealm dom, DomPointNative self) => self.X;
    public static double get_y(DomRealm dom, DomPointNative self) => self.Y;
    public static double get_z(DomRealm dom, DomPointNative self) => self.Z;
    public static double get_w(DomRealm dom, DomPointNative self) => self.W;

    /// <summary>The point through the matrix (§4's transform a point with a matrix), 2D as every matrix here is.</summary>
    public static DomPointNative matrixTransform(DomRealm dom, DomPointNative self, Dict_DOMMatrixInit matrix)
        => DomMatrixNative.From(matrix).Apply(dom, self.X, self.Y, self.Z, self.W);

    public static JsObject toJSON(DomRealm dom, DomPointNative self)
    {
        JsObject o = dom.Realm.NewObject();
        foreach ((string name, double value) in (ReadOnlySpan<(string, double)>)[("x", self.X), ("y", self.Y), ("z", self.Z), ("w", self.W)])
            o.CreateDataProperty(name, value);
        return o;
    }
}

public static class DOMPointImpl
{
    public static DomPointNative Construct(DomRealm dom, double x, double y, double z, double w) => new DomPointNative { X = x, Y = y, Z = z, W = w };
    public static double get_x(DomRealm dom, DomPointNative self) => self.X;
    public static void set_x(DomRealm dom, DomPointNative self, double value) => self.X = value;
    public static double get_y(DomRealm dom, DomPointNative self) => self.Y;
    public static void set_y(DomRealm dom, DomPointNative self, double value) => self.Y = value;
    public static double get_z(DomRealm dom, DomPointNative self) => self.Z;
    public static void set_z(DomRealm dom, DomPointNative self, double value) => self.Z = value;
    public static double get_w(DomRealm dom, DomPointNative self) => self.W;
    public static void set_w(DomRealm dom, DomPointNative self, double value) => self.W = value;
}

/// <summary>
/// A matrix of Geometry Interfaces 1 §6, in 2D only (SVG's <c>SVGMatrix</c> is this interface): a, b, c, d, e and f, the
/// same as m11, m12, m21, m22, m41 and m42. A 3D component, a 3D operation or a CSS transform string is not taken.
/// </summary>
public sealed class DomMatrixNative : DomNative
{
    public double A = 1, B, C, D = 1, E, F;

    internal static DomMatrixNative Make(DomRealm dom, double a, double b, double c, double d, double e, double f)
        => Host.Make(dom, new DomMatrixNative { A = a, B = b, C = c, D = d, E = e, F = f }, InterfaceIds.DOMMatrix);

    internal DomMatrixNative Copy(DomRealm dom) => Make(dom, A, B, C, D, E, F);

    /// <summary>A dictionary's matrix after §6.1's validate and fixup for 2D: a member and its m alias must agree.</summary>
    internal static DomMatrixNative From(Dict_DOMMatrix2DInit init)
    {
        static double Pick(double? letter, double? m, double fallback, string name)
        {
            if (letter is double l && m is double v && !(l == v || double.IsNaN(l) && double.IsNaN(v)))
                throw JsException.TypeError($"the matrix's {name} and its alias disagree");
            return m ?? letter ?? fallback;
        }
        return new DomMatrixNative
        {
            A = Pick(init.A, init.M11, 1, "a"), B = Pick(init.B, init.M12, 0, "b"), C = Pick(init.C, init.M21, 0, "c"),
            D = Pick(init.D, init.M22, 1, "d"), E = Pick(init.E, init.M41, 0, "e"), F = Pick(init.F, init.M42, 0, "f"),
        };
    }

    /// <summary><paramref name="other"/> × this (post-multiplied: this transform applied first, as §6's multiply does).</summary>
    internal void PostMultiply(DomMatrixNative o)
        => (A, B, C, D, E, F) = (A * o.A + C * o.B, B * o.A + D * o.B, A * o.C + C * o.D, B * o.C + D * o.D, A * o.E + C * o.F + E, B * o.E + D * o.F + F);

    internal void PreMultiply(DomMatrixNative o)
        => (A, B, C, D, E, F) = (o.A * A + o.C * B, o.B * A + o.D * B, o.A * C + o.C * D, o.B * C + o.D * D, o.A * E + o.C * F + o.E, o.B * E + o.D * F + o.F);

    internal void Invert()
    {
        double det = A * D - B * C;
        if (det == 0 || !double.IsFinite(det))
        {
            (A, B, C, D, E, F) = (double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN);
            return;
        }
        (A, B, C, D, E, F) = (D / det, -B / det, -C / det, A / det, (C * F - D * E) / det, (B * E - A * F) / det);
    }

    internal DomPointNative Apply(DomRealm dom, double x, double y, double z, double w)
        => Host.Make(dom, new DomPointNative { X = A * x + C * y + E * w, Y = B * x + D * y + F * w, Z = z, W = w }, InterfaceIds.DOMPoint);

    internal static DomMatrixNative Translation(double x, double y) => new DomMatrixNative { E = x, F = y };

    internal static DomMatrixNative Scaling(double x, double y, double originX, double originY)
        => new DomMatrixNative { A = x, D = y, E = originX - x * originX, F = originY - y * originY };

    /// <summary>§6.4's rotate(rotX, rotY, rotZ): a lone angle turns about z; only a turn about z alone is 2D.</summary>
    internal static DomMatrixNative Rotation(double rotX, double? rotY, double? rotZ)
    {
        if (rotY == null && rotZ == null)
            return Rotation(rotX);
        if (rotX != 0 || (rotY ?? 0) != 0)
            throw JsException.TypeError("a 3D rotation is not supported");
        return Rotation(rotZ ?? 0);
    }

    internal static DomMatrixNative Rotation(double degrees)
    {
        double r = degrees * Math.PI / 180, cos = Math.Cos(r), sin = Math.Sin(r);
        return new DomMatrixNative { A = cos, B = sin, C = -sin, D = cos };
    }

    internal static DomMatrixNative Skewing(double x, double y) => new DomMatrixNative { C = Math.Tan(x * Math.PI / 180), B = Math.Tan(y * Math.PI / 180) };

    internal static DomMatrixNative FromSequence(Union_DOMString_or_SequenceUnrestrictedDouble init)
    {
        if (init.Which == 1)
        {
            double[] v = init.V1;
            if (v.Length == 6)
                return new DomMatrixNative { A = v[0], B = v[1], C = v[2], D = v[3], E = v[4], F = v[5] };
            if (v.Length == 16 && v[2] == 0 && v[3] == 0 && v[6] == 0 && v[7] == 0 && v[8] == 0 && v[9] == 0 && v[10] == 1 && v[11] == 0 && v[14] == 0 && v[15] == 1)
                return new DomMatrixNative { A = v[0], B = v[1], C = v[4], D = v[5], E = v[12], F = v[13] };
            throw JsException.TypeError(v.Length == 16 ? "a 3D matrix is not supported" : $"a matrix takes 6 or 16 numbers, not {v.Length}");
        }
        if (init.Which == 0 && !string.IsNullOrWhiteSpace(init.V0) && init.V0.Trim() != "none")
            throw JsException.TypeError("a matrix from a CSS transform string is not supported");
        return new DomMatrixNative();
    }
}

public static class DOMMatrixReadOnlyImpl
{
    public static DomMatrixNative Construct(DomRealm dom, Union_DOMString_or_SequenceUnrestrictedDouble init) => DomMatrixNative.FromSequence(init);
    public static double get_a(DomRealm dom, DomMatrixNative self) => self.A;
    public static double get_b(DomRealm dom, DomMatrixNative self) => self.B;
    public static double get_c(DomRealm dom, DomMatrixNative self) => self.C;
    public static double get_d(DomRealm dom, DomMatrixNative self) => self.D;
    public static double get_e(DomRealm dom, DomMatrixNative self) => self.E;
    public static double get_f(DomRealm dom, DomMatrixNative self) => self.F;
    public static double get_m11(DomRealm dom, DomMatrixNative self) => self.A;
    public static double get_m12(DomRealm dom, DomMatrixNative self) => self.B;
    public static double get_m21(DomRealm dom, DomMatrixNative self) => self.C;
    public static double get_m22(DomRealm dom, DomMatrixNative self) => self.D;
    public static double get_m41(DomRealm dom, DomMatrixNative self) => self.E;
    public static double get_m42(DomRealm dom, DomMatrixNative self) => self.F;
    public static bool get_is2D(DomRealm dom, DomMatrixNative self) => true;
    public static bool get_isIdentity(DomRealm dom, DomMatrixNative self) => self is { A: 1, B: 0, C: 0, D: 1, E: 0, F: 0 };

    private static DomMatrixNative Then(DomRealm dom, DomMatrixNative self, DomMatrixNative other)
    {
        DomMatrixNative result = self.Copy(dom);
        result.PostMultiply(other);
        return result;
    }

    public static DomMatrixNative translate(DomRealm dom, DomMatrixNative self, double tx, double ty, double tz)
        => tz == 0 ? Then(dom, self, DomMatrixNative.Translation(tx, ty)) : throw JsException.TypeError("a 3D translation is not supported");

    public static DomMatrixNative scale(DomRealm dom, DomMatrixNative self, double scaleX, double? scaleY, double scaleZ, double originX, double originY, double originZ)
        => scaleZ == 1 && originZ == 0 ? Then(dom, self, DomMatrixNative.Scaling(scaleX, scaleY ?? scaleX, originX, originY)) : throw JsException.TypeError("a 3D scale is not supported");

    public static DomMatrixNative rotate(DomRealm dom, DomMatrixNative self, double rotX, double? rotY, double? rotZ)
        => Then(dom, self, DomMatrixNative.Rotation(rotX, rotY, rotZ));

    public static DomMatrixNative skewX(DomRealm dom, DomMatrixNative self, double sx) => Then(dom, self, DomMatrixNative.Skewing(sx, 0));
    public static DomMatrixNative skewY(DomRealm dom, DomMatrixNative self, double sy) => Then(dom, self, DomMatrixNative.Skewing(0, sy));
    public static DomMatrixNative multiply(DomRealm dom, DomMatrixNative self, Dict_DOMMatrixInit other) => Then(dom, self, DomMatrixNative.From(other));
    public static DomMatrixNative flipX(DomRealm dom, DomMatrixNative self) => Then(dom, self, new DomMatrixNative { A = -1 });
    public static DomMatrixNative flipY(DomRealm dom, DomMatrixNative self) => Then(dom, self, new DomMatrixNative { D = -1 });

    public static DomMatrixNative inverse(DomRealm dom, DomMatrixNative self)
    {
        DomMatrixNative result = self.Copy(dom);
        result.Invert();
        return result;
    }

    public static DomPointNative transformPoint(DomRealm dom, DomMatrixNative self, Dict_DOMPointInit point) => self.Apply(dom, point.X, point.Y, point.Z, point.W);

    public static JsObject toJSON(DomRealm dom, DomMatrixNative self)
    {
        JsObject o = dom.Realm.NewObject();
        foreach ((string name, double value) in (ReadOnlySpan<(string, double)>)[("a", self.A), ("b", self.B), ("c", self.C), ("d", self.D), ("e", self.E), ("f", self.F),
                     ("m11", self.A), ("m12", self.B), ("m13", 0), ("m14", 0), ("m21", self.C), ("m22", self.D), ("m23", 0), ("m24", 0),
                     ("m31", 0), ("m32", 0), ("m33", 1), ("m34", 0), ("m41", self.E), ("m42", self.F), ("m43", 0), ("m44", 1)])
            o.CreateDataProperty(name, value);
        o.CreateDataProperty("is2D", true);
        o.CreateDataProperty("isIdentity", get_isIdentity(dom, self));
        return o;
    }
}

public static class DOMMatrixImpl
{
    public static DomMatrixNative Construct(DomRealm dom, Union_DOMString_or_SequenceUnrestrictedDouble init) => DomMatrixNative.FromSequence(init);
    public static double get_a(DomRealm dom, DomMatrixNative self) => self.A;
    public static void set_a(DomRealm dom, DomMatrixNative self, double value) => self.A = value;
    public static double get_b(DomRealm dom, DomMatrixNative self) => self.B;
    public static void set_b(DomRealm dom, DomMatrixNative self, double value) => self.B = value;
    public static double get_c(DomRealm dom, DomMatrixNative self) => self.C;
    public static void set_c(DomRealm dom, DomMatrixNative self, double value) => self.C = value;
    public static double get_d(DomRealm dom, DomMatrixNative self) => self.D;
    public static void set_d(DomRealm dom, DomMatrixNative self, double value) => self.D = value;
    public static double get_e(DomRealm dom, DomMatrixNative self) => self.E;
    public static void set_e(DomRealm dom, DomMatrixNative self, double value) => self.E = value;
    public static double get_f(DomRealm dom, DomMatrixNative self) => self.F;
    public static void set_f(DomRealm dom, DomMatrixNative self, double value) => self.F = value;
    public static double get_m11(DomRealm dom, DomMatrixNative self) => self.A;
    public static void set_m11(DomRealm dom, DomMatrixNative self, double value) => self.A = value;
    public static double get_m12(DomRealm dom, DomMatrixNative self) => self.B;
    public static void set_m12(DomRealm dom, DomMatrixNative self, double value) => self.B = value;
    public static double get_m21(DomRealm dom, DomMatrixNative self) => self.C;
    public static void set_m21(DomRealm dom, DomMatrixNative self, double value) => self.C = value;
    public static double get_m22(DomRealm dom, DomMatrixNative self) => self.D;
    public static void set_m22(DomRealm dom, DomMatrixNative self, double value) => self.D = value;
    public static double get_m41(DomRealm dom, DomMatrixNative self) => self.E;
    public static void set_m41(DomRealm dom, DomMatrixNative self, double value) => self.E = value;
    public static double get_m42(DomRealm dom, DomMatrixNative self) => self.F;
    public static void set_m42(DomRealm dom, DomMatrixNative self, double value) => self.F = value;

    private static DomMatrixNative Self(DomMatrixNative self, DomMatrixNative other)
    {
        self.PostMultiply(other);
        return self;
    }

    public static DomMatrixNative multiplySelf(DomRealm dom, DomMatrixNative self, Dict_DOMMatrixInit other) => Self(self, DomMatrixNative.From(other));

    public static DomMatrixNative preMultiplySelf(DomRealm dom, DomMatrixNative self, Dict_DOMMatrixInit other)
    {
        self.PreMultiply(DomMatrixNative.From(other));
        return self;
    }

    public static DomMatrixNative translateSelf(DomRealm dom, DomMatrixNative self, double tx, double ty, double tz)
        => tz == 0 ? Self(self, DomMatrixNative.Translation(tx, ty)) : throw JsException.TypeError("a 3D translation is not supported");

    public static DomMatrixNative scaleSelf(DomRealm dom, DomMatrixNative self, double scaleX, double? scaleY, double scaleZ, double originX, double originY, double originZ)
        => scaleZ == 1 && originZ == 0 ? Self(self, DomMatrixNative.Scaling(scaleX, scaleY ?? scaleX, originX, originY)) : throw JsException.TypeError("a 3D scale is not supported");

    public static DomMatrixNative rotateSelf(DomRealm dom, DomMatrixNative self, double rotX, double? rotY, double? rotZ)
        => Self(self, DomMatrixNative.Rotation(rotX, rotY, rotZ));

    public static DomMatrixNative skewXSelf(DomRealm dom, DomMatrixNative self, double sx) => Self(self, DomMatrixNative.Skewing(sx, 0));
    public static DomMatrixNative skewYSelf(DomRealm dom, DomMatrixNative self, double sy) => Self(self, DomMatrixNative.Skewing(0, sy));

    public static DomMatrixNative invertSelf(DomRealm dom, DomMatrixNative self)
    {
        self.Invert();
        return self;
    }
}
