namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// The inline cache of one named property access site (Browser-Plan §4.1). A read caches the receiver's shape with
/// either the slot of an own data property, or what the prototype chain gave (a value, a getter, or absence) while
/// <see cref="Shape.Epoch"/> is unchanged; up to four earlier entries stay in <see cref="Poly"/> for polymorphic sites.
/// A write caches an own writable slot or an add transition. A site that outgrows its entries reads and writes through
/// the receiver's shape's <see cref="ShapeLookups"/>.
/// </summary>
/// <remarks>Objects of another realm are not cached (<see cref="Caches"/>).</remarks>
public sealed class PropertySite
{
    public enum HitKind : byte { None, Own, ProtoValue, ProtoGetter, Missing }

    public struct Entry
    {
        public Shape Shape;
        public int Slot;
        public int Epoch;
        public JsValue Value;
        public HitKind Kind;
    }

    public readonly object Key;
    /// <summary>A failed assignment throws (strict code).</summary>
    public readonly bool Strict;

    // The monomorphic read entry, in fields for the inlined fast path.
    public Shape Shape;
    public int Slot = -1;
    public int Epoch = -1;
    public JsValue Value;
    public HitKind Kind;
    public Entry[] Poly;
    int polyNext;
    public int PolyHits;
    /// <summary>The site has replaced this many polymorphic entries: more shapes pass it than it can hold.</summary>
    const int MaxReplaced = 8;
    /// <summary>Reads the inline entries miss go to the receiver's shape's <see cref="ShapeLookups"/>.</summary>
    internal bool Megamorphic;

    // Writes.
    public Shape SetShape;
    public int SetSlot;
    public Shape AddFrom, AddTo;
    public int AddEpoch = -1;
    /// <summary>Writes the inline entries missed.</summary>
    internal uint SetMisses;

    /// <summary>Reads on string primitives: found on String.prototype while the epoch holds; made at a site's first such
    /// read, as most sites never see one (Memory-Plan ME8).</summary>
    public sealed class StringEntry
    {
        public int Epoch = -1;
        public JsValue Value;
        public object Realm;
    }

    public StringEntry Strings;

    public PropertySite(object key, bool strict, int position = -1, JsObject home = null)
    {
        Key = key;
        Strict = strict;
        Position = position;
        Home = home;
    }

    /// <summary>The %Object.prototype% of the realm whose code holds the site; null: objects of any realm are cached.</summary>
    public readonly JsObject Home;

    /// <summary>Whether the site may cache <paramref name="receiver"/>: not when it is an object of another realm, told by
    /// the %Object.prototype% ending its prototype chain.</summary>
    /// <remarks>A long-lived page's code driving a frame's objects (Speedometer's runner clicking its workloads) would
    /// otherwise keep the documents the frame left alive, through the shapes, prototypes and values its entries hold: 37 of
    /// the 80 realms alive 80 s into a Speedometer run were held so (sites/Speedometer-Plan.md, "W46, second step").</remarks>
    internal bool Caches(JsObject receiver)
    {
        if (Home is null)
            return true;
        JsObject end = receiver;
        for (JsObject p = receiver.Shape.Proto; p is not null; p = p.Shape.Proto)
            end = p;
        return end == Home || end is not RealmObjectPrototype;
    }

    /// <summary>The read's source position, for the stack of the error reading a property of undefined or null throws.</summary>
    public readonly int Position;

    /// <summary>A second own-slot entry checked inline: sites that see two shapes (objects whose properties were added
    /// in two orders, or two layouts) stay off the slow path.</summary>
    public Shape OwnShape2;
    public int OwnSlot2;

    internal void Fill(Shape shape, int slot, int epoch, JsValue value, HitKind kind)
    {
        if (Kind == HitKind.Own && Shape is not null && Shape != shape)
        {
            OwnShape2 = Shape;
            OwnSlot2 = Slot;
        }
        if (Shape is not null && Shape != shape)
        {
            KeepPoly(shape);
        }
        Shape = shape;
        Slot = slot;
        Epoch = epoch;
        Value = value;
        Kind = kind;
    }

    /// <summary>Moves the inline entry to <see cref="Poly"/>: over the stale entry of <paramref name="replacing"/>, the
    /// shape about to take its place, if there is one, else over the oldest.</summary>
    void KeepPoly(Shape replacing)
    {
        if (Megamorphic)
            return;
        Poly ??= new Entry[4];
        int at = Array.FindIndex(Poly, e => e.Shape == replacing);
        if (at < 0)
        {
            if (polyNext == Poly.Length + MaxReplaced)
            {
                Megamorphic = true;
                Poly = null;
                return;
            }
            at = polyNext++ & 3;
        }
        Poly[at] = new Entry { Shape = Shape, Slot = Slot, Epoch = Epoch, Value = Value, Kind = Kind };
    }

    /// <summary>Swaps polymorphic entry <paramref name="i"/> with the inline one.</summary>
    internal void Promote(int i)
    {
        var e = Poly[i];
        if (Kind == HitKind.Own && e.Shape != Shape)
        {
            OwnShape2 = Shape;
            OwnSlot2 = Slot;
        }
        Poly[i] = new Entry { Shape = Shape, Slot = Slot, Epoch = Epoch, Value = Value, Kind = Kind };
        Shape = e.Shape;
        Slot = e.Slot;
        Epoch = e.Epoch;
        Value = e.Value;
        Kind = e.Kind;
    }

    public override string ToString() => JsFunction.NameFor(Key);
}

/// <summary>An access to a global name: a global lexical binding, else an entry of the global object's map, cached
/// while neither the map nor the set of lexical bindings changes.</summary>
public sealed class GlobalSite
{
    public readonly string Name;
    public readonly bool Strict;
    public LexicalCell Lexical;
    public PropertyMap Map;
    public int MapVersion = -1;
    public int Index;

    public GlobalSite(string name, bool strict, int position = -1)
    {
        Name = name;
        Strict = strict;
        Position = position;
    }

    /// <summary>The access's source position, for the stack of the ReferenceError a missing name throws.</summary>
    public readonly int Position;

    public override string ToString() => Name;
}

/// <summary>An allocation site of object literals: the shape objects start with, sized for the literal (Browser-Plan §3.5).</summary>
public sealed class AllocationSite
{
    public readonly Shape Root;
    /// <summary>The literal's property count the site was made for (what a code cache rebuilds it from).</summary>
    public readonly int Properties;

    public AllocationSite(Realm realm, int properties)
    {
        Properties = properties;
        Root = Shape.Root(realm.ObjectPrototype, PresetObjects.CapacityFor(properties));
    }
}

/// <summary>A tagged template's call site: its template object, made once per realm (GetTemplateObject).</summary>
public sealed class TemplateSite
{
    public readonly string[] Cooked;
    public readonly string[] Raw;
    public JsArray Template;

    public TemplateSite(string[] cooked, string[] raw)
    {
        Cooked = cooked;
        Raw = raw;
    }
}
