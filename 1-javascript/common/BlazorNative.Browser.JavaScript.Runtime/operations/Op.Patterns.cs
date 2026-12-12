namespace BlazorNative.Browser.JavaScript;

/// <summary>Destructuring, spread and rest: what compiled code calls for patterns, <c>...x</c> in literals and calls, and
/// rest parameters.</summary>
public static partial class Op
{
    // ---- array patterns (IteratorBindingInitialization, IteratorDestructuringAssignmentEvaluation)

    /// <summary>IteratorStep for a pattern element: false (and undefined) once done; an abrupt <c>next</c> marks the
    /// record done, so the pattern does not close it.</summary>
    public static bool DestructureNext(ForOfIterator it, out JsValue value)
    {
        if (it.Array is not null)
            return ForOfNext(it, out value) || SetUndefined(out value);
        if (it.Record is not { Done: false } record)
        {
            value = JsValue.Undefined;
            return false;
        }
        try
        {
            return IteratorBuiltins.Step(record, out value);
        }
        catch
        {
            record.Done = true;
            throw;
        }
    }

    static bool SetUndefined(out JsValue value)
    {
        value = JsValue.Undefined;
        return false;
    }

    /// <summary>A rest element: the iterator's remaining values in a new array.</summary>
    public static JsValue DestructureRest(ForOfIterator it, Realm realm)
    {
        var array = realm.NewArray();
        while (DestructureNext(it, out var v))
            array.Push(v);
        return new JsValue(array);
    }

    /// <summary>The end of an array pattern that completed normally: IteratorClose unless the iterator is done.</summary>
    public static void DestructureClose(ForOfIterator it)
    {
        if (it.Record is { Done: false } r)
        {
            r.Done = true;
            IteratorBuiltins.Close(r);
        }
        it.Array = null;
    }

    // ---- object patterns

    /// <summary>RequireObjectCoercible of the value an object pattern destructures.</summary>
    public static JsValue RequireDestructurable(JsValue v)
    {
        if (v.IsNullish)
            throw JsException.TypeError($"Cannot destructure '{Conversions.ToDisplayString(v)}' as it is {(v.IsNull ? "null" : "undefined")}.");
        return v;
    }

    /// <summary>GetV of a pattern property with a key already converted.</summary>
    public static JsValue PatternGet(JsValue v, object key) => Operators.GetV(v, key);

    public static List<object> NewKeyList() => [];

    public static void AddKey(List<object> keys, object key) => keys.Add(key);

    /// <summary>An object rest element: a new object with the source's own enumerable properties but the excluded keys
    /// (CopyDataProperties).</summary>
    public static JsValue ObjectRest(JsValue source, List<object> excluded, Realm realm)
    {
        var target = realm.NewObject();
        CopyDataProperties(target, source, excluded);
        return new JsValue(target);
    }

    /// <summary>CopyDataProperties: <c>{...source}</c> in a literal, or an object rest element.</summary>
    public static void CopyDataProperties(JsObject target, JsValue source, List<object> excluded = null)
    {
        if (source.IsNullish)
            return;
        var from = Conversions.ToObject(source);
        foreach (var key in from.OwnPropertyKeys())
        {
            if (excluded is not null && excluded.Exists(k => KeyComparer.Instance.Equals(k, key)))
                continue;
            if (from.GetOwnProperty(key, out var d) && d.Enumerable)
                target.CreateDataProperty(key, from.Get(key, source.IsObject ? source : new JsValue(from)));
        }
    }

    /// <summary><c>{...source}</c> in an object literal.</summary>
    public static void SpreadInto(JsObject target, JsValue source) => CopyDataProperties(target, source);

    // ---- spread in array literals and argument lists

    public static List<JsValue> NewValueList() => [];

    public static void AddValue(List<JsValue> list, JsValue v) => list.Add(v);

    public static void AddHole(List<JsValue> list) => list.Add(JsValue.Hole);

    /// <summary><c>...iterable</c>: every value the iterator gives, in order.</summary>
    public static void AddSpread(List<JsValue> list, JsValue iterable, Realm realm)
    {
        var it = ForOfStart(iterable, realm);
        if (it.Array is { } a)
        {
            for (uint i = 0; i < a.Length; i++)
                list.Add(a.TryGetDense(i, out var v) ? v : a.Get(Conversions.IndexToString(i)));
            return;
        }
        while (ForOfNext(it, out var value))
            list.Add(value);
    }

    public static JsValue[] ValueArray(List<JsValue> list) => list.ToArray();

    public static JsValue ArrayFromList(List<JsValue> list, Realm realm) => new(realm.NewArray(list.ToArray()));

    /// <summary>A rest parameter: the arguments from <paramref name="start"/> on, in a new array.</summary>
    public static JsValue RestArguments(JsValue[] args, int start, Realm realm) =>
        new(realm.NewArray(start < args.Length ? args[start..] : []));
}
