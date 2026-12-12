using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Set, Set.prototype and %SetIteratorPrototype% (ECMA-262 §24.2); the set algebra methods in <c>SetAlgebra.cs</c>.</summary>
static partial class SetBuiltins
{
    public static void Install(Realm r)
    {
        var proto = r.SetPrototype = r.NewObject();
        var ctor = r.Constructor("Set", 0, proto,
            (_, _) => throw JsException.TypeError("Constructor Set requires 'new'"),
            (a, nt) =>
            {
                var set = new SetObject(Shape.Root(Collections.PrototypeFrom(nt, r, static realm => realm.SetPrototype), 0));
                Collections.AddFromIterable(set, Arg(a, 0), "add", entries: false);
                return set;
            });
        Collections.Species(r, ctor);

        r.Method(proto, "add", 1, (t, a) =>
        {
            This(t, "add").Add(Arg(a, 0));
            return t;
        });
        r.Method(proto, "clear", 0, (t, _) =>
        {
            This(t, "clear").Clear();
            return JsValue.Undefined;
        });
        r.Method(proto, "delete", 1, (t, a) => This(t, "delete").Remove(Arg(a, 0)));
        InstallAlgebra(r, proto);
        var iteratorProto = r.SetIteratorPrototype = Collections.IteratorPrototype(r, "Set Iterator", ofMap: false);
        r.Method(proto, "entries", 0, (t, _) => Collections.CreateIterator(iteratorProto, This(t, "entries"), CollectionKind.Entries, false));
        r.Method(proto, "forEach", 1, (t, a) =>
        {
            var data = This(t, "forEach");
            var callback = RequireCallable(Arg(a, 0), "Set.prototype.forEach");
            var thisArg = Arg(a, 1);
            var cursor = data.Start();
            while (data.Next(ref cursor, out var value, out _))
                callback.Call3(thisArg, value, value, t);
            return JsValue.Undefined;
        });
        r.Method(proto, "has", 1, (t, a) => This(t, "has").Has(Arg(a, 0)));
        r.Getter(proto, "size", (t, _) => This(t, "size").Count);
        var values = r.Method(proto, "values", 0, (t, _) => Collections.CreateIterator(iteratorProto, This(t, "values"), CollectionKind.Values, false));
        proto.AddProperty("keys", new JsValue(values), PropertyFlags.Hidden);
        proto.AddProperty(JsSymbol.Iterator, new JsValue(values), PropertyFlags.Hidden);
        proto.AddProperty(JsSymbol.ToStringTag, "Set", PropertyFlags.Configurable);
    }

    static OrderedTable This(JsValue t, string method) =>
        (t.O as SetObject)?.Data
        ?? throw JsException.TypeError($"Method Set.prototype.{method} called on incompatible receiver {Conversions.ToDisplayString(t)}");
}
