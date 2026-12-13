using System.Numerics;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>BigInt and BigInt.prototype (ECMA-262 §21.2).</summary>
static class BigIntBuiltins
{
    public static void Install(Realm r)
    {
        var proto = r.BigIntPrototype = r.NewObject();
        var ctor = r.Constructor("BigInt", 1, proto,
            (_, a) =>
            {
                var prim = Conversions.ToPrimitive(Arg(a, 0), Conversions.PreferredType.Number);
                return prim.O is null ? new JsValue(NumberToBigInt(prim.D)) : new JsValue(Conversions.ToBigInt(prim));
            },
            (_, _) => throw JsException.TypeError("BigInt is not a constructor"));
        r.Method(ctor, "asIntN", 2, (_, a) =>
        {
            int bits = Bits(Arg(a, 0));
            var v = Conversions.ToBigInt(Arg(a, 1)).Value;
            if (bits == 0)
                return JsBigInt.Of(BigInteger.Zero);
            var modulus = BigInteger.One << bits;
            var m = BigInteger.Remainder(v, modulus);
            if (m.Sign < 0)
                m += modulus;
            return JsBigInt.Of(m >= modulus >> 1 ? m - modulus : m);
        });
        r.Method(ctor, "asUintN", 2, (_, a) =>
        {
            int bits = Bits(Arg(a, 0));
            var v = Conversions.ToBigInt(Arg(a, 1)).Value;
            var modulus = BigInteger.One << bits;
            var m = BigInteger.Remainder(v, modulus);
            return JsBigInt.Of(m.Sign < 0 ? m + modulus : m);
        });
        r.Method(proto, "toString", 0, (t, a) =>
        {
            var b = This(t, "BigInt.prototype.toString");
            double radix = Arg(a, 0).IsUndefined ? 10 : Conversions.ToIntegerOrInfinity(a[0]);
            if (radix is < 2 or > 36)
                throw JsException.RangeError("toString() radix must be between 2 and 36");
            return b.ToString((int)radix);
        });
        r.Method(proto, "toLocaleString", 0, (t, a) =>
        {
            var x = This(t, "BigInt.prototype.toLocaleString");
            return Intl.Join(IntlNumberFormat.Create(r, Arg(a, 0), Arg(a, 1), null).FormatToParts(new JsValue(x)));
        });
        r.Method(proto, "valueOf", 0, (t, _) => new JsValue(This(t, "BigInt.prototype.valueOf")));
        proto.AddProperty(JsSymbol.ToStringTag, "BigInt", PropertyFlags.Configurable);
    }

    static JsBigInt This(JsValue t, string method) => t.O switch
    {
        JsBigInt b => b,
        PrimitiveObject { Primitive.O: JsBigInt b } => b,
        _ => throw JsException.TypeError($"{method} requires that 'this' be a BigInt"),
    };

    /// <summary>ToIndex of asIntN's and asUintN's bit count.</summary>
    static int Bits(JsValue v)
    {
        double bits = v.IsUndefined ? 0 : Conversions.ToIntegerOrInfinity(v);
        if (bits < 0 || bits > 9007199254740991)
            throw JsException.RangeError("Invalid value: not (convertible to) a safe integer");
        return bits > int.MaxValue ? int.MaxValue : (int)bits;
    }

    /// <summary>NumberToBigInt (§21.2.1.1.1): an integral Number exactly, else a RangeError.</summary>
    public static JsBigInt NumberToBigInt(double d)
    {
        if (!double.IsFinite(d) || Math.Floor(d) != d)
            throw JsException.RangeError($"The number {Conversions.NumberToString(d)} cannot be converted to a BigInt because it is not an integer");
        return new JsBigInt(new BigInteger(d));
    }
}
