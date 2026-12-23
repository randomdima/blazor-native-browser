using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Operators for compiled code: numbers inline, everything else out of line.</summary>
public static partial class Op
{
    /// <summary>A run of an environment's <c>var</c> slots set to undefined at its scope's entry: one call where a module
    /// wrapper's thousands of vars took a store each (YouTube's app: 300 KB of IL before its first statement).</summary>
    public static void FillUndefined(JsValue[] environment, int start, int count) => environment.AsSpan(start, count).Fill(JsValue.Undefined);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue Add(JsValue a, JsValue b)
    {
        if (a.O is null && b.O is null)
            return new JsValue(a.D + b.D);
        return AddSlow(a, b);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static JsValue AddSlow(JsValue a, JsValue b) => Operators.Add(a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ToNumber(JsValue v) => v.O is null ? v.D : Conversions.ToNumberSlow(v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue ToNumeric(JsValue v) => v.O is null ? v : new JsValue(Conversions.ToNumberSlow(v));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ToInt32(JsValue v) => v.O is null ? Conversions.DoubleToInt32(v.D) : Conversions.ToInt32(v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool ToBoolean(JsValue v) => Conversions.ToBoolean(v);

    public static double Mod(double a, double b) => a % b;

    public static double Pow(double a, double b) => Operators.Exponentiate(a, b);

    /// <summary><c>&gt;&gt;&gt;</c>: the result as a double, as it may exceed int.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double UnsignedShiftRight(int a, int b) => (double)((uint)a >> (b & 31));

    // ---- comparisons: numbers inline

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool LessThan(JsValue a, JsValue b) => a.O is null && b.O is null ? a.D < b.D : Operators.LessThan(a, b, true) == true;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool GreaterThan(JsValue a, JsValue b) => a.O is null && b.O is null ? a.D > b.D : Operators.LessThan(b, a, false) == true;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool LessThanOrEqual(JsValue a, JsValue b) => a.O is null && b.O is null ? a.D <= b.D : Operators.LessThan(b, a, false) == false;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool GreaterThanOrEqual(JsValue a, JsValue b) => a.O is null && b.O is null ? a.D >= b.D : Operators.LessThan(a, b, true) == false;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool StrictEquals(JsValue a, JsValue b) => Operators.StrictEquals(a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool LooseEquals(JsValue a, JsValue b) => a.O is null && b.O is null ? a.D == b.D : Operators.LooseEquals(a, b);

    public static JsValue TypeOf(JsValue v) => new(Operators.TypeOf(v));

    /// <summary><c>typeof</c> as <see cref="Operators.TypeTag"/>'s number: compiled code compares typeofs with each other
    /// and with string literals without making or comparing strings (JS6).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int TypeTag(JsValue v) => Operators.TypeTag(v);

    public static bool InstanceOf(JsValue v, JsValue target) => Operators.InstanceOf(v, target);

    public static bool In(JsValue key, JsValue target) => Operators.In(key, target);

    /// <summary><c>#x in obj</c>.</summary>
    public static bool HasPrivate(PrivateName name, JsValue target)
    {
        if (target.O is not JsObject o)
            throw JsException.TypeError("Cannot use 'in' operator to search for a private field in a non-object");
        return o.FindPrivate(name) >= 0;
    }

    /// <summary>An operand of a string concatenation (<c>+</c> with a string on one side): ToString(ToPrimitive(v)), the
    /// hint the default one, so an object's <c>valueOf</c> comes before its <c>toString</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string ConcatPart(JsValue v) => v.O as string ?? ConcatPartSlow(v);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string ConcatPartSlow(JsValue v) => Conversions.ToString(Conversions.ToPrimitive(v));

    /// <summary>A template literal's substitution.</summary>
    public static string TemplateString(JsValue v) => v.O as string ?? Conversions.ToString(v);

    public static string Concat(string a, string b) => string.Concat(a, b);

    public static string Concat3(string a, string b, string c) => string.Concat(a, b, c);

    public static string Concat4(string a, string b, string c, string d) => string.Concat(a, b, c, d);

    public static string ConcatParts(string[] parts) => string.Concat(parts);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsNullish(JsValue v) => v.IsNullish;

    /// <summary><c>x == null</c>: null, undefined, or an [[IsHTMLDDA]] object (Annex B §B.3.6.2).</summary>
    public static bool LooselyNullish(JsValue v) => v.IsNullish || v.O is JsObject o && o.Shape.HtmlDda;

    /// <summary>A regular expression literal's evaluation: a new RegExp over the program its site keeps.</summary>
    public static JsValue RegExpLiteral(RegExpSite site, Realm realm) => RegExpBuiltins.CreateLiteral(realm, site);

    public static JsValue Boxed(bool b) => b ? JsValue.True : JsValue.False;

    public static JsValue Number(double d) => new(d);
}
