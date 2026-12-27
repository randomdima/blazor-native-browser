using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>How a <see cref="Shape"/> is shared.</summary>
public enum ShapeKind : byte
{
    /// <summary>In a transition tree rooted per prototype and inline capacity; immutable; shared by every object that
    /// gained the same properties in the same order.</summary>
    Shared,
    /// <summary>An object used as a prototype: its own shape, replaced (never changed) when its layout changes. Inline
    /// caches may hold it, but never for a store: every change to a prototype bumps <see cref="Shape.Epoch"/>.</summary>
    Prototype,
    /// <summary>Properties in the shape's own <see cref="PropertyMap"/>, changed in place; inline caches never hold it.</summary>
    Dictionary,
    /// <summary>A closure whose own properties (<c>length</c>, <c>name</c>, <c>prototype</c>…) are not made yet
    /// (<see cref="ScriptFunction.Settle"/>): it has no slots, and one such shape serves every closure of a prototype.
    /// Inline caches may hold it for what they find on the prototype chain, never for a store or one of those keys.</summary>
    Closure,
}

/// <summary>
/// A hidden class (Browser-Plan §4.1): the prototype, the inline slot capacity of the objects using it, and the ordered
/// property keys with their attributes; property <c>i</c> lives in slot <c>i</c>. An object with a <see cref="ShapeKind.Dictionary"/>
/// shape keeps its properties in <see cref="Map"/> instead.
/// </summary>
/// <remarks>
/// Inline caches cache a receiver's shape. A property found on a prototype is cached with <see cref="Epoch"/>, which every
/// change to any object used as a prototype bumps; prototypes are marked when the first shape rooted on them is made.
/// </remarks>
public sealed class Shape
{
    /// <summary>A shared shape with this many properties sends the next one to dictionary mode.</summary>
    public const int MaxShared = 64;

    /// <summary>Bumped by every change to an object used as a prototype; a cached prototype hit is valid while it is unchanged.</summary>
    public static int Epoch;

    public JsObject Proto { get; private set; }
    public readonly int InlineCapacity;
    public readonly int Count;
    public readonly ShapeKind Kind;
    /// <summary>Only for a dictionary shape: its object has [[IsHTMLDDA]] (Annex B §B.3.6, <c>document.all</c>).</summary>
    public bool HtmlDda;
    /// <summary>Only for a dictionary shape: whether properties may be added (shared and prototype shapes always allow it).</summary>
    public bool Extensible = true;
    public readonly PropertyMap Map;

    /// <summary>Not for a dictionary shape: its ordinary objects' own enumerable string keys, made at first use
    /// (<see cref="JsObject.CachedEnumerableOwnKeys"/>); valid for the shape's life, as its keys and flags never change.</summary>
    internal string[] EnumerableOwnKeys;
    /// <summary>Whether its objects have symbol keys, which <see cref="EnumerableOwnKeys"/> leaves out; set with it.</summary>
    internal bool OwnSymbolKeys;
    /// <summary>Not for a dictionary shape: the keys a <c>for-in</c> over its ordinary objects visits, with the prototype
    /// chain they were taken from (<see cref="Op.ForInIterator"/>).</summary>
    internal Op.ForInKeys ForInKeys;
    /// <summary>Not for a dictionary shape: what keyed and megamorphic accesses through it found; null until the second.</summary>
    internal ShapeLookups Lookups;
    /// <summary>A keyed or megamorphic access has looked a key up in it.</summary>
    internal bool LookedUp;

    /// <summary>The keys and flags of this shape's first <see cref="Count"/> slots, shared along its transition chain.</summary>
    readonly ShapeStorage storage;
    object lastKey;
    PropertyFlags lastFlags;
    Shape lastNext;
    Dictionary<(object, PropertyFlags), Shape> transitions;

    Shape(JsObject proto, int inlineCapacity, ShapeStorage storage, int count, ShapeKind kind)
    {
        Proto = proto;
        InlineCapacity = inlineCapacity;
        this.storage = storage;
        Count = count;
        Kind = kind;
        if (kind == ShapeKind.Dictionary)
            Map = new PropertyMap();
    }

    public bool IsDictionary => Kind == ShapeKind.Dictionary;
    public bool IsPrototype => Kind == ShapeKind.Prototype || isPrototypeDictionary;
    bool isPrototypeDictionary;

    /// <summary>The empty shared shape of objects with <paramref name="proto"/> and <paramref name="inlineCapacity"/> inline slots.</summary>
    public static Shape Root(JsObject proto, int inlineCapacity)
    {
        if (proto is null)
            return NullRoots[PresetObjects.CapacityIndex(inlineCapacity)];
        var roots = proto.RootShapes;
        if (roots is null)
            proto.RootShapes = roots = new Shape[PresetObjects.Capacities.Length];
        int i = PresetObjects.CapacityIndex(inlineCapacity);
        if (roots[i] is { } root)
            return root;
        proto.BecomePrototype();
        return roots[i] = new Shape(proto, inlineCapacity, new ShapeStorage(), 0, ShapeKind.Shared);
    }

    /// <summary>The <see cref="ShapeKind.Closure"/> shape of functions inheriting from <paramref name="proto"/>.</summary>
    internal static Shape NewClosure(JsObject proto)
    {
        Root(proto, 0);
        // The properties not made yet are none of them enumerable.
        return new Shape(proto, 0, new ShapeStorage(), 0, ShapeKind.Closure) { EnumerableOwnKeys = [] };
    }

    static readonly Shape[] NullRoots = PresetObjects.Capacities.Select(c => new Shape(null, c, new ShapeStorage(), 0, ShapeKind.Shared)).ToArray();

    public static Shape NewDictionary(JsObject proto, int inlineCapacity)
    {
        proto?.BecomePrototype();
        return new Shape(proto, inlineCapacity, null, 0, ShapeKind.Dictionary);
    }

    public object KeyAt(int i) => storage.Keys[i];
    public PropertyFlags FlagsAt(int i) => storage.Flags[i];

    /// <summary>The slot of <paramref name="key"/>, or -1; not for a dictionary shape.</summary>
    public int IndexOf(object key)
    {
        int from = 0;
        if (Count > ShapeStorage.ScanLimit)
        {
            var index = storage.IndexFor(Count);
            if (index.TryGetValue(key, out int i))
                return i < Count ? i : -1;
            from = index.Count;
        }
        var keys = storage.Keys;
        if (key is string s)
        {
            for (int i = from; i < Count; i++)
                if (ReferenceEquals(keys[i], s) || keys[i] is string k && k.Length == s.Length && string.Equals(k, s))
                    return i;
        }
        else
        {
            for (int i = from; i < Count; i++)
                if (ReferenceEquals(keys[i], key))
                    return i;
        }
        return -1;
    }

    /// <summary>The shape after adding <paramref name="key"/> with <paramref name="f"/>: for a prototype shape a new one,
    /// for a shared one the next in its tree, followed or made.</summary>
    public Shape With(object key, PropertyFlags f)
    {
        Debug.Assert(Kind != ShapeKind.Closure);
        if (Kind == ShapeKind.Shared)
        {
            if (lastFlags == f && lastNext is not null && KeyComparer.Instance.Equals(lastKey, key))
                return lastNext;
            if (transitions is not null && transitions.TryGetValue((key, f), out var next))
                return next;
        }
        var shape = new Shape(Proto, InlineCapacity, storage.Append(Count, key, f), Count + 1, Kind);
        if (Kind == ShapeKind.Shared)
        {
            if (lastNext is null)
                (lastKey, lastFlags, lastNext) = (key, f, shape);
            else
                (transitions ??= new(TransitionComparer.Instance))[(key, f)] = shape;
        }
        return shape;
    }

    /// <summary>The same layout with one property's flags changed: a prototype shape copied, a shared one rebuilt along a
    /// new path of its tree.</summary>
    public Shape WithFlags(int slot, PropertyFlags f)
    {
        if (Kind == ShapeKind.Prototype)
            return new Shape(Proto, InlineCapacity, storage.CopyWith(Count, slot, f), Count, Kind);
        Shape s = Root(Proto, InlineCapacity);
        for (int i = 0; i < Count; i++)
            s = s.With(storage.Keys[i], i == slot ? f : storage.Flags[i]);
        return s;
    }

    /// <summary>The shape without its last property (a delete of the most recent addition stays shared).</summary>
    public Shape WithoutLast()
    {
        if (Kind == ShapeKind.Prototype)
            return new Shape(Proto, InlineCapacity, storage, Count - 1, Kind);
        Shape s = Root(Proto, InlineCapacity);
        for (int i = 0; i < Count - 1; i++)
            s = s.With(storage.Keys[i], storage.Flags[i]);
        return s;
    }

    /// <summary>The same layout under another prototype.</summary>
    public Shape WithProto(JsObject proto)
    {
        if (Kind == ShapeKind.Prototype)
        {
            proto?.BecomePrototype();
            return new Shape(proto, InlineCapacity, storage, Count, Kind);
        }
        Shape s = Root(proto, InlineCapacity);
        for (int i = 0; i < Count; i++)
            s = s.With(storage.Keys[i], storage.Flags[i]);
        return s;
    }

    /// <summary>For a dictionary shape only: the prototype changes in place (no cache holds a dictionary shape).</summary>
    internal void SetDictionaryProto(JsObject proto)
    {
        proto?.BecomePrototype();
        Proto = proto;
    }

    /// <summary>This layout as an object's own prototype shape.</summary>
    internal Shape AsPrototype()
    {
        if (Kind == ShapeKind.Dictionary)
        {
            isPrototypeDictionary = true;
            Map.OfPrototype = true;
            return this;
        }
        if (Kind == ShapeKind.Prototype)
            return this;
        return new Shape(Proto, InlineCapacity, storage, Count, ShapeKind.Prototype);
    }

    sealed class TransitionComparer : IEqualityComparer<(object, PropertyFlags)>
    {
        public static readonly TransitionComparer Instance = new();
        public bool Equals((object, PropertyFlags) x, (object, PropertyFlags) y) => x.Item2 == y.Item2 && KeyComparer.Instance.Equals(x.Item1, y.Item1);
        public int GetHashCode((object, PropertyFlags) obj) => KeyComparer.Instance.GetHashCode(obj.Item1) * 31 + (int)obj.Item2;
    }
}

/// <summary>
/// The keys and flags of a transition chain, shared by its shapes (Memory-Plan ME4, as V8 shares descriptor arrays): a
/// shape is the prefix of its <see cref="Shape.Count"/> slots, so a shape that adds a property at the chain's tip appends
/// here, and one that adds at a fork copies its prefix into storage of its own. A slot below the count used is never
/// written again.
/// </summary>
/// <remarks>Shapes are made on their realm's thread, but read from others (background emission) and the null-prototype
/// roots are every realm's: appends are locked, publish a slot's key and flags before the count of slots used, and the index
/// is replaced, never changed, so a reader sees a consistent prefix.</remarks>
sealed class ShapeStorage
{
    /// <summary>A shape with up to this many properties is searched linearly; past it through <see cref="IndexFor"/>.</summary>
    public const int ScanLimit = 8;

    public object[] Keys = [];
    public PropertyFlags[] Flags = [];
    /// <summary>Slots written: the count of the chain's longest shape.</summary>
    int used;
    /// <summary>Slot by key for the first <c>index.Count</c> slots, made at a lookup.</summary>
    Dictionary<object, int> index;

    /// <summary>Storage holding the first <paramref name="count"/> slots and then <paramref name="key"/>: this one when
    /// <paramref name="count"/> is its tip, else a copy of that prefix.</summary>
    public ShapeStorage Append(int count, object key, PropertyFlags flags)
    {
        lock (this)
        {
            if (used == count)
            {
                Put(count, key, flags);
                return this;
            }
        }
        var fork = new ShapeStorage { Keys = new object[count + 1], Flags = new PropertyFlags[count + 1] };
        Array.Copy(Keys, fork.Keys, count);
        Array.Copy(Flags, fork.Flags, count);
        fork.Put(count, key, flags);
        return fork;
    }

    void Put(int slot, object key, PropertyFlags flags)
    {
        if (slot == Keys.Length)
        {
            int capacity = Math.Max(4, slot + slot / 2);
            var keys = new object[capacity];
            var flagArray = new PropertyFlags[capacity];
            Array.Copy(Keys, keys, slot);
            Array.Copy(Flags, flagArray, slot);
            keys[slot] = key;
            flagArray[slot] = flags;
            Keys = keys;
            Flags = flagArray;
        }
        else
        {
            Keys[slot] = key;
            Flags[slot] = flags;
        }
        Volatile.Write(ref used, slot + 1);
    }

    /// <summary>A copy of the first <paramref name="count"/> slots with one slot's flags changed (a prototype's layout).</summary>
    public ShapeStorage CopyWith(int count, int slot, PropertyFlags flags)
    {
        var copy = new ShapeStorage { Keys = Keys[..count], Flags = Flags[..count], used = count };
        copy.Flags[slot] = flags;
        return copy;
    }

    /// <summary>An index of at least the first <paramref name="count"/> slots but a few, which a lookup scans after it.</summary>
    public Dictionary<object, int> IndexFor(int count)
    {
        var current = index;
        if (current is not null && count - current.Count <= ScanLimit)
            return current;
        int n = Volatile.Read(ref used);
        var keys = Keys;
        var made = new Dictionary<object, int>(n, KeyComparer.Instance);
        for (int i = 0; i < n; i++)
            made[keys[i]] = i;
        index = made;
        return made;
    }
}

/// <summary>Property keys: strings by value, symbols by identity.</summary>
public sealed class KeyComparer : IEqualityComparer<object>
{
    public static readonly KeyComparer Instance = new();

    public new bool Equals(object x, object y) => ReferenceEquals(x, y) || x is string a && y is string b && string.Equals(a, b);

    public int GetHashCode(object obj) => obj is string s ? s.GetHashCode() : RuntimeHelpers.GetHashCode(obj);
}

/// <summary>A dictionary-mode object's properties, in insertion order.</summary>
public sealed class PropertyMap
{
    public struct Entry
    {
        /// <summary>Null for a deleted entry.</summary>
        public object Key;
        public JsValue Value;
        public PropertyFlags Flags;
    }

    readonly Dictionary<object, int> index = new(KeyComparer.Instance);
    Entry[] entries = new Entry[8];
    int used;

    public int Count => index.Count;
    public int Capacity => used;
    /// <summary>Its object is a prototype: a value stored straight into an entry bumps <see cref="Shape.Epoch"/> too.</summary>
    public bool OfPrototype { get; internal set; }
    /// <summary>Changes when an entry moves or goes: a cached entry index is valid while it is unchanged.</summary>
    public int Version { get; private set; }
    public ref Entry At(int i) => ref entries[i];

    public bool TryFind(object key, out int i) => index.TryGetValue(key, out i);

    /// <summary>Makes every cached entry index stale (the global object's map, when a global lexical binding may shadow it).</summary>
    public void Invalidate() => Version++;

    public void Add(object key, JsValue value, PropertyFlags flags)
    {
        if (used == entries.Length)
        {
            if (index.Count < used / 2)
                Compact();
            else
                Array.Resize(ref entries, used * 2);
        }
        entries[used] = new Entry { Key = key, Value = value, Flags = flags };
        index[key] = used++;
    }

    public void Remove(int i)
    {
        index.Remove(entries[i].Key);
        entries[i] = default;
        Version++;
    }

    void Compact()
    {
        int j = 0;
        for (int i = 0; i < used; i++)
        {
            if (entries[i].Key is null)
                continue;
            entries[j] = entries[i];
            index[entries[j].Key] = j;
            j++;
        }
        Array.Clear(entries, j, used - j);
        used = j;
        Version++;
    }
}
