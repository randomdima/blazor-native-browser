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

    readonly object[] keys;
    readonly PropertyFlags[] flags;
    Dictionary<object, int> index;
    object lastKey;
    PropertyFlags lastFlags;
    Shape lastNext;
    Dictionary<(object, PropertyFlags), Shape> transitions;

    Shape(JsObject proto, int inlineCapacity, object[] keys, PropertyFlags[] flags, int count, ShapeKind kind)
    {
        Proto = proto;
        InlineCapacity = inlineCapacity;
        this.keys = keys;
        this.flags = flags;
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
        return roots[i] = new Shape(proto, inlineCapacity, [], [], 0, ShapeKind.Shared);
    }

    static readonly Shape[] NullRoots = PresetObjects.Capacities.Select(c => new Shape(null, c, [], [], 0, ShapeKind.Shared)).ToArray();

    public static Shape NewDictionary(JsObject proto, int inlineCapacity)
    {
        proto?.BecomePrototype();
        return new Shape(proto, inlineCapacity, null, null, 0, ShapeKind.Dictionary);
    }

    public object KeyAt(int i) => keys[i];
    public PropertyFlags FlagsAt(int i) => flags[i];

    /// <summary>The slot of <paramref name="key"/>, or -1; not for a dictionary shape.</summary>
    public int IndexOf(object key)
    {
        if (index is not null)
            return index.TryGetValue(key, out int i) ? i : -1;
        if (key is string s)
        {
            for (int i = 0; i < Count; i++)
                if (ReferenceEquals(keys[i], s) || keys[i] is string k && k.Length == s.Length && string.Equals(k, s))
                    return i;
        }
        else
        {
            for (int i = 0; i < Count; i++)
                if (ReferenceEquals(keys[i], key))
                    return i;
        }
        return -1;
    }

    /// <summary>The shape after adding <paramref name="key"/> with <paramref name="f"/>; a prototype shape is copied,
    /// a shared one followed or extended in its tree.</summary>
    public Shape With(object key, PropertyFlags f)
    {
        if (Kind == ShapeKind.Shared)
        {
            if (lastFlags == f && lastNext is not null && KeyComparer.Instance.Equals(lastKey, key))
                return lastNext;
            if (transitions is not null && transitions.TryGetValue((key, f), out var next))
                return next;
        }
        var newKeys = new object[Count + 1];
        var newFlags = new PropertyFlags[Count + 1];
        Array.Copy(keys, newKeys, Count);
        Array.Copy(flags, newFlags, Count);
        newKeys[Count] = key;
        newFlags[Count] = f;
        var shape = new Shape(Proto, InlineCapacity, newKeys, newFlags, Count + 1, Kind);
        shape.BuildIndex();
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
        {
            var copy = (PropertyFlags[])flags.Clone();
            copy[slot] = f;
            var shape = new Shape(Proto, InlineCapacity, keys, copy, Count, Kind);
            shape.index = index;
            return shape;
        }
        Shape s = Root(Proto, InlineCapacity);
        for (int i = 0; i < Count; i++)
            s = s.With(keys[i], i == slot ? f : flags[i]);
        return s;
    }

    /// <summary>The shape without its last property (a delete of the most recent addition stays shared).</summary>
    public Shape WithoutLast()
    {
        if (Kind == ShapeKind.Prototype)
        {
            var shape = new Shape(Proto, InlineCapacity, keys[..(Count - 1)], flags[..(Count - 1)], Count - 1, Kind);
            shape.BuildIndex();
            return shape;
        }
        Shape s = Root(Proto, InlineCapacity);
        for (int i = 0; i < Count - 1; i++)
            s = s.With(keys[i], flags[i]);
        return s;
    }

    /// <summary>The same layout under another prototype.</summary>
    public Shape WithProto(JsObject proto)
    {
        if (Kind == ShapeKind.Prototype)
        {
            proto?.BecomePrototype();
            var shape = new Shape(proto, InlineCapacity, keys, flags, Count, Kind) { index = index };
            return shape;
        }
        Shape s = Root(proto, InlineCapacity);
        for (int i = 0; i < Count; i++)
            s = s.With(keys[i], flags[i]);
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
            return this;
        }
        if (Kind == ShapeKind.Prototype)
            return this;
        return new Shape(Proto, InlineCapacity, keys, flags, Count, ShapeKind.Prototype) { index = index };
    }

    void BuildIndex()
    {
        if (Count <= 8)
            return;
        index = new Dictionary<object, int>(Count, KeyComparer.Instance);
        for (int i = 0; i < Count; i++)
            index[keys[i]] = i;
    }

    sealed class TransitionComparer : IEqualityComparer<(object, PropertyFlags)>
    {
        public static readonly TransitionComparer Instance = new();
        public bool Equals((object, PropertyFlags) x, (object, PropertyFlags) y) => x.Item2 == y.Item2 && KeyComparer.Instance.Equals(x.Item1, y.Item1);
        public int GetHashCode((object, PropertyFlags) obj) => KeyComparer.Instance.GetHashCode(obj.Item1) * 31 + (int)obj.Item2;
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
