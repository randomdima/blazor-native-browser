using System.Runtime.CompilerServices;
using System.Text;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// The characters a string binding has been appended to, kept by compiled code beside the binding (the environment slot
/// after its own, or an IL local; Tech-Debt W46): <c>s += x</c> appends here instead of copying <c>s</c> each time, and a read of the
/// binding makes the string first. Never a JavaScript value: only an accumulating binding's second slot holds one.
/// </summary>
/// <remarks>
/// Characters are only ever appended, so a length taken before an append still names the value the binding had then
/// (<see cref="Op.AppendAccumulated"/> relies on it when the right side changed the binding meanwhile).
/// </remarks>
public sealed class StringAccumulator
{
    /// <summary>Below this many characters an append concatenates: a builder pays only once copies grow.</summary>
    public const int Threshold = 256;

    /// <summary>In chunks, so growing never copies what is there; a read copies once.</summary>
    readonly StringBuilder chars;

    /// <summary>The binding's slot does not hold the current value: a read makes it from these characters.</summary>
    public bool Dirty;

    public StringAccumulator(string a, string b)
    {
        chars = new StringBuilder(Math.Min(MaxFirstChunk, Math.Max(Threshold * 2, (a.Length + b.Length) * 2)));
        chars.Append(a).Append(b);
        Dirty = true;
    }

    public int Length => chars.Length;

    public void Append(string s)
    {
        if (chars.Length + (long)s.Length > MaxLength)
            throw JsException.RangeError("Invalid string length");
        chars.Append(s);
    }

    /// <summary>The first <paramref name="count"/> characters: the value as it was when the length was taken.</summary>
    public string Prefix(int count) => chars.ToString(0, count);

    public override string ToString() => chars.ToString();

    /// <summary>The CLR's longest string.</summary>
    const int MaxLength = 0x3FFFFFDF;

    /// <summary>A first chunk below the large object heap's threshold; later chunks are the builder's (8,000 characters at most).</summary>
    const int MaxFirstChunk = 32 * 1024;
}

/// <summary>What <see cref="Op.MarkAccumulated"/> read of an accumulating binding before the right side of an append
/// runs: its accumulator and length, or its plain value.</summary>
public readonly struct AccumulatorMark(StringAccumulator accumulator, int length, JsValue value)
{
    public readonly StringAccumulator Accumulator = accumulator;
    public readonly int Length = length;
    public readonly JsValue Value = value;
}

public static partial class Op
{
    // Each takes the binding's storage and its accumulator's: two environment slots, or two IL locals of a binding no
    // closure captures.

    /// <summary>A read of an accumulating binding: its string made first if appends left the binding behind.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue ReadAccumulated(ref JsValue value, ref JsValue accumulator)
    {
        if (accumulator.O is StringAccumulator { Dirty: true } a)
            Materialize(ref value, a);
        return value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Materialize(ref JsValue value, StringAccumulator a)
    {
        value = new JsValue(a.ToString());
        a.Dirty = false;
    }

    /// <summary>A plain write to an accumulating binding (the value already stored): its accumulator dropped.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void DropAccumulated(ref JsValue accumulator) => accumulator = default;

    /// <summary><c>s += x</c>'s read of <c>s</c> (GetValue of the left side), before <c>x</c> is evaluated.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static AccumulatorMark MarkAccumulated(ref JsValue value, ref JsValue accumulator) =>
        accumulator.O is StringAccumulator a ? new(a, a.Length, default) : new(null, 0, value);

    /// <summary><c>s = s + "…" + …</c>'s read of <c>s</c>: as <see cref="MarkAccumulated"/>, a value that is not a string
    /// converted at once, as <c>s + "…"</c> converts it before the operands after the literal run.</summary>
    public static AccumulatorMark MarkAccumulatedAsString(ref JsValue value, ref JsValue accumulator)
    {
        if (accumulator.O is StringAccumulator a)
            return new(a, a.Length, default);
        var v = value;
        return new(null, 0, v.O is string ? v : new JsValue(ConcatPart(v)));
    }

    /// <summary>
    /// The rest of <c>s += x</c> (and <c>s = s + x</c>, <c>s = s + "…" + …</c>) once <c>x</c> is evaluated:
    /// ApplyStringOrNumericBinaryOperator with the value marked, then the write. A string long enough is appended to the
    /// binding's accumulator.
    /// </summary>
    public static void AppendAccumulated(AccumulatorMark mark, JsValue x, ref JsValue value, ref JsValue accumulator)
    {
        if (mark.Accumulator is { } a)
        {
            string xs = x.O as string ?? Conversions.ToString(Conversions.ToPrimitive(x));
            if (accumulator.O == a && a.Length == mark.Length)
            {
                a.Append(xs);
                a.Dirty = true;
                return;
            }
            // The right side (or its conversion) wrote or appended to the binding: the marked value wins.
            value = new JsValue(string.Concat(a.Prefix(mark.Length), xs));
            accumulator = default;
            return;
        }
        if (mark.Value.O is string s)
        {
            string xs = x.O as string ?? Conversions.ToString(Conversions.ToPrimitive(x));
            if (s.Length + xs.Length >= StringAccumulator.Threshold)
            {
                accumulator = new JsValue(new StringAccumulator(s, xs));
                return;
            }
            value = new JsValue(string.Concat(s, xs));
        }
        else
            value = Operators.Add(mark.Value, x);
        accumulator = default;
    }
}
