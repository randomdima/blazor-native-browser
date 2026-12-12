using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>The methods that make a new array from the receiver: <c>flat</c>, <c>flatMap</c> and the change-array-by-copy
/// ones (<c>toReversed</c>, <c>toSorted</c>, <c>toSpliced</c>, <c>with</c>, ECMA-262 §23.1.3).</summary>
static partial class ArrayBuiltins
{
    const double MaxSafeInteger = 9007199254740991.0;

    static void InstallCopying(Realm r, JsObject proto)
    {
        r.Method(proto, "flat", 0, (t, a) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            double depth = Arg(a, 0).IsUndefined ? 1 : Math.Max(Conversions.ToIntegerOrInfinity(a[0]), 0);
            var result = SpeciesCreate(r, o, 0);
            Flatten(result, o, n, 0, depth, null, JsValue.Undefined);
            return result;
        });
        r.Method(proto, "flatMap", 1, (t, a) =>
        {
            var (o, n, f) = Callback(t, a, "flatMap");
            var result = SpeciesCreate(r, o, 0);
            Flatten(result, o, n, 0, 1, f, Arg(a, 1));
            return result;
        });
        r.Method(proto, "toReversed", 0, (t, _) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            var result = ArrayCreate(r, n);
            for (double k = 0; k < n; k++)
                DefineOrThrow(result, Key(k), PropertyDescriptor.Data(o.Get(Key(n - k - 1)), PropertyFlags.Default));
            return result;
        });
        r.Method(proto, "toSorted", 1, (t, a) =>
        {
            var compare = Arg(a, 0);
            if (!compare.IsUndefined && !Operators.IsCallable(compare))
                throw JsException.TypeError("The comparison function must be either a function or undefined");
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            var result = ArrayCreate(r, n);
            var items = new List<JsValue>();
            for (double k = 0; k < n; k++)
                items.Add(o.Get(Key(k)));
            var sorted = SortValues(items, compare);
            for (int i = 0; i < sorted.Length; i++)
                DefineOrThrow(result, Key(i), PropertyDescriptor.Data(sorted[i], PropertyFlags.Default));
            return result;
        });
        r.Method(proto, "toSpliced", 2, (t, a) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            double start = RelativeIndex(Arg(a, 0), n, 0);
            double skip = a.Length == 0 ? 0 : a.Length == 1 ? n - start : Math.Min(Math.Max(Conversions.ToIntegerOrInfinity(a[1]), 0), n - start);
            int insert = Math.Max(a.Length - 2, 0);
            double newLength = n + insert - skip;
            if (newLength > MaxSafeInteger)
                throw JsException.TypeError("toSpliced would exceed the maximum length");
            var result = ArrayCreate(r, newLength);
            double i = 0;
            for (; i < start; i++)
                DefineOrThrow(result, Key(i), PropertyDescriptor.Data(o.Get(Key(i)), PropertyFlags.Default));
            for (int j = 0; j < insert; j++, i++)
                DefineOrThrow(result, Key(i), PropertyDescriptor.Data(a[j + 2], PropertyFlags.Default));
            for (double from = start + skip; i < newLength; i++, from++)
                DefineOrThrow(result, Key(i), PropertyDescriptor.Data(o.Get(Key(from)), PropertyFlags.Default));
            return result;
        });
        r.Method(proto, "with", 2, (t, a) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            double relative = Conversions.ToIntegerOrInfinity(Arg(a, 0));
            double index = relative >= 0 ? relative : n + relative;
            if (index >= n || index < 0)
                throw JsException.RangeError("Invalid index : " + Conversions.ToDisplayString(Arg(a, 0)));
            var result = ArrayCreate(r, n);
            for (double k = 0; k < n; k++)
                DefineOrThrow(result, Key(k), PropertyDescriptor.Data(k == index ? Arg(a, 1) : o.Get(Key(k)), PropertyFlags.Default));
            return result;
        });
    }

    /// <summary>FlattenIntoArray: returns the next target index.</summary>
    static double Flatten(JsObject target, JsObject source, double sourceLength, double start, double depth, JsFunction mapper, JsValue thisArg)
    {
        double targetIndex = start;
        for (double k = 0; k < sourceLength; k++)
        {
            var key = Key(k);
            if (!source.HasProperty(key))
                continue;
            var element = source.Get(key);
            if (mapper is not null)
                element = mapper.Call3(thisArg, element, k, source);
            if (depth > 0 && element.O is JsObject e && e.IsArray)
            {
                targetIndex = Flatten(target, e, Operators.LengthOf(e), targetIndex, depth - 1, null, JsValue.Undefined);
                continue;
            }
            if (targetIndex >= MaxSafeInteger)
                throw JsException.TypeError("Flattened array would exceed the maximum length");
            DefineOrThrow(target, Key(targetIndex++), PropertyDescriptor.Data(element, PropertyFlags.Default));
        }
        return targetIndex;
    }
}
