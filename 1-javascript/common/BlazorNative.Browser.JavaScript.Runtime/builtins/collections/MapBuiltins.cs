using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Map, Map.prototype and %MapIteratorPrototype% (ECMA-262 §24.1).</summary>
static class MapBuiltins
{
    public static void Install(Realm r)
    {
        var proto = r.MapPrototype = r.NewObject();
        var ctor = r.Constructor("Map", 0, proto,
            (_, _) => throw JsException.TypeError("Constructor Map requires 'new'"),
            (a, nt) =>
            {
                var map = new MapObject(Shape.Root(Collections.PrototypeFrom(nt, r, static realm => realm.MapPrototype), 0));
                Collections.AddFromIterable(map, Arg(a, 0), "set", entries: true);
                return map;
            });
        Collections.Species(r, ctor);
        r.Method(ctor, "groupBy", 2, (_, a) => GroupBy(r, Arg(a, 0), Arg(a, 1)));

        r.Method(proto, "clear", 0, (t, _) =>
        {
            This(t, "clear").Clear();
            return JsValue.Undefined;
        });
        r.Method(proto, "delete", 1, (t, a) => This(t, "delete").Remove(Arg(a, 0)));
        var iteratorProto = r.MapIteratorPrototype = Collections.IteratorPrototype(r, "Map Iterator", ofMap: true);
        var entries = r.Method(proto, "entries", 0, (t, _) => Collections.CreateIterator(iteratorProto, This(t, "entries"), CollectionKind.Entries, true));
        r.Method(proto, "forEach", 1, (t, a) =>
        {
            var data = This(t, "forEach");
            var callback = RequireCallable(Arg(a, 0), "Map.prototype.forEach");
            var thisArg = Arg(a, 1);
            var cursor = data.Start();
            while (data.Next(ref cursor, out var key, out var value))
                callback.Call3(thisArg, value, key, t);
            return JsValue.Undefined;
        });
        r.Method(proto, "get", 1, (t, a) => This(t, "get").TryGet(Arg(a, 0), out var value) ? value : JsValue.Undefined);
        r.Method(proto, "getOrInsert", 2, (t, a) =>
        {
            var data = This(t, "getOrInsert");
            if (data.TryGet(Arg(a, 0), out var value))
                return value;
            data.Set(Arg(a, 0), Arg(a, 1));
            return Arg(a, 1);
        });
        r.Method(proto, "getOrInsertComputed", 2, (t, a) =>
        {
            var data = This(t, "getOrInsertComputed");
            var callback = RequireCallable(Arg(a, 1), "Map.prototype.getOrInsertComputed");
            var key = OrderedTable.Canonicalize(Arg(a, 0));
            if (data.TryGet(key, out var value))
                return value;
            // The callback may have added the key itself: its result overwrites that entry.
            value = callback.Call1(JsValue.Undefined, key);
            data.Set(key, value);
            return value;
        });
        r.Method(proto, "has", 1, (t, a) => This(t, "has").Has(Arg(a, 0)));
        r.Method(proto, "keys", 0, (t, _) => Collections.CreateIterator(iteratorProto, This(t, "keys"), CollectionKind.Keys, true));
        r.Method(proto, "set", 2, (t, a) =>
        {
            This(t, "set").Set(Arg(a, 0), Arg(a, 1));
            return t;
        });
        r.Getter(proto, "size", (t, _) => This(t, "size").Count);
        r.Method(proto, "values", 0, (t, _) => Collections.CreateIterator(iteratorProto, This(t, "values"), CollectionKind.Values, true));
        proto.AddProperty(JsSymbol.Iterator, new JsValue(entries), PropertyFlags.Hidden);
        proto.AddProperty(JsSymbol.ToStringTag, "Map", PropertyFlags.Configurable);
    }

    static OrderedTable This(JsValue t, string method) =>
        (t.O as MapObject)?.Data
        ?? throw JsException.TypeError($"Method Map.prototype.{method} called on incompatible receiver {Conversions.ToDisplayString(t)}");

    /// <summary>Map.groupBy (§24.1.2.1): GroupBy with key coercion "zero", groups in the order their keys first appear.</summary>
    static JsValue GroupBy(Realm r, JsValue items, JsValue callback)
    {
        RequireObjectCoercible(items, "Map.groupBy");
        var fn = RequireCallable(callback, "Map.groupBy");
        var groups = new OrderedTable(hasValues: true);
        var lists = new List<List<JsValue>>();
        var record = IteratorBuiltins.GetIterator(items);
        for (double k = 0; IteratorBuiltins.Step(record, out var value); k++)
        {
            JsValue key;
            try
            {
                if (k >= 9007199254740991)
                    throw JsException.TypeError("Too many elements to group");
                key = fn.Call2(JsValue.Undefined, value, k);
            }
            catch (JsException)
            {
                IteratorBuiltins.CloseAfterThrow(record);
                throw;
            }
            if (groups.TryGet(key, out var at))
            {
                lists[(int)at.D].Add(value);
            }
            else
            {
                groups.Set(key, lists.Count);
                lists.Add([value]);
            }
        }
        var map = new MapObject(Shape.Root(r.MapPrototype, 0));
        var cursor = groups.Start();
        while (groups.Next(ref cursor, out var key, out var at))
            map.Data.Set(key, r.NewArray(lists[(int)at.D].ToArray()));
        return map;
    }
}
