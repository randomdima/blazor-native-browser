using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>A Map instance: its [[MapData]].</summary>
sealed class MapObject(Shape shape) : JsObject(shape)
{
    public readonly OrderedTable Data = new(hasValues: true);
}

/// <summary>A Set instance: its [[SetData]].</summary>
sealed class SetObject(Shape shape) : JsObject(shape)
{
    public OrderedTable Data = new(hasValues: false);
}

/// <summary>A WeakMap instance: its [[WeakMapData]], keyed by objects and unregistered symbols by identity.</summary>
sealed class WeakMapObject(Shape shape) : JsObject(shape)
{
    public readonly ConditionalWeakTable<object, StrongBox<JsValue>> Data = [];
}

/// <summary>A WeakSet instance: its [[WeakSetData]].</summary>
sealed class WeakSetObject(Shape shape) : JsObject(shape)
{
    public readonly ConditionalWeakTable<object, object> Data = [];
}

/// <summary>A Map or Set iterator (ECMA-262 §24.1.5, §24.2.6): the table, a live cursor into it, and what it yields.</summary>
sealed class CollectionIterator(Shape shape) : JsObject(shape)
{
    /// <summary>Null once the iterator has finished: it stays finished even if entries are added later.</summary>
    public OrderedTable Table;
    public OrderedTable.Cursor Cursor;
    public CollectionKind Kind;
    public bool OfMap;
}

enum CollectionKind { Keys, Values, Entries }

/// <summary>What the keyed collections share: construction from an iterable, the species getter, the iterator prototypes.</summary>
static class Collections
{
    public static void Install(Realm r)
    {
        MapBuiltins.Install(r);
        SetBuiltins.Install(r);
        WeakCollectionBuiltins.Install(r);
    }

    /// <summary>GetPrototypeFromConstructor with the intrinsic of <paramref name="newTarget"/>'s realm as the fallback.</summary>
    public static JsObject PrototypeFrom(JsObject newTarget, Realm realm, Func<Realm, JsObject> intrinsic) =>
        newTarget.Get("prototype").O as JsObject ?? intrinsic((newTarget as JsFunction)?.Realm ?? realm);

    public static void Species(Realm r, JsObject ctor)
    {
        var species = new NativeFunction(r, "get [Symbol.species]", 0, (t, _) => t);
        ctor.AddProperty(JsSymbol.Species, new JsValue(new Accessor(species, null)), PropertyFlags.Accessor | PropertyFlags.Configurable);
    }

    /// <summary>
    /// The iterable argument of the collection constructors (§24.1.1.1 steps 4–7, AddEntriesFromIterable §24.1.1.2):
    /// <paramref name="adderName"/> is looked up on the new object once, then called with each value, or with each
    /// entry's 0 and 1 when <paramref name="entries"/>; the iterator is closed when anything throws.
    /// </summary>
    public static void AddFromIterable(JsObject target, JsValue iterable, string adderName, bool entries)
    {
        if (iterable.IsNullish)
            return;
        var adder = target.Get(adderName);
        if (!Operators.IsCallable(adder))
            throw JsException.TypeError($"'{Conversions.ToDisplayString(adder)}' returned for property '{adderName}' of object is not a function");
        var record = IteratorBuiltins.GetIterator(iterable);
        while (IteratorBuiltins.Step(record, out var next))
        {
            try
            {
                if (!entries)
                    Operators.Call(adder, target, [next]);
                else if (next.O is JsObject entry)
                    Operators.Call(adder, target, [entry.Get("0"), entry.Get("1")]);
                else
                    throw JsException.TypeError($"Iterator value {Conversions.ToDisplayString(next)} is not an entry object");
            }
            catch (JsException)
            {
                IteratorBuiltins.CloseAfterThrow(record);
                throw;
            }
        }
    }

    public static JsObject IteratorPrototype(Realm r, string tag, bool ofMap)
    {
        var proto = new JsObject(Shape.Root(r.IteratorPrototype, 0));
        r.Method(proto, "next", 0, (t, _) =>
        {
            if (t.O is not CollectionIterator it || it.OfMap != ofMap)
                throw JsException.TypeError($"next method called on incompatible receiver {Conversions.ToDisplayString(t)}");
            if (it.Table is null)
                return IteratorBuiltins.Result(r, JsValue.Undefined, true);
            if (!it.Table.Next(ref it.Cursor, out var key, out var value))
            {
                it.Table = null;
                return IteratorBuiltins.Result(r, JsValue.Undefined, true);
            }
            return it.Kind switch
            {
                CollectionKind.Keys => IteratorBuiltins.Result(r, key, false),
                CollectionKind.Values => IteratorBuiltins.Result(r, value, false),
                _ => IteratorBuiltins.Result(r, r.NewArray([key, value]), false),
            };
        });
        proto.AddProperty(JsSymbol.ToStringTag, tag, PropertyFlags.Configurable);
        return proto;
    }

    public static JsValue CreateIterator(JsObject proto, OrderedTable table, CollectionKind kind, bool ofMap) =>
        new CollectionIterator(Shape.Root(proto, 0)) { Table = table, Cursor = table.Start(), Kind = kind, OfMap = ofMap };

    /// <summary>CanBeHeldWeakly (§9.13): objects and symbols not in the <c>Symbol.for</c> registry.</summary>
    public static bool CanBeHeldWeakly(JsValue v) => v.O is JsObject || v.O is JsSymbol { RegistryKey: null };
}
