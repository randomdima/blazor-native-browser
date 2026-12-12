using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>The Math object (ECMA-262 §21.3). <c>random</c> is per realm and seedable, as benchmarks reset it.</summary>
static class MathBuiltins
{
    public static void Install(Realm r)
    {
        var math = r.NewObject();
        r.GlobalObject.AddProperty("Math", new JsValue(math), PropertyFlags.Hidden);
        math.AddProperty("E", Math.E, PropertyFlags.None);
        math.AddProperty("LN10", Math.Log(10), PropertyFlags.None);
        math.AddProperty("LN2", Math.Log(2), PropertyFlags.None);
        math.AddProperty("LOG10E", 1 / Math.Log(10), PropertyFlags.None);
        math.AddProperty("LOG2E", 1 / Math.Log(2), PropertyFlags.None);
        math.AddProperty("PI", Math.PI, PropertyFlags.None);
        math.AddProperty("SQRT1_2", Math.Sqrt(0.5), PropertyFlags.None);
        math.AddProperty("SQRT2", Math.Sqrt(2), PropertyFlags.None);
        math.AddProperty(JsSymbol.ToStringTag, "Math", PropertyFlags.Configurable);

        Unary(r, math, "abs", Math.Abs);
        Unary(r, math, "acos", Math.Acos);
        Unary(r, math, "acosh", Math.Acosh);
        Unary(r, math, "asin", Math.Asin);
        Unary(r, math, "asinh", x => x == 0 ? x : Math.Asinh(x));
        Unary(r, math, "atan", Math.Atan);
        Unary(r, math, "atanh", Math.Atanh);
        Unary(r, math, "cbrt", Math.Cbrt);
        Unary(r, math, "ceil", Math.Ceiling);
        Unary(r, math, "cos", Math.Cos);
        Unary(r, math, "cosh", Math.Cosh);
        Unary(r, math, "exp", Math.Exp);
        Unary(r, math, "expm1", x => x == 0 ? x : Math.Abs(x) < 1e-5 ? x + x * x / 2 + x * x * x / 6 : Math.Exp(x) - 1);
        Unary(r, math, "floor", Math.Floor);
        Unary(r, math, "fround", x => (double)(float)x);
        Unary(r, math, "f16round", x => (double)(Half)x);
        Unary(r, math, "log", Math.Log);
        Unary(r, math, "log1p", x => Math.Abs(x) < 1e-5 ? x - x * x / 2 + x * x * x / 3 : Math.Log(1 + x));
        Unary(r, math, "log10", Math.Log10);
        Unary(r, math, "log2", Math.Log2);
        Unary(r, math, "round", Round);
        Unary(r, math, "sign", x => double.IsNaN(x) || x == 0 ? x : Math.Sign(x));
        Unary(r, math, "sin", Math.Sin);
        Unary(r, math, "sinh", x => x == 0 ? x : Math.Sinh(x));
        Unary(r, math, "sqrt", Math.Sqrt);
        Unary(r, math, "tan", Math.Tan);
        Unary(r, math, "tanh", x => x == 0 ? x : Math.Tanh(x));
        Unary(r, math, "trunc", Math.Truncate);
        Unary(r, math, "clz32", x => System.Numerics.BitOperations.LeadingZeroCount((uint)Conversions.DoubleToInt32(x)));
        r.Method(math, "atan2", 2, (_, a) => Math.Atan2(Conversions.ToNumber(Arg(a, 0)), Conversions.ToNumber(Arg(a, 1))));
        r.Method(math, "pow", 2, (_, a) => Operators.Exponentiate(Conversions.ToNumber(Arg(a, 0)), Conversions.ToNumber(Arg(a, 1))));
        r.Method(math, "imul", 2, (_, a) => Conversions.ToInt32(Arg(a, 0)) * Conversions.ToInt32(Arg(a, 1)));
        r.Method(math, "max", 2, (_, a) =>
        {
            double result = double.NegativeInfinity;
            bool nan = false;
            foreach (var v in a)
            {
                double x = Conversions.ToNumber(v);
                if (double.IsNaN(x))
                    nan = true;
                else if (x > result || x == 0 && result == 0 && !double.IsNegative(x))
                    result = x;
            }
            return nan ? double.NaN : result;
        });
        r.Method(math, "min", 2, (_, a) =>
        {
            double result = double.PositiveInfinity;
            bool nan = false;
            foreach (var v in a)
            {
                double x = Conversions.ToNumber(v);
                if (double.IsNaN(x))
                    nan = true;
                else if (x < result || x == 0 && result == 0 && double.IsNegative(x))
                    result = x;
            }
            return nan ? double.NaN : result;
        });
        r.Method(math, "hypot", 2, (_, a) =>
        {
            var xs = new double[a.Length];
            for (int i = 0; i < a.Length; i++)
                xs[i] = Conversions.ToNumber(a[i]);
            if (xs.Any(double.IsInfinity))
                return double.PositiveInfinity;
            if (xs.Any(double.IsNaN))
                return double.NaN;
            double max = xs.Length == 0 ? 0 : xs.Max(Math.Abs);
            if (max == 0)
                return 0;
            double sum = xs.Sum(x => (x / max) * (x / max));
            return max * Math.Sqrt(sum);
        });
        r.Method(math, "sumPrecise", 1, (_, a) =>
        {
            if (!Arg(a, 0).IsObject)
                throw JsException.TypeError("Math.sumPrecise requires an iterable object");
            var sum = new PreciseSum();
            IteratorBuiltins.ForEach(a[0], v => sum.Add(v.IsNumber ? v.D : throw JsException.TypeError("Math.sumPrecise: " + Conversions.ToDisplayString(v) + " is not a number")));
            return sum.Result;
        });
        r.Method(math, "random", 0, (_, _) => r.Random.NextDouble());
    }

    static void Unary(Realm r, JsObject math, string name, Func<double, double> f) =>
        r.Method(math, name, 1, (_, a) => f(Conversions.ToNumber(Arg(a, 0)))).Number1 = f;

    static double Round(double x)
    {
        if (double.IsNaN(x) || double.IsInfinity(x) || x == 0)
            return x;
        if (x > 0 && x < 0.5)
            return 0.0;
        if (x < 0 && x >= -0.5)
            return -0.0;
        double f = Math.Floor(x);
        return x - f >= 0.5 ? f + 1 : f;
    }

    /// <summary>The exact sum of doubles (Math.sumPrecise), as an integer count of 2^-1074, rounded once at the end.</summary>
    sealed class PreciseSum
    {
        System.Numerics.BigInteger exact;
        bool any, positiveInfinity, negativeInfinity, nan;

        public void Add(double x)
        {
            if (double.IsNaN(x))
                nan = true;
            else if (double.IsPositiveInfinity(x))
                positiveInfinity = true;
            else if (double.IsNegativeInfinity(x))
                negativeInfinity = true;
            else if (!(x == 0 && double.IsNegative(x)))
            {
                any = true;
                long bits = BitConverter.DoubleToInt64Bits(x);
                int exponent = (int)(bits >> 52) & 0x7FF;
                long mantissa = bits & 0xFFFFFFFFFFFFFL;
                if (exponent != 0)
                    mantissa |= 1L << 52;
                var scaled = (System.Numerics.BigInteger)mantissa << Math.Max(exponent - 1, 0);
                exact += x < 0 ? -scaled : scaled;
            }
        }

        public double Result
        {
            get
            {
                if (nan || positiveInfinity && negativeInfinity)
                    return double.NaN;
                if (positiveInfinity)
                    return double.PositiveInfinity;
                if (negativeInfinity)
                    return double.NegativeInfinity;
                if (!any)
                    return -0.0;
                if (exact.IsZero)
                    return 0.0;
                var magnitude = System.Numerics.BigInteger.Abs(exact);
                long length = (long)magnitude.GetBitLength();
                double result;
                if (length <= 53)
                    result = Math.ScaleB((double)magnitude, -1074);
                else
                {
                    int shift = (int)(length - 53);
                    var q = magnitude >> shift;
                    var rest = magnitude - (q << shift);
                    var half = System.Numerics.BigInteger.One << (shift - 1);
                    if (rest > half || rest == half && !q.IsEven)
                        q += 1;
                    result = Math.ScaleB((double)q, shift - 1074);
                }
                return exact.Sign < 0 ? -result : result;
            }
        }
    }
}
