using System.Runtime.CompilerServices;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// WeakMap and WeakSet (ECMA-262 §24.3, §24.4). Keys are held weakly by a <see cref="ConditionalWeakTable{TKey, TValue}"/>,
/// so an entry lives exactly as long as its key; keys compare by identity, which is SameValue for objects and symbols.
/// </summary>
static class WeakCollectionBuiltins
{
    static readonly object Present = new();

    public static void Install(Realm r)
    {
        InstallWeakMap(r);
        InstallWeakSet(r);
    }

    static void InstallWeakMap(Realm r)
    {
        var proto = r.WeakMapPrototype = r.NewObject();
        r.Constructor("WeakMap", 0, proto,
            (_, _) => throw JsException.TypeError("Constructor WeakMap requires 'new'"),
            (a, nt) =>
            {
                var map = new WeakMapObject(Shape.Root(Collections.PrototypeFrom(nt, r, static realm => realm.WeakMapPrototype), 0));
                Collections.AddFromIterable(map, Arg(a, 0), "set", entries: true);
                return map;
            });

        r.Method(proto, "delete", 1, (t, a) =>
        {
            var data = ThisMap(t, "delete");
            return Collections.CanBeHeldWeakly(Arg(a, 0)) && data.Remove(a[0].O);
        });
        r.Method(proto, "get", 1, (t, a) =>
        {
            var data = ThisMap(t, "get");
            return Collections.CanBeHeldWeakly(Arg(a, 0)) && data.TryGetValue(a[0].O, out var box) ? box.Value : JsValue.Undefined;
        });
        r.Method(proto, "getOrInsert", 2, (t, a) =>
        {
            var data = ThisMap(t, "getOrInsert");
            var key = WeakKey(Arg(a, 0));
            if (data.TryGetValue(key, out var box))
                return box.Value;
            data.Add(key, new StrongBox<JsValue>(Arg(a, 1)));
            return Arg(a, 1);
        });
        r.Method(proto, "getOrInsertComputed", 2, (t, a) =>
        {
            var data = ThisMap(t, "getOrInsertComputed");
            var key = WeakKey(Arg(a, 0));
            var callback = RequireCallable(Arg(a, 1), "WeakMap.prototype.getOrInsertComputed");
            if (data.TryGetValue(key, out var box))
                return box.Value;
            var value = callback.Call1(JsValue.Undefined, a[0]);
            data.AddOrUpdate(key, new StrongBox<JsValue>(value));
            return value;
        });
        r.Method(proto, "has", 1, (t, a) =>
        {
            var data = ThisMap(t, "has");
            return Collections.CanBeHeldWeakly(Arg(a, 0)) && data.TryGetValue(a[0].O, out _);
        });
        r.Method(proto, "set", 2, (t, a) =>
        {
            var data = ThisMap(t, "set");
            data.AddOrUpdate(WeakKey(Arg(a, 0)), new StrongBox<JsValue>(Arg(a, 1)));
            return t;
        });
        proto.AddProperty(JsSymbol.ToStringTag, "WeakMap", PropertyFlags.Configurable);
    }

    static void InstallWeakSet(Realm r)
    {
        var proto = r.WeakSetPrototype = r.NewObject();
        r.Constructor("WeakSet", 0, proto,
            (_, _) => throw JsException.TypeError("Constructor WeakSet requires 'new'"),
            (a, nt) =>
            {
                var set = new WeakSetObject(Shape.Root(Collections.PrototypeFrom(nt, r, static realm => realm.WeakSetPrototype), 0));
                Collections.AddFromIterable(set, Arg(a, 0), "add", entries: false);
                return set;
            });

        r.Method(proto, "add", 1, (t, a) =>
        {
            var data = ThisSet(t, "add");
            var value = Arg(a, 0);
            if (!Collections.CanBeHeldWeakly(value))
                throw JsException.TypeError($"Invalid value used in weak set: {Conversions.ToDisplayString(value)}");
            data.TryAdd(value.O, Present);
            return t;
        });
        r.Method(proto, "delete", 1, (t, a) =>
        {
            var data = ThisSet(t, "delete");
            return Collections.CanBeHeldWeakly(Arg(a, 0)) && data.Remove(a[0].O);
        });
        r.Method(proto, "has", 1, (t, a) =>
        {
            var data = ThisSet(t, "has");
            return Collections.CanBeHeldWeakly(Arg(a, 0)) && data.TryGetValue(a[0].O, out _);
        });
        proto.AddProperty(JsSymbol.ToStringTag, "WeakSet", PropertyFlags.Configurable);
    }

    static object WeakKey(JsValue key) => Collections.CanBeHeldWeakly(key)
        ? key.O
        : throw JsException.TypeError($"Invalid value used as weak map key: {Conversions.ToDisplayString(key)}");

    static ConditionalWeakTable<object, StrongBox<JsValue>> ThisMap(JsValue t, string method) =>
        (t.O as WeakMapObject)?.Data
        ?? throw JsException.TypeError($"Method WeakMap.prototype.{method} called on incompatible receiver {Conversions.ToDisplayString(t)}");

    static ConditionalWeakTable<object, object> ThisSet(JsValue t, string method) =>
        (t.O as WeakSetObject)?.Data
        ?? throw JsException.TypeError($"Method WeakSet.prototype.{method} called on incompatible receiver {Conversions.ToDisplayString(t)}");
}
