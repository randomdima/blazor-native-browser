using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>The abstract operations of ECMA-262 §7.2–§7.3 and the operators of §13 that compiled code and built-ins share.</summary>
public static class Operators
{
    // ---- equality

    public static bool SameValue(JsValue a, JsValue b)
    {
        if (a.O is null && b.O is null)
            return a.D.Equals(b.D) && (a.D != 0 || double.IsNegative(a.D) == double.IsNegative(b.D));
        return SameNonNumber(a, b);
    }

    public static bool SameValueZero(JsValue a, JsValue b)
    {
        if (a.O is null && b.O is null)
            return a.D == b.D || double.IsNaN(a.D) && double.IsNaN(b.D);
        return SameNonNumber(a, b);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool StrictEquals(JsValue a, JsValue b)
    {
        if (a.O is null)
            return b.O is null && a.D == b.D;
        return SameNonNumber(a, b);
    }

    static bool SameNonNumber(JsValue a, JsValue b)
    {
        if (ReferenceEquals(a.O, b.O))
            return a.O is not null;
        return a.O is string x && b.O is string y && string.Equals(x, y);
    }

    /// <summary>IsLooselyEqual (§7.2.14).</summary>
    public static bool LooseEquals(JsValue x, JsValue y)
    {
        while (true)
        {
            if (x.O is null && y.O is null)
                return x.D == y.D;
            if (x.IsNullish || y.IsNullish)
                return x.IsNullish && y.IsNullish || IsHtmlDda(x) || IsHtmlDda(y);
            if (SameType(x, y))
                return StrictEquals(x, y);
            if (x.O is null && y.O is string ys)
                return x.D == Conversions.StringToNumber(ys);
            if (x.O is string xs && y.O is null)
                return Conversions.StringToNumber(xs) == y.D;
            if (x.IsBoolean)
            {
                x = new JsValue(Conversions.ToNumber(x));
                continue;
            }
            if (y.IsBoolean)
            {
                y = new JsValue(Conversions.ToNumber(y));
                continue;
            }
            if ((x.O is null || x.O is string || x.O is JsSymbol) && y.O is JsObject)
            {
                y = Conversions.ToPrimitive(y);
                continue;
            }
            if (x.O is JsObject && (y.O is null || y.O is string || y.O is JsSymbol))
            {
                x = Conversions.ToPrimitive(x);
                continue;
            }
            return false;
        }
    }

    /// <summary>Whether two values (neither undefined nor null) have the same language type.</summary>
    static bool SameType(JsValue x, JsValue y) => x.O switch
    {
        null => y.O is null,
        string => y.O is string,
        JsSymbol => y.O is JsSymbol,
        JsObject => y.O is JsObject,
        _ => y.IsBoolean,
    };

    /// <summary>An object with [[IsHTMLDDA]] (Annex B §B.3.6, <c>document.all</c>): falsy, typeof undefined, loosely
    /// equal to null and undefined.</summary>
    public static bool IsHtmlDda(JsValue v) => v.O is JsObject o && o.Shape.HtmlDda;

    public static string TypeOf(JsValue v) => v.O switch
    {
        null => "number",
        string => "string",
        JsSymbol => "symbol",
        JsObject o => o.Shape.HtmlDda ? "undefined" : o.IsCallable ? "function" : "object",
        _ when v.IsUndefined => "undefined",
        _ when v.IsNull => "object",
        _ => "boolean",
    };

    // ---- arithmetic

    public static JsValue Add(JsValue a, JsValue b)
    {
        if (a.O is null && b.O is null)
            return new JsValue(a.D + b.D);
        if (a.O is string sa && b.O is string sb)
            return new JsValue(string.Concat(sa, sb));
        var pa = Conversions.ToPrimitive(a);
        var pb = Conversions.ToPrimitive(b);
        if (pa.O is string || pb.O is string)
            return new JsValue(string.Concat(Conversions.ToString(pa), Conversions.ToString(pb)));
        return new JsValue(Conversions.ToNumber(pa) + Conversions.ToNumber(pb));
    }

    public static double Exponentiate(double b, double e)
    {
        if (double.IsNaN(e))
            return double.NaN;
        if ((b == 1 || b == -1) && double.IsInfinity(e))
            return double.NaN;
        return Math.Pow(b, e);
    }

    /// <summary>IsLessThan (§7.2.13): true, false, or null for undefined (a NaN was involved).</summary>
    public static bool? LessThan(JsValue x, JsValue y, bool leftFirst)
    {
        JsValue px, py;
        if (leftFirst)
        {
            px = Conversions.ToPrimitive(x, Conversions.PreferredType.Number);
            py = Conversions.ToPrimitive(y, Conversions.PreferredType.Number);
        }
        else
        {
            py = Conversions.ToPrimitive(y, Conversions.PreferredType.Number);
            px = Conversions.ToPrimitive(x, Conversions.PreferredType.Number);
        }
        if (px.O is string sx && py.O is string sy)
            return string.CompareOrdinal(sx, sy) < 0;
        double nx = Conversions.ToNumber(px), ny = Conversions.ToNumber(py);
        if (double.IsNaN(nx) || double.IsNaN(ny))
            return null;
        return nx < ny;
    }

    // ---- objects and functions

    public static bool IsCallable(JsValue v) => v.O is JsObject o && o.IsCallable;
    public static bool IsConstructor(JsValue v) => v.O is JsObject o && o.IsConstructor;

    /// <summary>GetV: a property of any value, primitives through their realm's prototypes without a wrapper.</summary>
    public static JsValue GetV(JsValue v, object key)
    {
        if (v.O is JsObject o)
            return o.Get(key, v);
        return GetPrimitive(v, key);
    }

    public static JsValue GetPrimitive(JsValue v, object key)
    {
        if (v.O is string s && key is string k)
        {
            if (k == "length")
                return new JsValue((double)s.Length);
            if (Conversions.TryGetArrayIndex(k, out uint i) && i < (uint)s.Length)
                return new JsValue(s[(int)i].ToString());
        }
        if (v.IsNullish)
            throw JsException.TypeError($"Cannot read properties of {Conversions.ToDisplayString(v)} (reading '{JsFunction.NameFor(key)}')");
        return Realm.Current.PrototypeOfPrimitive(v).Get(key, v);
    }

    /// <summary>GetMethod: null for undefined or null; a TypeError if the value is not callable.</summary>
    public static JsFunction GetMethod(JsValue v, object key)
    {
        var f = GetV(v, key);
        if (f.IsNullish)
            return null;
        if (f.O is JsFunction fn)
            return fn;
        throw JsException.TypeError($"{Conversions.ToDisplayString(f)} is not a function");
    }

    public static JsValue Call(JsValue f, JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        if (f.O is JsFunction fn)
            return fn.Call(thisValue, args);
        throw JsException.TypeError($"{Conversions.ToDisplayString(f)} is not a function");
    }

    public static JsObject Construct(JsValue f, ReadOnlySpan<JsValue> args, JsObject newTarget = null)
    {
        if (f.O is JsFunction fn && fn.IsConstructor)
            return fn.Construct(args, newTarget ?? fn);
        throw JsException.TypeError($"{Conversions.ToDisplayString(f)} is not a constructor");
    }

    /// <summary>InstanceofOperator (§13.10.2).</summary>
    public static bool InstanceOf(JsValue v, JsValue target)
    {
        if (target.O is not JsObject t)
            throw JsException.TypeError("Right-hand side of 'instanceof' is not an object");
        var handler = GetMethod(target, JsSymbol.HasInstance);
        if (handler is not null)
            return Conversions.ToBoolean(handler.Call1(target, v));
        if (!t.IsCallable)
            throw JsException.TypeError("Right-hand side of 'instanceof' is not callable");
        return OrdinaryHasInstance(t, v);
    }

    public static bool OrdinaryHasInstance(JsObject c, JsValue v)
    {
        if (!c.IsCallable)
            return false;
        if (c is BoundFunction bound)
            return InstanceOf(v, new JsValue(bound.Target));
        if (v.O is not JsObject o)
            return false;
        var proto = c.Get("prototype");
        if (proto.O is not JsObject p)
            throw JsException.TypeError("Function has non-object prototype in instanceof check");
        for (o = o.GetPrototypeOf(); o is not null; o = o.GetPrototypeOf())
            if (o == p)
                return true;
        return false;
    }

    public static bool In(JsValue key, JsValue target)
    {
        if (target.O is not JsObject t)
            throw JsException.TypeError("Cannot use 'in' operator to search for a key in a non-object");
        return t.HasProperty(Conversions.ToPropertyKey(key));
    }

    /// <summary>LengthOfArrayLike.</summary>
    public static double LengthOf(JsObject o) => o is JsArray a ? a.Length : Conversions.ToLength(o.Get("length"));

    /// <summary>CreateListFromArrayLike.</summary>
    public static JsValue[] ListFromArrayLike(JsValue v)
    {
        if (v.O is not JsObject o)
            throw JsException.TypeError("CreateListFromArrayLike called on non-object");
        double n = LengthOf(o);
        var list = new JsValue[(int)n];
        for (int i = 0; i < list.Length; i++)
            list[i] = o.Get(Conversions.IndexToString((uint)i));
        return list;
    }

    /// <summary>SpeciesConstructor.</summary>
    public static JsValue SpeciesConstructor(JsObject o, JsValue defaultConstructor)
    {
        var c = o.Get("constructor");
        if (c.IsUndefined)
            return defaultConstructor;
        if (c.O is not JsObject co)
            throw JsException.TypeError("object.constructor is not an object");
        var s = co.Get(JsSymbol.Species);
        if (s.IsNullish)
            return defaultConstructor;
        if (IsConstructor(s))
            return s;
        throw JsException.TypeError("object.constructor[Symbol.species] is not a constructor");
    }
}
