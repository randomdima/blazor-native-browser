using System.Buffers;
using System.Text;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Array and Array.prototype (ECMA-262 §23.1). Each method is the spec's generic algorithm over any array-like;
/// a dense <see cref="JsArray"/> takes a direct path where the result cannot differ.</summary>
static partial class ArrayBuiltins
{
    public static void Install(Realm r)
    {
        var proto = r.ArrayPrototype = new JsArray(Shape.Root(r.ObjectPrototype, 0));
        var ctor = r.ArrayConstructor = r.Constructor("Array", 1, proto, (_, a) => Construct(r, a, null), (a, nt) => Construct(r, a, nt));
        var species = new NativeFunction(r, "get [Symbol.species]", 0, (t, _) => t);
        ctor.AddProperty(JsSymbol.Species, new JsValue(new Accessor(species, null)), PropertyFlags.Accessor | PropertyFlags.Configurable);

        r.Method(ctor, "isArray", 1, (_, a) => Arg(a, 0).O is JsObject o && o.IsArray);
        r.Method(ctor, "of", 0, (t, a) =>
        {
            var result = Operators.IsConstructor(t) ? Operators.Construct(t, [new JsValue((double)a.Length)]) : r.NewArray();
            for (int i = 0; i < a.Length; i++)
                DefineOrThrow(result, Key(i), PropertyDescriptor.Data(a[i], PropertyFlags.Default));
            SetOrThrow(result, "length", a.Length);
            return result;
        });
        r.Method(ctor, "from", 1, (t, a) => From(r, t, Arg(a, 0), Arg(a, 1), Arg(a, 2)));

        r.Method(proto, "push", 1, (t, a) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            if (n + a.Length > MaxSafeInteger)
                throw JsException.TypeError("Pushing too many elements");
            foreach (var v in a)
            {
                // The element store's fast path appends when no prototype has elements (no setter to call first).
                if (o is JsArray arr && n < uint.MaxValue - 1)
                    Op.SetElementSlow(arr, n, v, strict: true);
                else
                    SetOrThrow(o, Key(n), v);
                n++;
            }
            // Setting a writable length to what it already is cannot fail or change anything (a read-only length makes
            // the array sparse).
            if (o is not JsArray { IsSparse: false, Length: var length } || length != n)
                SetOrThrow(o, "length", n);
            return n;
        });
        r.Method(proto, "pop", 0, (t, _) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            if (n == 0)
            {
                SetOrThrow(o, "length", 0);
                return JsValue.Undefined;
            }
            if (o is JsArray arr && arr.TryGetDense((uint)(n - 1), out var last) && arr.SetLengthValue((uint)(n - 1)))
                return last;
            var key = Key(n - 1);
            var element = o.Get(key);
            DeleteOrThrow(o, key);
            SetOrThrow(o, "length", n - 1);
            return element;
        });
        r.Method(proto, "shift", 0, (t, _) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            if (n == 0)
            {
                SetOrThrow(o, "length", 0);
                return JsValue.Undefined;
            }
            var first = o.Get("0");
            for (double k = 1; k < n; k++)
            {
                var from = Key(k);
                if (o.HasProperty(from))
                    SetOrThrow(o, Key(k - 1), o.Get(from));
                else
                    DeleteOrThrow(o, Key(k - 1));
            }
            DeleteOrThrow(o, Key(n - 1));
            SetOrThrow(o, "length", n - 1);
            return first;
        });
        r.Method(proto, "unshift", 1, (t, a) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            int count = a.Length;
            if (count > 0)
            {
                if (n + count > 9007199254740991.0)
                    throw JsException.TypeError("Unshift would exceed the maximum length");
                for (double k = n; k > 0; k--)
                {
                    var from = Key(k - 1);
                    if (o.HasProperty(from))
                        SetOrThrow(o, Key(k + count - 1), o.Get(from));
                    else
                        DeleteOrThrow(o, Key(k + count - 1));
                }
                for (int j = 0; j < count; j++)
                    SetOrThrow(o, Key(j), a[j]);
            }
            SetOrThrow(o, "length", n + count);
            return n + count;
        });
        r.Method(proto, "slice", 2, (t, a) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            double k = RelativeIndex(Arg(a, 0), n, 0);
            double end = RelativeIndex(Arg(a, 1), n, n);
            double count = Math.Max(end - k, 0);
            var result = SpeciesCreate(r, o, count);
            double i = 0;
            for (; k < end; k++, i++)
            {
                var key = Key(k);
                if (o.HasProperty(key))
                    DefineOrThrow(result, Key(i), PropertyDescriptor.Data(o.Get(key), PropertyFlags.Default));
            }
            SetOrThrow(result, "length", i);
            return result;
        });
        r.Method(proto, "splice", 2, (t, a) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            double start = RelativeIndex(Arg(a, 0), n, 0);
            double deleteCount = a.Length == 0 ? 0 : a.Length == 1 ? n - start : Math.Min(Math.Max(Conversions.ToIntegerOrInfinity(a[1]), 0), n - start);
            int itemCount = Math.Max(a.Length - 2, 0);
            if (n + itemCount - deleteCount > 9007199254740991.0)
                throw JsException.TypeError("Splice would exceed the maximum length");
            var removed = SpeciesCreate(r, o, deleteCount);
            for (double k = 0; k < deleteCount; k++)
            {
                var from = Key(start + k);
                if (o.HasProperty(from))
                    DefineOrThrow(removed, Key(k), PropertyDescriptor.Data(o.Get(from), PropertyFlags.Default));
            }
            SetOrThrow(removed, "length", deleteCount);
            if (itemCount < deleteCount)
            {
                for (double k = start; k < n - deleteCount; k++)
                {
                    var from = Key(k + deleteCount);
                    if (o.HasProperty(from))
                        SetOrThrow(o, Key(k + itemCount), o.Get(from));
                    else
                        DeleteOrThrow(o, Key(k + itemCount));
                }
                for (double k = n; k > n - deleteCount + itemCount; k--)
                    DeleteOrThrow(o, Key(k - 1));
            }
            else if (itemCount > deleteCount)
            {
                for (double k = n - deleteCount; k > start; k--)
                {
                    var from = Key(k + deleteCount - 1);
                    if (o.HasProperty(from))
                        SetOrThrow(o, Key(k + itemCount - 1), o.Get(from));
                    else
                        DeleteOrThrow(o, Key(k + itemCount - 1));
                }
            }
            for (int j = 0; j < itemCount; j++)
                SetOrThrow(o, Key(start + j), a[j + 2]);
            SetOrThrow(o, "length", n - deleteCount + itemCount);
            return removed;
        });
        r.Method(proto, "concat", 1, (t, a) =>
        {
            var o = Conversions.ToObject(t);
            var result = SpeciesCreate(r, o, 0);
            double n = 0;
            void Add(JsValue e)
            {
                if (IsConcatSpreadable(e))
                {
                    var eo = (JsObject)e.O;
                    double len = Operators.LengthOf(eo);
                    if (n + len > 9007199254740991.0)
                        throw JsException.TypeError("Concat would exceed the maximum length");
                    for (double k = 0; k < len; k++, n++)
                    {
                        var key = Key(k);
                        if (eo.HasProperty(key))
                            DefineOrThrow(result, Key(n), PropertyDescriptor.Data(eo.Get(key), PropertyFlags.Default));
                    }
                }
                else
                {
                    if (n >= 9007199254740991.0)
                        throw JsException.TypeError("Concat would exceed the maximum length");
                    DefineOrThrow(result, Key(n++), PropertyDescriptor.Data(e, PropertyFlags.Default));
                }
            }
            Add(o);
            foreach (var e in a)
                Add(e);
            SetOrThrow(result, "length", n);
            return result;
        });
        r.Method(proto, "join", 1, (t, a) => Join(Conversions.ToObject(t), Arg(a, 0)));
        r.Method(proto, "toString", 0, (t, _) =>
        {
            var o = Conversions.ToObject(t);
            var join = o.Get("join");
            return join.O is JsFunction f ? f.Call0(o) : ObjectBuiltins.ToStringTag(o);
        });
        r.Method(proto, "toLocaleString", 0, (t, _) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            var sb = new StringBuilder();
            for (double k = 0; k < n; k++)
            {
                if (k > 0)
                    sb.Append(',');
                var e = o.Get(Key(k));
                if (!e.IsNullish)
                    sb.Append(Conversions.ToString(Operators.Call(Operators.GetV(e, "toLocaleString"), e, default)));
            }
            return sb.ToString();
        });
        r.Method(proto, "reverse", 0, (t, _) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            double middle = Math.Floor(n / 2);
            for (double lower = 0; lower != middle; lower++)
            {
                double upper = n - lower - 1;
                var lk = Key(lower);
                var uk = Key(upper);
                bool le = o.HasProperty(lk);
                var lv = le ? o.Get(lk) : default;
                bool ue = o.HasProperty(uk);
                var uv = ue ? o.Get(uk) : default;
                if (le && ue)
                {
                    SetOrThrow(o, lk, uv);
                    SetOrThrow(o, uk, lv);
                }
                else if (ue)
                {
                    SetOrThrow(o, lk, uv);
                    DeleteOrThrow(o, uk);
                }
                else if (le)
                {
                    DeleteOrThrow(o, lk);
                    SetOrThrow(o, uk, lv);
                }
            }
            return o;
        });
        r.Method(proto, "indexOf", 1, (t, a) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            if (n == 0)
                return -1;
            double k = Conversions.ToIntegerOrInfinity(Arg(a, 1));
            if (k >= n)
                return -1;
            if (k < 0)
                k = Math.Max(n + k, 0);
            var target = Arg(a, 0);
            for (; k < n; k++)
            {
                var key = Key(k);
                if (o.HasProperty(key) && Operators.StrictEquals(o.Get(key), target))
                    return k;
            }
            return -1;
        });
        r.Method(proto, "lastIndexOf", 1, (t, a) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            if (n == 0)
                return -1;
            double k = a.Length > 1 ? Conversions.ToIntegerOrInfinity(a[1]) : n - 1;
            k = k >= 0 ? Math.Min(k, n - 1) : n + k;
            var target = Arg(a, 0);
            for (; k >= 0; k--)
            {
                var key = Key(k);
                if (o.HasProperty(key) && Operators.StrictEquals(o.Get(key), target))
                    return k;
            }
            return -1;
        });
        r.Method(proto, "includes", 1, (t, a) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            if (n == 0)
                return false;
            double k = Conversions.ToIntegerOrInfinity(Arg(a, 1));
            if (k < 0)
                k = Math.Max(n + k, 0);
            for (; k < n; k++)
                if (Operators.SameValueZero(o.Get(Key(k)), Arg(a, 0)))
                    return true;
            return false;
        });
        r.Method(proto, "at", 1, (t, a) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            double k = Conversions.ToIntegerOrInfinity(Arg(a, 0));
            if (k < 0)
                k += n;
            return k < 0 || k >= n ? JsValue.Undefined : o.Get(Key(k));
        });
        r.Method(proto, "fill", 1, (t, a) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            double k = RelativeIndex(Arg(a, 1), n, 0);
            double end = RelativeIndex(Arg(a, 2), n, n);
            for (; k < end; k++)
                SetOrThrow(o, Key(k), Arg(a, 0));
            return o;
        });
        r.Method(proto, "copyWithin", 2, (t, a) =>
        {
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            double to = RelativeIndex(Arg(a, 0), n, 0);
            double from = RelativeIndex(Arg(a, 1), n, 0);
            double final = RelativeIndex(Arg(a, 2), n, n);
            double count = Math.Min(final - from, n - to);
            double dir = 1;
            if (from < to && to < from + count)
            {
                dir = -1;
                from += count - 1;
                to += count - 1;
            }
            for (; count > 0; count--, from += dir, to += dir)
            {
                var fk = Key(from);
                if (o.HasProperty(fk))
                    SetOrThrow(o, Key(to), o.Get(fk));
                else
                    DeleteOrThrow(o, Key(to));
            }
            return o;
        });

        // Iteration with a callback: forEach, map, filter, some, every, find*, reduce*.
        r.Method(proto, "forEach", 1, (t, a) =>
        {
            var (o, n, f) = Callback(t, a, "forEach");
            for (double k = 0; k < n; k++)
            {
                var key = Key(k);
                if (o.HasProperty(key))
                    f.Call3(Arg(a, 1), o.Get(key), k, o);
            }
            return JsValue.Undefined;
        });
        r.Method(proto, "map", 1, (t, a) =>
        {
            var (o, n, f) = Callback(t, a, "map");
            var result = SpeciesCreate(r, o, n);
            for (double k = 0; k < n; k++)
            {
                var key = Key(k);
                if (o.HasProperty(key))
                    DefineOrThrow(result, key, PropertyDescriptor.Data(f.Call3(Arg(a, 1), o.Get(key), k, o), PropertyFlags.Default));
            }
            return result;
        });
        r.Method(proto, "filter", 1, (t, a) =>
        {
            var (o, n, f) = Callback(t, a, "filter");
            var result = SpeciesCreate(r, o, 0);
            double to = 0;
            for (double k = 0; k < n; k++)
            {
                var key = Key(k);
                if (!o.HasProperty(key))
                    continue;
                var v = o.Get(key);
                if (Conversions.ToBoolean(f.Call3(Arg(a, 1), v, k, o)))
                    DefineOrThrow(result, Key(to++), PropertyDescriptor.Data(v, PropertyFlags.Default));
            }
            return result;
        });
        r.Method(proto, "some", 1, (t, a) =>
        {
            var (o, n, f) = Callback(t, a, "some");
            for (double k = 0; k < n; k++)
            {
                var key = Key(k);
                if (o.HasProperty(key) && Conversions.ToBoolean(f.Call3(Arg(a, 1), o.Get(key), k, o)))
                    return true;
            }
            return false;
        });
        r.Method(proto, "every", 1, (t, a) =>
        {
            var (o, n, f) = Callback(t, a, "every");
            for (double k = 0; k < n; k++)
            {
                var key = Key(k);
                if (o.HasProperty(key) && !Conversions.ToBoolean(f.Call3(Arg(a, 1), o.Get(key), k, o)))
                    return false;
            }
            return true;
        });
        r.Method(proto, "find", 1, (t, a) => Find(t, a, "find", fromEnd: false, index: false));
        r.Method(proto, "findIndex", 1, (t, a) => Find(t, a, "findIndex", fromEnd: false, index: true));
        r.Method(proto, "findLast", 1, (t, a) => Find(t, a, "findLast", fromEnd: true, index: false));
        r.Method(proto, "findLastIndex", 1, (t, a) => Find(t, a, "findLastIndex", fromEnd: true, index: true));
        r.Method(proto, "reduce", 1, (t, a) => Reduce(t, a, fromEnd: false));
        r.Method(proto, "reduceRight", 1, (t, a) => Reduce(t, a, fromEnd: true));
        r.Method(proto, "sort", 1, (t, a) =>
        {
            var compare = Arg(a, 0);
            if (!compare.IsUndefined && !Operators.IsCallable(compare))
                throw JsException.TypeError("The comparison function must be either a function or undefined");
            var o = Conversions.ToObject(t);
            double n = Operators.LengthOf(o);
            var items = new List<JsValue>();
            for (double k = 0; k < n; k++)
            {
                var key = Key(k);
                if (o.HasProperty(key))
                    items.Add(o.Get(key));
            }
            var sorted = SortValues(items, compare);
            int i = 0;
            for (; i < sorted.Length; i++)
                SetOrThrow(o, Key(i), sorted[i]);
            for (double k = i; k < n; k++)
                DeleteOrThrow(o, Key(k));
            return o;
        });
        InstallCopying(r, proto);
        r.Method(proto, "keys", 0, (t, _) => IteratorBuiltins.CreateArrayIterator(r, Conversions.ToObject(t), 0));
        r.Method(proto, "entries", 0, (t, _) => IteratorBuiltins.CreateArrayIterator(r, Conversions.ToObject(t), 2));
        var values = r.ArrayProtoValues = r.Method(proto, "values", 0, (t, _) => IteratorBuiltins.CreateArrayIterator(r, Conversions.ToObject(t), 1));
        proto.AddProperty(JsSymbol.Iterator, new JsValue(values), PropertyFlags.Hidden);

        var unscopables = new JsObject(Shape.Root(null, 0));
        foreach (string name in (string[])["at", "copyWithin", "entries", "fill", "find", "findIndex", "findLast", "findLastIndex", "flat", "flatMap", "includes", "keys", "toReversed", "toSorted", "toSpliced", "values"])
            unscopables.AddProperty(name, JsValue.True, PropertyFlags.Default);
        proto.AddProperty(JsSymbol.Unscopables, new JsValue(unscopables), PropertyFlags.Configurable);
    }

    static JsObject Construct(Realm r, ReadOnlySpan<JsValue> a, JsObject newTarget)
    {
        var proto = newTarget is null || newTarget == r.ArrayConstructor ? r.ArrayPrototype : PrototypeFrom(newTarget, r, static realm => realm.ArrayPrototype);
        var shape = Shape.Root(proto, 0);
        if (a.Length == 1 && a[0].IsNumber)
        {
            uint len = Conversions.ToUint32(a[0]);
            if (len != a[0].D)
                throw JsException.RangeError("Invalid array length");
            var arr = new JsArray(shape, (int)Math.Min(len, 1024u));
            arr.SetLengthValue(len);
            return arr;
        }
        return new JsArray(shape, a.ToArray());
    }

    static JsValue From(Realm r, JsValue c, JsValue items, JsValue mapFn, JsValue thisArg)
    {
        JsFunction mapper = null;
        if (!mapFn.IsUndefined)
            mapper = RequireCallable(mapFn, "Array.from");
        var usingIterator = Operators.GetMethod(items, JsSymbol.Iterator);
        if (usingIterator is not null)
        {
            var a = Operators.IsConstructor(c) ? Operators.Construct(c, default) : r.NewArray();
            var record = IteratorBuiltins.GetIterator(items);
            double k = 0;
            while (IteratorBuiltins.Step(record, out var v))
            {
                try
                {
                    if (mapper is not null)
                        v = mapper.Call2(thisArg, v, k);
                    DefineOrThrow(a, Key(k), PropertyDescriptor.Data(v, PropertyFlags.Default));
                }
                catch (JsException)
                {
                    IteratorBuiltins.CloseAfterThrow(record);
                    throw;
                }
                k++;
            }
            SetOrThrow(a, "length", k);
            return a;
        }
        var arrayLike = Conversions.ToObject(items);
        double n = Operators.LengthOf(arrayLike);
        var result = Operators.IsConstructor(c) ? Operators.Construct(c, [new JsValue(n)]) : r.NewArray();
        for (double k = 0; k < n; k++)
        {
            var v = arrayLike.Get(Key(k));
            if (mapper is not null)
                v = mapper.Call2(thisArg, v, k);
            DefineOrThrow(result, Key(k), PropertyDescriptor.Data(v, PropertyFlags.Default));
        }
        SetOrThrow(result, "length", n);
        return result;
    }

    static (JsObject, double, JsFunction) Callback(JsValue t, ReadOnlySpan<JsValue> a, string name)
    {
        var o = Conversions.ToObject(t);
        double n = Operators.LengthOf(o);
        var f = RequireCallable(Arg(a, 0), "Array.prototype." + name);
        return (o, n, f);
    }

    static JsValue Find(JsValue t, ReadOnlySpan<JsValue> a, string name, bool fromEnd, bool index)
    {
        var (o, n, f) = Callback(t, a, name);
        for (double i = 0; i < n; i++)
        {
            double k = fromEnd ? n - 1 - i : i;
            var v = o.Get(Key(k));
            if (Conversions.ToBoolean(f.Call3(Arg(a, 1), v, k, o)))
                return index ? k : v;
        }
        return index ? -1 : JsValue.Undefined;
    }

    static JsValue Reduce(JsValue t, ReadOnlySpan<JsValue> a, bool fromEnd)
    {
        var (o, n, f) = Callback(t, a, fromEnd ? "reduceRight" : "reduce");
        double k = fromEnd ? n - 1 : 0;
        double step = fromEnd ? -1 : 1;
        bool InRange(double i) => fromEnd ? i >= 0 : i < n;
        JsValue acc;
        if (a.Length > 1)
            acc = a[1];
        else
        {
            bool found = false;
            acc = default;
            for (; InRange(k) && !found; k += step)
            {
                var key = Key(k);
                if (o.HasProperty(key))
                {
                    acc = o.Get(key);
                    found = true;
                }
            }
            if (!found)
                throw JsException.TypeError("Reduce of empty array with no initial value");
        }
        for (; InRange(k); k += step)
        {
            var key = Key(k);
            if (o.HasProperty(key))
                acc = f.Call(JsValue.Undefined, [acc, o.Get(key), k, o]);
        }
        return acc;
    }

    const int JoinPartsLimit = 1 << 20;

    public static JsValue Join(JsObject o, JsValue separator)
    {
        double n = Operators.LengthOf(o);
        string sep = separator.IsUndefined ? "," : Conversions.ToString(separator);
        if (n <= JoinPartsLimit)
        {
            // Each element converted in order, then one string of the summed length.
            int count = (int)n;
            string[] parts = ArrayPool<string>.Shared.Rent(count);
            try
            {
                for (int k = 0; k < count; k++)
                {
                    var e = o is JsArray arr && arr.TryGetDense((uint)k, out var dense) ? dense : o.Get(Key(k));
                    parts[k] = e.IsNullish ? "" : Conversions.ToString(e);
                }
                return string.Join(sep, parts, 0, count);
            }
            finally
            {
                ArrayPool<string>.Shared.Return(parts, clearArray: true);
            }
        }
        var sb = new StringBuilder();
        for (double k = 0; k < n; k++)
        {
            if (k > 0)
                sb.Append(sep);
            JsValue e;
            if (o is JsArray arr && arr.TryGetDense((uint)k, out var dense))
                e = dense;
            else
                e = o.Get(Key(k));
            if (!e.IsNullish)
                sb.Append(Conversions.ToString(e));
        }
        return sb.ToString();
    }

    static bool IsConcatSpreadable(JsValue v)
    {
        if (v.O is not JsObject o)
            return false;
        var spreadable = o.Get(JsSymbol.IsConcatSpreadable);
        return spreadable.IsUndefined ? o.IsArray : Conversions.ToBoolean(spreadable);
    }

    /// <summary>ArraySpeciesCreate.</summary>
    static JsObject SpeciesCreate(Realm r, JsObject original, double length)
    {
        if (!original.IsArray)
            return ArrayCreate(r, length);
        var c = original.Get("constructor");
        if (c.O is JsObject { IsConstructor: true } cf && FunctionRealm(cf, r) is var realm && realm != r && cf == realm.ArrayConstructor)
            c = JsValue.Undefined;
        if (c.O is JsObject co)
        {
            c = co.Get(JsSymbol.Species);
            if (c.IsNull)
                c = JsValue.Undefined;
        }
        if (c.IsUndefined)
            return ArrayCreate(r, length);
        if (!Operators.IsConstructor(c))
            throw JsException.TypeError("object.constructor[Symbol.species] is not a constructor");
        return Operators.Construct(c, [new JsValue(length)]);
    }

    static JsArray ArrayCreate(Realm r, double length)
    {
        if (length > uint.MaxValue)
            throw JsException.RangeError("Invalid array length");
        var arr = r.NewArray((int)Math.Min(length, 1024));
        arr.SetLengthValue((uint)length);
        return arr;
    }

    /// <summary>SortCompare over the values, a stable merge sort; undefined last.</summary>
    static JsValue[] SortValues(List<JsValue> items, JsValue compare)
    {
        var defined = items.Where(v => !v.IsUndefined).ToArray();
        int undefinedCount = items.Count - defined.Length;
        int Compare(JsValue x, JsValue y)
        {
            if (!compare.IsUndefined)
            {
                double v = Conversions.ToNumber(((JsFunction)compare.O).Call2(JsValue.Undefined, x, y));
                return double.IsNaN(v) ? 0 : Math.Sign(v);
            }
            if (x.IsNumber && y.IsNumber && (int)x.D == x.D && (int)y.D == y.D && x.D >= 0 && y.D >= 0 && x.D < 10 && y.D < 10)
                return x.D.CompareTo(y.D);
            return string.CompareOrdinal(Conversions.ToString(x), Conversions.ToString(y));
        }
        var buffer = new JsValue[defined.Length];
        MergeSort(defined, buffer, 0, defined.Length, Compare);
        var result = new JsValue[items.Count];
        defined.CopyTo(result, 0);
        for (int i = 0; i < undefinedCount; i++)
            result[defined.Length + i] = JsValue.Undefined;
        return result;
    }

    internal static void MergeSort(JsValue[] a, JsValue[] tmp, int lo, int hi, Func<JsValue, JsValue, int> compare)
    {
        if (hi - lo < 2)
            return;
        if (hi - lo <= 8)
        {
            for (int i = lo + 1; i < hi; i++)
            {
                var v = a[i];
                int j = i - 1;
                while (j >= lo && compare(a[j], v) > 0)
                {
                    a[j + 1] = a[j];
                    j--;
                }
                a[j + 1] = v;
            }
            return;
        }
        int mid = (lo + hi) / 2;
        MergeSort(a, tmp, lo, mid, compare);
        MergeSort(a, tmp, mid, hi, compare);
        Array.Copy(a, lo, tmp, lo, hi - lo);
        int l = lo, rr = mid, k = lo;
        while (l < mid && rr < hi)
            a[k++] = compare(tmp[rr], tmp[l]) < 0 ? tmp[rr++] : tmp[l++];
        while (l < mid)
            a[k++] = tmp[l++];
        while (rr < hi)
            a[k++] = tmp[rr++];
    }
}
