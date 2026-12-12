using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// The set methods of ECMA-262 §24.2.4 (ES2025): the other operand is any set-like (GetSetRecord), read through its
/// <c>size</c>, <c>has</c> and <c>keys</c>; which of the two is walked depends on their sizes, as the spec's steps say,
/// because the calls are observable. Results are plain Sets of the method's realm; no species lookup.
/// </summary>
static partial class SetBuiltins
{
    /// <summary>A Set Record (§24.2.1.1).</summary>
    readonly record struct SetRecord(JsObject Set, double Size, JsFunction Has, JsFunction Keys);

    static void InstallAlgebra(Realm r, JsObject proto)
    {
        r.Method(proto, "difference", 1, (t, a) =>
        {
            var data = This(t, "difference");
            var other = GetSetRecord(Arg(a, 0));
            var result = data.Copy();
            if (data.Count <= other.Size)
            {
                var cursor = result.Start();
                while (result.Next(ref cursor, out var e, out _))
                {
                    if (HasIn(other, e))
                        result.Remove(e);
                }
            }
            else
            {
                var keys = GetKeysIterator(other);
                while (IteratorBuiltins.Step(keys, out var next))
                    result.Remove(next);
            }
            return NewSet(r, result);
        });
        r.Method(proto, "intersection", 1, (t, a) =>
        {
            var data = This(t, "intersection");
            var other = GetSetRecord(Arg(a, 0));
            var result = new OrderedTable(hasValues: false);
            if (data.Count <= other.Size)
            {
                // Live over this set: has() may add or delete its entries (§24.2.4.9 step 5 notes).
                var cursor = data.Start();
                while (data.Next(ref cursor, out var e, out _))
                {
                    if (HasIn(other, e))
                        result.Add(e);
                }
            }
            else
            {
                var keys = GetKeysIterator(other);
                while (IteratorBuiltins.Step(keys, out var next))
                {
                    if (data.Has(next))
                        result.Add(next);
                }
            }
            return NewSet(r, result);
        });
        r.Method(proto, "isDisjointFrom", 1, (t, a) =>
        {
            var data = This(t, "isDisjointFrom");
            var other = GetSetRecord(Arg(a, 0));
            if (data.Count <= other.Size)
            {
                var cursor = data.Start();
                while (data.Next(ref cursor, out var e, out _))
                {
                    if (HasIn(other, e))
                        return false;
                }
                return true;
            }
            var keys = GetKeysIterator(other);
            while (IteratorBuiltins.Step(keys, out var next))
            {
                if (data.Has(next))
                {
                    IteratorBuiltins.Close(keys);
                    return false;
                }
            }
            return true;
        });
        r.Method(proto, "isSubsetOf", 1, (t, a) =>
        {
            var data = This(t, "isSubsetOf");
            var other = GetSetRecord(Arg(a, 0));
            if (data.Count > other.Size)
                return false;
            var cursor = data.Start();
            while (data.Next(ref cursor, out var e, out _))
            {
                if (!HasIn(other, e))
                    return false;
            }
            return true;
        });
        r.Method(proto, "isSupersetOf", 1, (t, a) =>
        {
            var data = This(t, "isSupersetOf");
            var other = GetSetRecord(Arg(a, 0));
            if (data.Count < other.Size)
                return false;
            var keys = GetKeysIterator(other);
            while (IteratorBuiltins.Step(keys, out var next))
            {
                if (!data.Has(next))
                {
                    IteratorBuiltins.Close(keys);
                    return false;
                }
            }
            return true;
        });
        r.Method(proto, "symmetricDifference", 1, (t, a) =>
        {
            var data = This(t, "symmetricDifference");
            var other = GetSetRecord(Arg(a, 0));
            var keys = GetKeysIterator(other);
            var result = data.Copy();
            while (IteratorBuiltins.Step(keys, out var next))
            {
                if (data.Has(next))
                    result.Remove(next);
                else
                    result.Add(next);
            }
            return NewSet(r, result);
        });
        r.Method(proto, "union", 1, (t, a) =>
        {
            var data = This(t, "union");
            var other = GetSetRecord(Arg(a, 0));
            var keys = GetKeysIterator(other);
            var result = data.Copy();
            while (IteratorBuiltins.Step(keys, out var next))
                result.Add(next);
            return NewSet(r, result);
        });
    }

    static JsValue NewSet(Realm r, OrderedTable data) => new SetObject(Shape.Root(r.SetPrototype, 0)) { Data = data };

    static bool HasIn(in SetRecord other, JsValue e) => Conversions.ToBoolean(other.Has.Call1(other.Set, e));

    /// <summary>GetSetRecord (§24.2.1.2).</summary>
    static SetRecord GetSetRecord(JsValue v)
    {
        if (v.O is not JsObject o)
            throw JsException.TypeError($"{Conversions.ToDisplayString(v)} is not a set-like object");
        double size = Conversions.ToNumber(o.Get("size"));
        if (double.IsNaN(size))
            throw JsException.TypeError("The 'size' property of a set-like must be a number");
        size = Conversions.ToIntegerOrInfinity(size);
        if (size < 0)
            throw JsException.RangeError("The 'size' property of a set-like must not be negative");
        var has = o.Get("has").O as JsFunction ?? throw JsException.TypeError("The 'has' property of a set-like must be a function");
        var keys = o.Get("keys").O as JsFunction ?? throw JsException.TypeError("The 'keys' property of a set-like must be a function");
        return new SetRecord(o, size, has, keys);
    }

    /// <summary>GetKeysIterator (§24.2.1.3): <c>next</c> is read once and must be callable.</summary>
    static IteratorBuiltins.Record GetKeysIterator(in SetRecord other)
    {
        if (other.Keys.Call0(other.Set).O is not JsObject iterator)
            throw JsException.TypeError("The 'keys' method of a set-like must return an object");
        var next = iterator.Get("next");
        if (!Operators.IsCallable(next))
            throw JsException.TypeError("The iterator returned by 'keys' must have a callable 'next' method");
        return new IteratorBuiltins.Record { Iterator = iterator, NextMethod = next };
    }
}
