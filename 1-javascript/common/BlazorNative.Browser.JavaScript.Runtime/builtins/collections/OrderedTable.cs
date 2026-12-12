using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>SameValueZero (ECMA-262 §7.2.11) as a hash comparer: +0 and -0 hash alike, every NaN alike.</summary>
sealed class SameValueZeroComparer : IEqualityComparer<JsValue>
{
    public static readonly SameValueZeroComparer Instance = new();

    public bool Equals(JsValue a, JsValue b) => Operators.SameValueZero(a, b);

    public int GetHashCode(JsValue v) => v.O switch
    {
        null when double.IsNaN(v.D) => int.MinValue,
        null => v.D == 0 ? 0 : v.D.GetHashCode(),
        string s => s.GetHashCode(),
        var o => RuntimeHelpers.GetHashCode(o),
    };
}

/// <summary>
/// The [[MapData]] or [[SetData]] list of ECMA-262 §24.1 and §24.2: entries in insertion order with a hash index from key
/// to position. A deleted entry stays as a hole, so an iteration in progress sees entries added after it started and
/// skips deleted ones, as the spec's list of possibly empty records does.
/// </summary>
/// <remarks>
/// Holes are squeezed out only when the arrays are full, and <see cref="Clear"/> drops every entry; both start a new
/// <see cref="Epoch"/> that records how positions moved, which a <see cref="Cursor"/> follows when it next reads.
/// </remarks>
sealed class OrderedTable
{
    /// <summary>One layout of the entries; once replaced, it links to its successor and maps its positions there.</summary>
    internal sealed class Epoch
    {
        public Epoch Next;
        /// <summary>For each old position (and one past the end), the number of live entries before it; null after a clear.</summary>
        public int[] LiveBefore;
    }

    /// <summary>A position in the table that survives compaction and clearing: an iterator's or a loop's state.</summary>
    public struct Cursor
    {
        internal Epoch Epoch;
        internal int Position;
    }

    readonly Dictionary<JsValue, int> index = new(SameValueZeroComparer.Instance);
    JsValue[] keys;
    /// <summary>Null for a set.</summary>
    JsValue[] values;
    int used;
    Epoch epoch = new();

    public OrderedTable(bool hasValues, int capacity = 4)
    {
        keys = new JsValue[capacity];
        values = hasValues ? new JsValue[capacity] : null;
    }

    public int Count => index.Count;

    /// <summary>CanonicalizeKeyedCollectionKey: -0 becomes +0.</summary>
    public static JsValue Canonicalize(JsValue key) => key.O is null && key.D == 0 ? JsValue.Zero : key;

    public bool Has(JsValue key) => index.ContainsKey(key);

    public bool TryGet(JsValue key, out JsValue value)
    {
        if (index.TryGetValue(key, out int i))
        {
            value = values[i];
            return true;
        }
        value = JsValue.Undefined;
        return false;
    }

    /// <summary>Sets a map entry's value or appends a new entry; false when the key was already present.</summary>
    public bool Set(JsValue key, JsValue value)
    {
        if (index.TryGetValue(key, out int i))
        {
            if (values is not null)
                values[i] = value;
            return false;
        }
        if (used == keys.Length)
            Compact();
        key = Canonicalize(key);
        keys[used] = key;
        if (values is not null)
            values[used] = value;
        index.Add(key, used++);
        return true;
    }

    public bool Add(JsValue key) => Set(key, default);

    public bool Remove(JsValue key)
    {
        if (!index.Remove(key, out int i))
            return false;
        keys[i] = JsValue.Hole;
        if (values is not null)
            values[i] = default;
        return true;
    }

    public void Clear()
    {
        index.Clear();
        Array.Clear(keys, 0, used);
        if (values is not null)
            Array.Clear(values, 0, used);
        used = 0;
        Advance(null);
    }

    /// <summary>A table of the live entries, in order (a set's "copy of O.[[SetData]]").</summary>
    public OrderedTable Copy()
    {
        var copy = new OrderedTable(values is not null, Math.Max(4, Count));
        for (int i = 0; i < used; i++)
        {
            if (!keys[i].IsHole)
                copy.Set(keys[i], values is null ? default : values[i]);
        }
        return copy;
    }

    public Cursor Start() => new() { Epoch = epoch };

    /// <summary>The next live entry from the cursor on, the cursor moved past it; false at the end. A set's value is its key.</summary>
    public bool Next(ref Cursor cursor, out JsValue key, out JsValue value)
    {
        while (cursor.Epoch != epoch)
        {
            var e = cursor.Epoch;
            cursor.Position = e.LiveBefore is null ? 0 : e.LiveBefore[Math.Min(cursor.Position, e.LiveBefore.Length - 1)];
            cursor.Epoch = e.Next;
        }
        while (cursor.Position < used)
        {
            int i = cursor.Position++;
            if (!keys[i].IsHole)
            {
                key = keys[i];
                value = values is null ? key : values[i];
                return true;
            }
        }
        key = value = JsValue.Undefined;
        return false;
    }

    /// <summary>Makes room at the end: squeezes out the holes, and doubles the arrays when more than half the entries are live.</summary>
    void Compact()
    {
        int live = index.Count;
        int capacity = live * 2 >= keys.Length ? keys.Length * 2 : keys.Length;
        if (live == used)
        {
            Array.Resize(ref keys, capacity);
            if (values is not null)
                Array.Resize(ref values, capacity);
            return;
        }
        var liveBefore = new int[used + 1];
        var newKeys = new JsValue[capacity];
        var newValues = values is null ? null : new JsValue[capacity];
        int n = 0;
        for (int i = 0; i < used; i++)
        {
            liveBefore[i] = n;
            if (keys[i].IsHole)
                continue;
            newKeys[n] = keys[i];
            if (newValues is not null)
                newValues[n] = values[i];
            index[keys[i]] = n++;
        }
        liveBefore[used] = n;
        keys = newKeys;
        values = newValues;
        used = n;
        Advance(liveBefore);
    }

    void Advance(int[] liveBefore)
    {
        var next = new Epoch();
        epoch.LiveBefore = liveBefore;
        epoch.Next = next;
        epoch = next;
    }
}
