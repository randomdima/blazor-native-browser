using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Object and Object.prototype (ECMA-262 §20.1).</summary>
static class ObjectBuiltins
{
    public static void Install(Realm r)
    {
        var proto = r.ObjectPrototype;
        var ctor = r.Constructor("Object", 1, proto,
            (_, args) => Arg(args, 0).IsNullish ? r.NewObject() : Conversions.ToObject(args[0]),
            (args, nt) =>
            {
                if (nt != r.ObjectConstructor)
                    return new JsObject(Shape.Root(PrototypeFrom(nt, r, static realm => realm.ObjectPrototype), 0));
                return Arg(args, 0).IsNullish ? r.NewObject() : Conversions.ToObject(args[0]);
            });
        r.ObjectConstructor = ctor;

        r.Method(ctor, "getPrototypeOf", 1, (_, a) => Proto(Conversions.ToObject(Arg(a, 0)).GetPrototypeOf()));
        r.Method(ctor, "setPrototypeOf", 2, (_, a) =>
        {
            var o = RequireObjectCoercible(Arg(a, 0), "Object.setPrototypeOf");
            var p = Arg(a, 1);
            if (!p.IsObject && !p.IsNull)
                throw JsException.TypeError("Object prototype may only be an Object or null");
            if (o.O is JsObject obj && !obj.SetPrototypeOf(p.AsObject))
                throw JsException.TypeError("Cyclic or non-extensible [[SetPrototypeOf]]");
            return o;
        });
        r.Method(ctor, "create", 2, (_, a) =>
        {
            var p = Arg(a, 0);
            if (!p.IsObject && !p.IsNull)
                throw JsException.TypeError("Object prototype may only be an Object or null");
            var o = new JsObject(Shape.Root(p.AsObject, 0));
            if (!Arg(a, 1).IsUndefined)
                DefineProperties(o, a[1]);
            return o;
        });
        r.Method(ctor, "defineProperty", 3, (_, a) =>
        {
            var o = RequireObject(Arg(a, 0), "Object.defineProperty");
            var key = Conversions.ToPropertyKey(Arg(a, 1));
            DefineOrThrow(o, key, ToDescriptor(Arg(a, 2)));
            return a[0];
        });
        r.Method(ctor, "defineProperties", 2, (_, a) =>
        {
            DefineProperties(RequireObject(Arg(a, 0), "Object.defineProperties"), Arg(a, 1));
            return a[0];
        });
        r.Method(ctor, "getOwnPropertyDescriptor", 2, (_, a) =>
        {
            var o = Conversions.ToObject(Arg(a, 0));
            var key = Conversions.ToPropertyKey(Arg(a, 1));
            return o.GetOwnProperty(key, out var d) ? FromDescriptor(r, d) : JsValue.Undefined;
        });
        r.Method(ctor, "getOwnPropertyDescriptors", 1, (_, a) =>
        {
            var o = Conversions.ToObject(Arg(a, 0));
            var result = r.NewObject();
            foreach (var key in o.OwnPropertyKeys())
                if (o.GetOwnProperty(key, out var d))
                    result.CreateDataProperty(key, FromDescriptor(r, d));
            return result;
        });
        r.Method(ctor, "getOwnPropertyNames", 1, (_, a) =>
            KeysOf(r, Conversions.ToObject(Arg(a, 0)), symbols: false));
        r.Method(ctor, "getOwnPropertySymbols", 1, (_, a) =>
            KeysOf(r, Conversions.ToObject(Arg(a, 0)), symbols: true));
        r.Method(ctor, "keys", 1, (_, a) =>
        {
            var o = Conversions.ToObject(Arg(a, 0));
            if (o.CachedEnumerableOwnKeys() is not { } cached)
                return r.NewArray(EnumerableOwn(o).Select(k => new JsValue(k)));
            var items = new JsValue[cached.Length];
            for (int i = 0; i < cached.Length; i++)
                items[i] = new JsValue(cached[i]);
            return r.NewArray(items);
        });
        r.Method(ctor, "values", 1, (_, a) =>
        {
            var o = Conversions.ToObject(Arg(a, 0));
            return r.NewArray(EnumerableOwn(o).Select(k => o.Get(k)));
        });
        r.Method(ctor, "entries", 1, (_, a) =>
        {
            var o = Conversions.ToObject(Arg(a, 0));
            return r.NewArray(EnumerableOwn(o).Select(k => new JsValue(r.NewArray([new JsValue(k), o.Get(k)]))));
        });
        r.Method(ctor, "assign", 2, (_, a) =>
        {
            var target = Conversions.ToObject(Arg(a, 0));
            for (int i = 1; i < a.Length; i++)
            {
                if (a[i].IsNullish)
                    continue;
                var from = Conversions.ToObject(a[i]);
                if (from.CachedEnumerableOwnKeys(out bool symbols) is { } cached && !symbols)
                {
                    // A getter or a setter of the target can change the source: a key is checked again once its shape moved.
                    Shape shape = from.Shape;
                    foreach (string key in cached)
                        if (from.Shape == shape || from.GetOwnProperty(key, out var d) && d.Enumerable)
                            SetOrThrow(target, key, Op.GetByKey(from, key));
                    continue;
                }
                foreach (var key in from.OwnPropertyKeys())
                    if (from.GetOwnProperty(key, out var d) && d.Enumerable)
                        SetOrThrow(target, key, Op.GetByKey(from, key));
            }
            return target;
        });
        r.Method(ctor, "is", 2, (_, a) => Operators.SameValue(Arg(a, 0), Arg(a, 1)));
        r.Method(ctor, "preventExtensions", 1, (_, a) =>
        {
            if (Arg(a, 0).O is JsObject o && !o.PreventExtensions())
                throw JsException.TypeError("Cannot prevent extensions");
            return Arg(a, 0);
        });
        r.Method(ctor, "isExtensible", 1, (_, a) => Arg(a, 0).O is JsObject o && o.IsExtensible());
        r.Method(ctor, "freeze", 1, (_, a) => SetIntegrity(Arg(a, 0), frozen: true));
        r.Method(ctor, "seal", 1, (_, a) => SetIntegrity(Arg(a, 0), frozen: false));
        r.Method(ctor, "isFrozen", 1, (_, a) => TestIntegrity(Arg(a, 0), frozen: true));
        r.Method(ctor, "isSealed", 1, (_, a) => TestIntegrity(Arg(a, 0), frozen: false));
        r.Method(ctor, "fromEntries", 1, (_, a) =>
        {
            var result = r.NewObject();
            IteratorBuiltins.ForEach(RequireObjectCoercible(Arg(a, 0), "Object.fromEntries"), entry =>
            {
                if (entry.O is not JsObject e)
                    throw JsException.TypeError("Iterator value is not an entry object");
                var key = e.Get("0");
                var value = e.Get("1");
                result.CreateDataProperty(Conversions.ToPropertyKey(key), value);
            });
            return result;
        });
        r.Method(ctor, "hasOwn", 2, (_, a) => Conversions.ToObject(Arg(a, 0)).HasOwnProperty(Conversions.ToPropertyKey(Arg(a, 1))));
        r.Method(ctor, "groupBy", 2, (_, a) =>
        {
            var result = new JsObject(Shape.Root(null, 0));
            foreach (var (key, items) in GroupBy(Arg(a, 0), Arg(a, 1), static k => Conversions.ToPropertyKey(k), EqualityComparer<object>.Default))
                result.CreateDataProperty(key, r.NewArray(items));
            return result;
        });
        AnnexB.InstallLegacyAccessors(r, proto);

        r.Method(proto, "hasOwnProperty", 1, (t, a) =>
        {
            var key = Conversions.ToPropertyKey(Arg(a, 0));
            return Conversions.ToObject(t).HasOwnProperty(key);
        });
        r.Method(proto, "isPrototypeOf", 1, (t, a) =>
        {
            if (Arg(a, 0).O is not JsObject v)
                return false;
            var o = Conversions.ToObject(t);
            for (v = v.GetPrototypeOf(); v is not null; v = v.GetPrototypeOf())
                if (v == o)
                    return true;
            return false;
        });
        r.Method(proto, "propertyIsEnumerable", 1, (t, a) =>
        {
            var key = Conversions.ToPropertyKey(Arg(a, 0));
            return Conversions.ToObject(t).GetOwnProperty(key, out var d) && d.Enumerable;
        });
        r.Method(proto, "toString", 0, (t, _) => ToStringTag(t));
        r.Method(proto, "toLocaleString", 0, (t, _) =>
        {
            var f = Operators.GetV(t, "toString");
            return Operators.Call(f, t, default);
        });
        r.Method(proto, "valueOf", 0, (t, _) => Conversions.ToObject(t));
        r.Getter(proto, "__proto__",
            (t, _) => Proto(Conversions.ToObject(t).GetPrototypeOf()),
            (t, a) =>
            {
                RequireObjectCoercible(t, "Object.prototype.__proto__");
                var p = Arg(a, 0);
                if ((p.IsObject || p.IsNull) && t.O is JsObject o && !o.SetPrototypeOf(p.AsObject))
                    throw JsException.TypeError("Cyclic or non-extensible [[SetPrototypeOf]]");
                return JsValue.Undefined;
            });
    }

    static JsValue Proto(JsObject p) => p is null ? JsValue.Null : new JsValue(p);

    /// <summary>GroupBy (§7.3.35): the groups in first-seen order, keyed by <paramref name="toKey"/> of the callback's results.</summary>
    public static List<(TKey Key, List<JsValue> Items)> GroupBy<TKey>(JsValue items, JsValue callback, Func<JsValue, TKey> toKey, IEqualityComparer<TKey> comparer)
    {
        RequireObjectCoercible(items, "groupBy");
        var f = RequireCallable(callback, "groupBy");
        var groups = new List<(TKey, List<JsValue>)>();
        var index = new Dictionary<TKey, int>(comparer);
        double k = 0;
        IteratorBuiltins.ForEach(items, value =>
        {
            var key = toKey(f.Call2(JsValue.Undefined, value, k++));
            if (!index.TryGetValue(key, out int i))
            {
                index[key] = i = groups.Count;
                groups.Add((key, []));
            }
            groups[i].Item2.Add(value);
        });
        return groups;
    }

    /// <summary>GetOwnPropertyKeys (§20.1.2.11.1): an array of the own string keys, or of the symbols.</summary>
    static JsArray KeysOf(Realm r, JsObject o, bool symbols)
    {
        List<object> keys = o.OwnPropertyKeys();
        int count = 0;
        foreach (object key in keys)
            if (Wanted(key))
                count++;
        var items = new JsValue[count];
        int at = 0;
        foreach (object key in keys)
            if (Wanted(key))
                items[at++] = new JsValue(key);
        return r.NewArray(items);

        bool Wanted(object key) => symbols ? key is JsSymbol : key is string;
    }

    public static IEnumerable<object> EnumerableOwn(JsObject o)
    {
        foreach (var key in o.OwnPropertyKeys())
            if (key is string && o.GetOwnProperty(key, out var d) && d.Enumerable)
                yield return key;
    }

    static void DefineProperties(JsObject o, JsValue properties)
    {
        var props = Conversions.ToObject(properties);
        var descriptors = new List<(object, PropertyDescriptor)>();
        foreach (var key in props.OwnPropertyKeys())
            if (props.GetOwnProperty(key, out var d) && d.Enumerable)
                descriptors.Add((key, ToDescriptor(props.Get(key))));
        foreach (var (key, d) in descriptors)
            DefineOrThrow(o, key, d);
    }

    static JsValue SetIntegrity(JsValue v, bool frozen)
    {
        if (v.O is not JsObject o)
            return v;
        if (!o.PreventExtensions())
            throw JsException.TypeError("Cannot prevent extensions");
        foreach (var key in o.OwnPropertyKeys())
        {
            var d = new PropertyDescriptor { Configurable = false, Present = PropertyDescriptor.Fields.Configurable };
            if (frozen && o.GetOwnProperty(key, out var current) && !current.IsAccessor)
            {
                d.Writable = false;
                d.Present |= PropertyDescriptor.Fields.Writable;
            }
            DefineOrThrow(o, key, d);
        }
        return v;
    }

    static bool TestIntegrity(JsValue v, bool frozen)
    {
        if (v.O is not JsObject o)
            return true;
        if (o.IsExtensible())
            return false;
        foreach (var key in o.OwnPropertyKeys())
        {
            if (!o.GetOwnProperty(key, out var d))
                continue;
            if (d.Configurable || frozen && d.IsData && d.Writable)
                return false;
        }
        return true;
    }

    /// <summary>Object.prototype.toString (§20.1.3.6).</summary>
    public static JsValue ToStringTag(JsValue t)
    {
        if (t.IsUndefined)
            return "[object Undefined]";
        if (t.IsNull)
            return "[object Null]";
        var o = Conversions.ToObject(t);
        string builtin = o.BuiltinTag;
        var tag = o.Get(JsSymbol.ToStringTag);
        return "[object " + (tag.O as string ?? builtin) + "]";
    }
}
