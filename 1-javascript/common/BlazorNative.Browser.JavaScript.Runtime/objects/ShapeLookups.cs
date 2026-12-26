using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// What reading or writing a key through objects of one <see cref="Shape"/> comes to, by key: the cache behind keyed
/// access (<c>o[key]</c>) and named access at sites that see many shapes (<see cref="PropertySite"/>). Small, direct-mapped,
/// growing with the keys used up to <see cref="MaxCapacity"/>.
/// </summary>
/// <remarks>
/// It hangs on the shape, so it keeps alive only what the shape's prototype chain could reach, and goes with its realm.
/// An own property is valid for the shape's life; everything found or not found on the chain while <see cref="Shape.Epoch"/>
/// is unchanged. Shapes without a prototype are every realm's, on any thread: an entry's key never changes, and what such
/// a shape's entry says holds for its life, so a race only repeats a write.
/// </remarks>
sealed class ShapeLookups
{
    public const int MaxCapacity = 64;

    public sealed class Entry(object key)
    {
        public readonly object Key = key;
        /// <summary>What a read gives, as at a <see cref="PropertySite"/>; None: not looked up yet.</summary>
        public volatile PropertySite.HitKind Kind;
        /// <summary>An own data property that is writable.</summary>
        public bool Writable;
        /// <summary>The own property's slot.</summary>
        public int Slot;
        public int Epoch = -1;
        /// <summary>The prototype's value, or its getter.</summary>
        public JsValue Value;
        /// <summary>What a write of a key that is not an own property does: the <see cref="Shape"/> with it added, or the
        /// setter (<see cref="JsFunction"/>) on the chain; valid at <see cref="StoreEpoch"/>.</summary>
        public object Store;
        public int StoreEpoch = -1;
    }

    Entry[] entries = new Entry[4];
    /// <summary>Lookups that found their place taken at the largest capacity: one in eight takes it, so more keys than fit
    /// (an object used as a map) do not make an entry a lookup.</summary>
    int conflicts;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Entry Find(object key)
    {
        var table = entries;
        var e = table[Hash(key) & (uint)(table.Length - 1)];
        return e is not null && (ReferenceEquals(e.Key, key) || SameText(e.Key, key)) ? e : null;
    }

    static bool SameText(object a, object b) => a is string s && b is string t && string.Equals(s, t);

    /// <summary>A few characters stand for a string: keys of one object seldom agree in all of them, and hashing the whole
    /// text costs more than the lookup.</summary>
    static uint Hash(object key)
    {
        if (key is not string s)
            return (uint)RuntimeHelpers.GetHashCode(key);
        int n = s.Length;
        if (n == 0)
            return 0;
        uint h = (uint)n * 0x9E3779B1 + (uint)s[0] * 0x85EBCA77 + (uint)s[n - 1] * 0xC2B2AE3D + (uint)s[n >> 1] * 0x27D4EB2F;
        return h ^ (h >> 15);
    }

    /// <summary>The entry of <paramref name="key"/>, made if there is room for it; null when its place stays another key's.</summary>
    public Entry FindOrAdd(object key)
    {
        if (Find(key) is { } found)
            return found;
        while (true)
        {
            var table = entries;
            ref var place = ref table[Hash(key) & (uint)(table.Length - 1)];
            if (place is not null)
            {
                if (table.Length < MaxCapacity)
                {
                    Grow(table);
                    continue;
                }
                if ((++conflicts & 7) != 0)
                    return null;
            }
            return place = new Entry(key);
        }
    }

    /// <summary>Doubles the table; entries of one place in the old table may still share one, and the later then wins.</summary>
    void Grow(Entry[] table)
    {
        var larger = new Entry[table.Length * 2];
        foreach (var e in table)
            if (e is not null)
                larger[Hash(e.Key) & (uint)(larger.Length - 1)] = e;
        entries = larger;
    }
}
