using System.Text;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>%TypedArray.prototype% (ECMA-262 §23.2.3).</summary>
static partial class TypedArrayBuiltins
{
    const string P = "%TypedArray%.prototype.";

    static void InstallPrototype(Realm r, JsObject proto)
    {
        r.Getter(proto, "buffer", (t, _) => Require(t, "buffer").Buffer);
        r.Getter(proto, "byteLength", (t, _) => Require(t, "byteLength").ByteLength);
        r.Getter(proto, "byteOffset", (t, _) => Require(t, "byteOffset") is var ta && ta.IsOutOfBounds ? 0 : ta.ByteOffset);
        r.Getter(proto, "length", (t, _) => Require(t, "length").Length);
        r.Getter(proto, JsSymbol.ToStringTag, static (t, _) => t.O is TypedArrayObject ta ? ta.Name : JsValue.Undefined);

        r.Method(proto, "at", 1, (t, a) =>
        {
            var ta = Validate(t, P + "at");
            double length = ta.Length;
            double k = Conversions.ToIntegerOrInfinity(Arg(a, 0));
            if (k < 0)
                k += length;
            return ta.GetIndex(k);
        });
        r.Method(proto, "copyWithin", 2, (t, a) => CopyWithin(Validate(t, P + "copyWithin"), a));
        r.Method(proto, "entries", 0, (t, _) => IteratorBuiltins.CreateArrayIterator(r, Validate(t, P + "entries"), 2));
        r.Method(proto, "every", 1, (t, a) =>
        {
            var (ta, n, f) = Callback(t, a, "every");
            for (int k = 0; k < n; k++)
                if (!Conversions.ToBoolean(f.Call3(Arg(a, 1), ta.GetIndex(k), k, ta)))
                    return false;
            return true;
        });
        r.Method(proto, "fill", 1, (t, a) =>
        {
            var ta = Validate(t, P + "fill");
            double length = ta.Length;
            var value = TypedArrayObject.Coerce(ta.Kind, Arg(a, 0));
            double k = RelativeIndex(Arg(a, 1), length, 0);
            double end = RelativeIndex(Arg(a, 2), length, length);
            if (ta.IsOutOfBounds)
                throw OutOfBounds("fill");
            end = Math.Min(end, ta.Length);
            for (; k < end; k++)
                ta.WriteAt((int)k, value);
            return ta;
        });
        r.Method(proto, "filter", 1, (t, a) =>
        {
            var (ta, n, f) = Callback(t, a, "filter");
            var kept = new List<JsValue>();
            for (int k = 0; k < n; k++)
            {
                var v = ta.GetIndex(k);
                if (Conversions.ToBoolean(f.Call3(Arg(a, 1), v, k, ta)))
                    kept.Add(v);
            }
            var result = SpeciesCreate(r, ta, [new JsValue(kept.Count)], P + "filter");
            for (int k = 0; k < kept.Count; k++)
                result.SetIndex(k, kept[k]);
            return result;
        });
        r.Method(proto, "find", 1, (t, a) => Find(t, a, "find", fromEnd: false, index: false));
        r.Method(proto, "findIndex", 1, (t, a) => Find(t, a, "findIndex", fromEnd: false, index: true));
        r.Method(proto, "findLast", 1, (t, a) => Find(t, a, "findLast", fromEnd: true, index: false));
        r.Method(proto, "findLastIndex", 1, (t, a) => Find(t, a, "findLastIndex", fromEnd: true, index: true));
        r.Method(proto, "forEach", 1, (t, a) =>
        {
            var (ta, n, f) = Callback(t, a, "forEach");
            for (int k = 0; k < n; k++)
                f.Call3(Arg(a, 1), ta.GetIndex(k), k, ta);
            return JsValue.Undefined;
        });
        r.Method(proto, "includes", 1, (t, a) =>
        {
            var ta = Validate(t, P + "includes");
            double length = ta.Length;
            if (length == 0)
                return false;
            double n = Conversions.ToIntegerOrInfinity(Arg(a, 1));
            if (n == double.PositiveInfinity)
                return false;
            for (double k = n >= 0 ? n : Math.Max(length + n, 0); k < length; k++)
                if (Operators.SameValueZero(ta.GetIndex(k), Arg(a, 0)))
                    return true;
            return false;
        });
        r.Method(proto, "indexOf", 1, (t, a) =>
        {
            var ta = Validate(t, P + "indexOf");
            double length = ta.Length;
            if (length == 0)
                return -1;
            double n = Conversions.ToIntegerOrInfinity(Arg(a, 1));
            if (n == double.PositiveInfinity)
                return -1;
            for (double k = n >= 0 ? n : Math.Max(length + n, 0); k < length; k++)
                if (ta.TryIndex(k, out _) && Operators.StrictEquals(ta.GetIndex(k), Arg(a, 0)))
                    return k;
            return -1;
        });
        r.Method(proto, "join", 1, (t, a) =>
        {
            var ta = Validate(t, P + "join");
            int length = ta.Length;
            string separator = Arg(a, 0).IsUndefined ? "," : Conversions.ToString(Arg(a, 0));
            var sb = new StringBuilder();
            for (int k = 0; k < length; k++)
            {
                if (k > 0)
                    sb.Append(separator);
                var e = ta.GetIndex(k);
                if (!e.IsUndefined)
                    sb.Append(Conversions.ToString(e));
            }
            return sb.ToString();
        });
        r.Method(proto, "keys", 0, (t, _) => IteratorBuiltins.CreateArrayIterator(r, Validate(t, P + "keys"), 0));
        r.Method(proto, "lastIndexOf", 1, (t, a) =>
        {
            var ta = Validate(t, P + "lastIndexOf");
            double length = ta.Length;
            if (length == 0)
                return -1;
            double n = a.Length > 1 ? Conversions.ToIntegerOrInfinity(a[1]) : length - 1;
            if (n == double.NegativeInfinity)
                return -1;
            for (double k = n >= 0 ? Math.Min(n, length - 1) : length + n; k >= 0; k--)
                if (ta.TryIndex(k, out _) && Operators.StrictEquals(ta.GetIndex(k), Arg(a, 0)))
                    return k;
            return -1;
        });
        r.Method(proto, "map", 1, (t, a) =>
        {
            var (ta, n, f) = Callback(t, a, "map");
            var result = SpeciesCreate(r, ta, [new JsValue(n)], P + "map");
            for (int k = 0; k < n; k++)
                result.SetIndex(k, f.Call3(Arg(a, 1), ta.GetIndex(k), k, ta));
            return result;
        });
        r.Method(proto, "reduce", 1, (t, a) => Reduce(t, a, fromEnd: false));
        r.Method(proto, "reduceRight", 1, (t, a) => Reduce(t, a, fromEnd: true));
        r.Method(proto, "reverse", 0, (t, _) =>
        {
            var ta = Validate(t, P + "reverse");
            var bytes = ta.Bytes;
            int size = ta.ElementSize;
            Span<byte> tmp = stackalloc byte[8];
            for (int lo = 0, hi = ta.Length - 1; lo < hi; lo++, hi--)
            {
                bytes.Slice(lo * size, size).CopyTo(tmp);
                bytes.Slice(hi * size, size).CopyTo(bytes.Slice(lo * size));
                tmp[..size].CopyTo(bytes.Slice(hi * size));
            }
            return ta;
        });
        r.Method(proto, "set", 1, (t, a) =>
        {
            var target = Require(t, "set");
            double offset = Conversions.ToIntegerOrInfinity(Arg(a, 1));
            if (offset < 0)
                throw JsException.RangeError("offset is out of bounds");
            if (Arg(a, 0).O is TypedArrayObject source)
                SetFromTypedArray(target, offset, source);
            else
                SetFromArrayLike(target, offset, Arg(a, 0));
            return JsValue.Undefined;
        });
        r.Method(proto, "slice", 2, (t, a) => Slice(r, Validate(t, P + "slice"), Arg(a, 0), Arg(a, 1)));
        r.Method(proto, "some", 1, (t, a) =>
        {
            var (ta, n, f) = Callback(t, a, "some");
            for (int k = 0; k < n; k++)
                if (Conversions.ToBoolean(f.Call3(Arg(a, 1), ta.GetIndex(k), k, ta)))
                    return true;
            return false;
        });
        r.Method(proto, "sort", 1, (t, a) =>
        {
            var compare = Comparator(Arg(a, 0));
            var ta = Validate(t, P + "sort");
            var values = Sorted(ta, compare);
            for (int k = 0; k < values.Length; k++)
                ta.SetIndex(k, values[k]);
            return ta;
        });
        r.Method(proto, "subarray", 2, (t, a) => Subarray(r, Require(t, "subarray"), Arg(a, 0), Arg(a, 1)));
        r.Method(proto, "toLocaleString", 0, (t, _) =>
        {
            var ta = Validate(t, P + "toLocaleString");
            int length = ta.Length;
            var sb = new StringBuilder();
            for (int k = 0; k < length; k++)
            {
                if (k > 0)
                    sb.Append(',');
                var e = ta.GetIndex(k);
                if (!e.IsNullish)
                    sb.Append(Conversions.ToString(Operators.Call(Operators.GetV(e, "toLocaleString"), e, default)));
            }
            return sb.ToString();
        });
        r.Method(proto, "toReversed", 0, (t, _) =>
        {
            var ta = Validate(t, P + "toReversed");
            int length = ta.Length;
            var result = CreateSameType(r, ta, length);
            for (int k = 0; k < length; k++)
                result.WriteAt(k, ta.ReadAt(length - 1 - k));
            return result;
        });
        r.Method(proto, "toSorted", 1, (t, a) =>
        {
            var compare = Comparator(Arg(a, 0));
            var ta = Validate(t, P + "toSorted");
            var result = CreateSameType(r, ta, ta.Length);
            var values = Sorted(ta, compare);
            for (int k = 0; k < values.Length; k++)
                result.SetIndex(k, values[k]);
            return result;
        });
        proto.AddProperty("toString", r.ArrayPrototype.Get("toString"), PropertyFlags.Hidden);
        var values = r.Method(proto, "values", 0, (t, _) => IteratorBuiltins.CreateArrayIterator(r, Validate(t, P + "values"), 1));
        r.Method(proto, "with", 2, (t, a) =>
        {
            var ta = Validate(t, P + "with");
            double length = ta.Length;
            double relative = Conversions.ToIntegerOrInfinity(Arg(a, 0));
            double actual = relative >= 0 ? relative : length + relative;
            var numeric = TypedArrayObject.Coerce(ta.Kind, Arg(a, 1));
            if (!ta.TryIndex(actual, out _))
                throw JsException.RangeError("Invalid typed array index");
            var result = CreateSameType(r, ta, (int)length);
            for (int k = 0; k < length; k++)
                result.SetIndex(k, k == actual ? numeric : ta.GetIndex(k));
            return result;
        });
        proto.AddProperty(JsSymbol.Iterator, new JsValue(values), PropertyFlags.Hidden);
    }

    static TypedArrayObject Require(JsValue t, string method) =>
        t.O as TypedArrayObject ?? throw JsException.TypeError($"Method {P}{method} called on incompatible receiver {Conversions.ToDisplayString(t)}");

    static JsException OutOfBounds(string method) =>
        JsException.TypeError($"{P}{method}: the typed array's buffer is detached or out of bounds");

    static (TypedArrayObject, int, JsFunction) Callback(JsValue t, ReadOnlySpan<JsValue> a, string name)
    {
        var ta = Validate(t, P + name);
        return (ta, ta.Length, RequireCallable(Arg(a, 0), P + name));
    }

    static JsValue Find(JsValue t, ReadOnlySpan<JsValue> a, string name, bool fromEnd, bool index)
    {
        var (ta, n, f) = Callback(t, a, name);
        for (int i = 0; i < n; i++)
        {
            int k = fromEnd ? n - 1 - i : i;
            var v = ta.GetIndex(k);
            if (Conversions.ToBoolean(f.Call3(Arg(a, 1), v, k, ta)))
                return index ? k : v;
        }
        return index ? -1 : JsValue.Undefined;
    }

    static JsValue Reduce(JsValue t, ReadOnlySpan<JsValue> a, bool fromEnd)
    {
        var (ta, n, f) = Callback(t, a, fromEnd ? "reduceRight" : "reduce");
        int step = fromEnd ? -1 : 1;
        int k = fromEnd ? n - 1 : 0;
        JsValue acc;
        if (a.Length > 1)
            acc = a[1];
        else if (n == 0)
            throw JsException.TypeError("Reduce of empty array with no initial value");
        else
        {
            acc = ta.GetIndex(k);
            k += step;
        }
        for (; k >= 0 && k < n; k += step)
            acc = f.Call(JsValue.Undefined, [acc, ta.GetIndex(k), k, ta]);
        return acc;
    }

    /// <summary>%TypedArray%.prototype.copyWithin (§23.2.3.6): a byte move (overlap-safe), clipped to the elements still
    /// in bounds.</summary>
    static JsValue CopyWithin(TypedArrayObject ta, ReadOnlySpan<JsValue> a)
    {
        double length = ta.Length;
        double to = RelativeIndex(Arg(a, 0), length, 0);
        double from = RelativeIndex(Arg(a, 1), length, 0);
        double final = RelativeIndex(Arg(a, 2), length, length);
        double count = Math.Min(final - from, length - to);
        if (count <= 0)
            return ta;
        if (ta.IsOutOfBounds)
            throw OutOfBounds("copyWithin");
        int size = ta.ElementSize;
        long limit = (long)ta.Length * size;
        long toByte = (long)to * size, fromByte = (long)from * size, countBytes = (long)count * size;
        var bytes = ta.Buffer.Data.AsSpan(ta.ByteOffset);
        long n = Math.Min(countBytes, Math.Min(limit - fromByte, limit - toByte));
        if (n > 0)
            bytes.Slice((int)fromByte, (int)n).CopyTo(bytes.Slice((int)toByte));
        return ta;
    }

    /// <summary>SetTypedArrayFromTypedArray (§23.2.3.26.2).</summary>
    static void SetFromTypedArray(TypedArrayObject target, double offset, TypedArrayObject source)
    {
        if (target.IsOutOfBounds || source.IsOutOfBounds)
            throw OutOfBounds("set");
        int targetLength = target.Length, sourceLength = source.Length;
        if (offset == double.PositiveInfinity || sourceLength + offset > targetLength)
            throw JsException.RangeError("offset is out of bounds");
        if (target.IsBigInt != source.IsBigInt)
            throw JsException.TypeError("Cannot mix BigInt and other types, use explicit conversions");
        int to = (int)offset;
        if (target.Kind == source.Kind)
        {
            source.Bytes.CopyTo(target.Bytes.Slice(to * target.ElementSize));
            return;
        }
        ReadOnlySpan<byte> from = source.Bytes;
        if (source.Buffer.Data == target.Buffer.Data)
            from = from.ToArray();
        int size = source.ElementSize;
        for (int k = 0; k < sourceLength; k++)
        {
            var value = TypedArrayObject.Read(ref System.Runtime.InteropServices.MemoryMarshal.GetReference(from.Slice(k * size)), source.Kind);
            target.WriteAt(to + k, TypedArrayObject.Coerce(target.Kind, value));
        }
    }

    /// <summary>SetTypedArrayFromArrayLike (§23.2.3.26.1).</summary>
    static void SetFromArrayLike(TypedArrayObject target, double offset, JsValue source)
    {
        if (target.IsOutOfBounds)
            throw OutOfBounds("set");
        double targetLength = target.Length;
        var src = Conversions.ToObject(source);
        double sourceLength = Operators.LengthOf(src);
        if (offset == double.PositiveInfinity || sourceLength + offset > targetLength)
            throw JsException.RangeError("offset is out of bounds");
        for (double k = 0; k < sourceLength; k++)
            target.SetIndex(offset + k, src.Get(Key(k)));
    }

    /// <summary>%TypedArray%.prototype.slice (§23.2.3.27).</summary>
    static JsValue Slice(Realm r, TypedArrayObject ta, JsValue startArg, JsValue endArg)
    {
        double length = ta.Length;
        double start = RelativeIndex(startArg, length, 0);
        double end = RelativeIndex(endArg, length, length);
        double count = Math.Max(end - start, 0);
        var result = SpeciesCreate(r, ta, [new JsValue(count)], P + "slice");
        if (count <= 0)
            return result;
        if (ta.IsOutOfBounds)
            throw OutOfBounds("slice");
        end = Math.Min(end, ta.Length);
        if (ta.Kind == result.Kind)
        {
            int size = ta.ElementSize;
            int from = ta.ByteOffset + (int)start * size, to = result.ByteOffset;
            int n = (int)Math.Max(end - start, 0) * size;
            byte[] source = ta.Buffer.Data, target = result.Buffer.Data;
            // Byte by byte, first to last, as the specification copies: a species result on the same buffer may overlap.
            for (int i = 0; i < n; i++)
                target[to + i] = source[from + i];
            return result;
        }
        int k = 0;
        for (double i = start; i < end; i++)
            result.SetIndex(k++, ta.GetIndex(i));
        return result;
    }

    /// <summary>%TypedArray%.prototype.subarray (§23.2.3.28): a view on the same buffer, from the species constructor.</summary>
    static JsValue Subarray(Realm r, TypedArrayObject ta, JsValue startArg, JsValue endArg)
    {
        double sourceLength = ta.IsOutOfBounds ? 0 : ta.Length;
        double start = RelativeIndex(startArg, sourceLength, 0);
        double begin = ta.ByteOffset + start * ta.ElementSize;
        if (ta.IsLengthTracking && endArg.IsUndefined)
            return SpeciesCreate(r, ta, [ta.Buffer, begin], P + "subarray");
        double end = RelativeIndex(endArg, sourceLength, sourceLength);
        return SpeciesCreate(r, ta, [ta.Buffer, begin, Math.Max(end - start, 0)], P + "subarray");
    }

    static JsFunction Comparator(JsValue compare) =>
        compare.IsUndefined ? null : compare.O as JsFunction ?? throw JsException.TypeError("The comparison function must be either a function or undefined");

    /// <summary>The elements in SortCompare's order: the comparator's, else numeric with NaN last and −0 before +0.</summary>
    static JsValue[] Sorted(TypedArrayObject ta, JsFunction compare)
    {
        int length = ta.Length;
        var values = new JsValue[length];
        for (int k = 0; k < length; k++)
            values[k] = ta.ReadAt(k);
        Func<JsValue, JsValue, int> order = compare is null ? CompareDefault : (x, y) =>
        {
            double v = Conversions.ToNumber(compare.Call2(JsValue.Undefined, x, y));
            return double.IsNaN(v) ? 0 : Math.Sign(v);
        };
        ArrayBuiltins.MergeSort(values, new JsValue[length], 0, length, order);
        return values;
    }

    static int CompareDefault(JsValue x, JsValue y)
    {
        if (x.O is JsBigInt bx)
            return bx.Value.CompareTo(((JsBigInt)y.O).Value);
        double a = x.D, b = y.D;
        if (double.IsNaN(a))
            return double.IsNaN(b) ? 0 : 1;
        if (double.IsNaN(b))
            return -1;
        if (a != b)
            return a < b ? -1 : 1;
        return a == 0 && double.IsNegative(a) != double.IsNegative(b) ? (double.IsNegative(a) ? -1 : 1) : 0;
    }
}
