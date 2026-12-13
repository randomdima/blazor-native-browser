using System.Numerics;
using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Arithmetic on values not known to be Numbers (ECMA-262 §13.15.3 ApplyStringOrNumericBinaryOperator): two
/// Numbers inline, otherwise ToNumeric of each, BigInt with BigInt, and a TypeError for a BigInt mixed with a Number.</summary>
public static partial class Op
{
    public enum NumericOp : byte { Sub, Mul, Div, Rem, Pow, And, Or, Xor, Shl, Sar, Shr }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue Sub(JsValue a, JsValue b) => a.O is null && b.O is null ? new JsValue(a.D - b.D) : Numeric(NumericOp.Sub, a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue Mul(JsValue a, JsValue b) => a.O is null && b.O is null ? new JsValue(a.D * b.D) : Numeric(NumericOp.Mul, a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue Div(JsValue a, JsValue b) => a.O is null && b.O is null ? new JsValue(a.D / b.D) : Numeric(NumericOp.Div, a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue Rem(JsValue a, JsValue b) => a.O is null && b.O is null ? new JsValue(a.D % b.D) : Numeric(NumericOp.Rem, a, b);

    public static JsValue Exp(JsValue a, JsValue b) => a.O is null && b.O is null ? new JsValue(Operators.Exponentiate(a.D, b.D)) : Numeric(NumericOp.Pow, a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue BitAnd(JsValue a, JsValue b) => a.O is null && b.O is null
        ? new JsValue(Conversions.DoubleToInt32(a.D) & Conversions.DoubleToInt32(b.D)) : Numeric(NumericOp.And, a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue BitOr(JsValue a, JsValue b) => a.O is null && b.O is null
        ? new JsValue(Conversions.DoubleToInt32(a.D) | Conversions.DoubleToInt32(b.D)) : Numeric(NumericOp.Or, a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue BitXor(JsValue a, JsValue b) => a.O is null && b.O is null
        ? new JsValue(Conversions.DoubleToInt32(a.D) ^ Conversions.DoubleToInt32(b.D)) : Numeric(NumericOp.Xor, a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue ShiftLeft(JsValue a, JsValue b) => a.O is null && b.O is null
        ? new JsValue(Conversions.DoubleToInt32(a.D) << (Conversions.DoubleToInt32(b.D) & 31)) : Numeric(NumericOp.Shl, a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue ShiftRight(JsValue a, JsValue b) => a.O is null && b.O is null
        ? new JsValue(Conversions.DoubleToInt32(a.D) >> (Conversions.DoubleToInt32(b.D) & 31)) : Numeric(NumericOp.Sar, a, b);

    // The same operators where the result is used as a Number: a BigInt result could only meet a Number or ToNumber
    // there, a TypeError either way, so it is thrown here.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double SubNumber(JsValue a, JsValue b) => a.O is null && b.O is null ? a.D - b.D : AsNumber(Numeric(NumericOp.Sub, a, b));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double MulNumber(JsValue a, JsValue b) => a.O is null && b.O is null ? a.D * b.D : AsNumber(Numeric(NumericOp.Mul, a, b));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double DivNumber(JsValue a, JsValue b) => a.O is null && b.O is null ? a.D / b.D : AsNumber(Numeric(NumericOp.Div, a, b));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double RemNumber(JsValue a, JsValue b) => a.O is null && b.O is null ? a.D % b.D : AsNumber(Numeric(NumericOp.Rem, a, b));

    public static double ExpNumber(JsValue a, JsValue b) => AsNumber(Exp(a, b));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double BitAndNumber(JsValue a, JsValue b) => a.O is null && b.O is null
        ? Conversions.DoubleToInt32(a.D) & Conversions.DoubleToInt32(b.D) : AsNumber(Numeric(NumericOp.And, a, b));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double BitOrNumber(JsValue a, JsValue b) => a.O is null && b.O is null
        ? Conversions.DoubleToInt32(a.D) | Conversions.DoubleToInt32(b.D) : AsNumber(Numeric(NumericOp.Or, a, b));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double BitXorNumber(JsValue a, JsValue b) => a.O is null && b.O is null
        ? Conversions.DoubleToInt32(a.D) ^ Conversions.DoubleToInt32(b.D) : AsNumber(Numeric(NumericOp.Xor, a, b));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ShiftLeftNumber(JsValue a, JsValue b) => a.O is null && b.O is null
        ? Conversions.DoubleToInt32(a.D) << (Conversions.DoubleToInt32(b.D) & 31) : AsNumber(Numeric(NumericOp.Shl, a, b));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ShiftRightNumber(JsValue a, JsValue b) => a.O is null && b.O is null
        ? Conversions.DoubleToInt32(a.D) >> (Conversions.DoubleToInt32(b.D) & 31) : AsNumber(Numeric(NumericOp.Sar, a, b));

    static double AsNumber(JsValue v) => v.O is null ? v.D : throw JsException.TypeError("Cannot mix BigInt and other types, use explicit conversions");

    /// <summary>The general case: ToNumeric of each operand, in order, then the Number or the BigInt operation.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static JsValue Numeric(NumericOp op, JsValue a, JsValue b)
    {
        var x = Conversions.ToNumeric(a);
        var y = Conversions.ToNumeric(b);
        if (x.O is JsBigInt bx && y.O is JsBigInt by)
            return BigIntOp(op, bx.Value, by.Value);
        if (x.O is JsBigInt || y.O is JsBigInt)
            throw JsException.TypeError("Cannot mix BigInt and other types, use explicit conversions");
        double l = x.D, r = y.D;
        return op switch
        {
            NumericOp.Sub => l - r,
            NumericOp.Mul => l * r,
            NumericOp.Div => l / r,
            NumericOp.Rem => l % r,
            NumericOp.Pow => Operators.Exponentiate(l, r),
            NumericOp.And => Conversions.DoubleToInt32(l) & Conversions.DoubleToInt32(r),
            NumericOp.Or => Conversions.DoubleToInt32(l) | Conversions.DoubleToInt32(r),
            NumericOp.Xor => Conversions.DoubleToInt32(l) ^ Conversions.DoubleToInt32(r),
            NumericOp.Shl => Conversions.DoubleToInt32(l) << (Conversions.DoubleToInt32(r) & 31),
            NumericOp.Sar => Conversions.DoubleToInt32(l) >> (Conversions.DoubleToInt32(r) & 31),
            _ => (double)((uint)Conversions.DoubleToInt32(l) >> (Conversions.DoubleToInt32(r) & 31)),
        };
    }

    static JsValue BigIntOp(NumericOp op, BigInteger l, BigInteger r)
    {
        switch (op)
        {
            case NumericOp.Sub: return JsBigInt.Of(l - r);
            case NumericOp.Mul: return JsBigInt.Of(l * r);
            case NumericOp.Div:
                return r.IsZero ? throw JsException.RangeError("Division by zero") : JsBigInt.Of(BigInteger.Divide(l, r));
            case NumericOp.Rem:
                return r.IsZero ? throw JsException.RangeError("Division by zero") : JsBigInt.Of(BigInteger.Remainder(l, r));
            case NumericOp.Pow:
                if (r.Sign < 0)
                    throw JsException.RangeError("Exponent must be non-negative");
                if (r > int.MaxValue)
                    return l.IsZero || l.IsOne ? JsBigInt.Of(l) : l == BigInteger.MinusOne ? JsBigInt.Of(r.IsEven ? BigInteger.One : l)
                        : throw JsException.RangeError("Maximum BigInt size exceeded");
                return JsBigInt.Of(BigInteger.Pow(l, (int)r));
            case NumericOp.And: return JsBigInt.Of(l & r);
            case NumericOp.Or: return JsBigInt.Of(l | r);
            case NumericOp.Xor: return JsBigInt.Of(l ^ r);
            case NumericOp.Shl: return JsBigInt.Of(ShiftBigInt(l, r));
            case NumericOp.Sar: return JsBigInt.Of(ShiftBigInt(l, -r));
            default: throw JsException.TypeError("BigInts have no unsigned right shift, use >> instead");
        }
    }

    /// <summary>x × 2^n for any n: a right shift rounds toward negative infinity.</summary>
    static BigInteger ShiftBigInt(BigInteger x, BigInteger n)
    {
        if (n.Sign >= 0)
            return n > int.MaxValue ? (x.IsZero ? x : throw JsException.RangeError("Maximum BigInt size exceeded")) : x << (int)n;
        return -n > int.MaxValue ? (x.Sign < 0 ? BigInteger.MinusOne : BigInteger.Zero) : x >> (int)-n;
    }

    /// <summary>Unary minus of a value not known to be a Number.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue Negate(JsValue a) => a.O is null ? new JsValue(-a.D) : NegateSlow(a);

    static JsValue NegateSlow(JsValue a)
    {
        var x = Conversions.ToNumeric(a);
        return x.O is JsBigInt b ? JsBigInt.Of(-b.Value) : new JsValue(-x.D);
    }

    /// <summary><c>~</c> of a value not known to be a Number.</summary>
    public static JsValue BitNot(JsValue a)
    {
        var x = a.O is null ? a : Conversions.ToNumeric(a);
        return x.O is JsBigInt b ? JsBigInt.Of(-b.Value - BigInteger.One) : new JsValue(~Conversions.DoubleToInt32(x.D));
    }

    /// <summary>ToNumeric for <c>++</c> and <c>--</c>: the old value, a Number or a BigInt.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue ToNumericValue(JsValue a) => a.O is null ? a : Conversions.ToNumeric(a);

    /// <summary><c>++</c> or <c>--</c> (<paramref name="delta"/> 1 or -1) of a numeric value.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue Step(JsValue numeric, int delta) =>
        numeric.O is null ? new JsValue(numeric.D + delta) : JsBigInt.Of(((JsBigInt)numeric.O).Value + delta);

    /// <summary>The BigInt literal's value.</summary>
    public static JsValue BigIntLiteral(JsBigInt value) => new(value);
}
