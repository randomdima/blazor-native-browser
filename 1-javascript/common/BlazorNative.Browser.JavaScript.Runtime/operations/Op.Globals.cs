using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Global names (the global object and the global lexical bindings), script declarations, and iteration.</summary>
public static partial class Op
{
    // ---- global names

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue GetGlobal(GlobalSite site, Realm realm)
    {
        // The global object stays in dictionary mode, so its map never changes identity; a new global lexical binding
        // bumps the map's version too, so one version check covers both (Realm.LexicalVersion).
        if (site.Map is { } map && site.MapVersion == map.Version)
        {
            ref var e = ref map.At(site.Index);
            if ((e.Flags & PropertyFlags.Accessor) == 0)
                return e.Value;
        }
        else if (site.Lexical is { } cell && !cell.Value.IsUninitialized)
            return cell.Value;
        return GetGlobalSlow(site, realm, throwIfMissing: true);
    }

    /// <summary><c>typeof name</c>: an unresolvable name is undefined.</summary>
    public static JsValue GetGlobalForTypeof(GlobalSite site, Realm realm) => GetGlobalSlow(site, realm, throwIfMissing: false);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static JsValue GetGlobalSlow(GlobalSite site, Realm realm, bool throwIfMissing)
    {
        if (realm.Lexicals.TryGetValue(site.Name, out var cell))
        {
            site.Lexical = cell;
            site.Map = null;
            if (cell.Value.IsUninitialized)
                ThrowTdz(site.Name);
            return cell.Value;
        }
        var g = realm.GlobalObject;
        var map = g.Shape.Map;
        if (map.TryFind(site.Name, out int index))
        {
            site.Map = map;
            site.MapVersion = map.Version;
            site.Index = index;
            ref var e = ref map.At(index);
            if ((e.Flags & PropertyFlags.Accessor) == 0)
                return e.Value;
            var getter = ((Accessor)e.Value.O).Get;
            return getter is null ? JsValue.Undefined : getter.Call0(new JsValue(g));
        }
        if (g.HasProperty(site.Name))
            return g.Get(site.Name);
        if (throwIfMissing)
            throw Unresolvable(site);
        return JsValue.Undefined;
    }

    public static void SetGlobal(GlobalSite site, Realm realm, JsValue value)
    {
        if (site.Lexical is { } cell)
        {
            if (cell.Value.IsUninitialized)
                ThrowTdz(site.Name);
            if (cell.IsConst)
                ThrowConstAssign(site.Name);
            cell.Value = value;
            return;
        }
        if (site.Map is { } map && site.MapVersion == map.Version)
        {
            ref var e = ref map.At(site.Index);
            if ((e.Flags & (PropertyFlags.Accessor | PropertyFlags.Writable)) == PropertyFlags.Writable)
            {
                e.Value = value;
                if (map.OfPrototype)
                    Shape.Epoch++;
                return;
            }
        }
        SetGlobalSlow(site, realm, value);
    }

    static void SetGlobalSlow(GlobalSite site, Realm realm, JsValue value)
    {
        if (realm.Lexicals.TryGetValue(site.Name, out var cell))
        {
            site.Lexical = cell;
            site.Map = null;
            SetGlobal(site, realm, value);
            return;
        }
        var g = realm.GlobalObject;
        if (!g.HasProperty(site.Name))
        {
            if (site.Strict)
                throw Unresolvable(site);
            g.Set(site.Name, value);
            return;
        }
        if (!g.Set(site.Name, value) && site.Strict)
            throw JsException.TypeError($"Cannot assign to read only property '{site.Name}' of object");
        var map = g.Shape.Map;
        if (map.TryFind(site.Name, out int index))
        {
            site.Map = map;
            site.MapVersion = map.Version;
            site.Index = index;
        }
    }

    /// <summary>A <c>delete name</c> of a global (sloppy code only).</summary>
    public static bool DeleteGlobal(string name, Realm realm) =>
        !realm.Lexicals.ContainsKey(name) && realm.GlobalObject.Delete(name);

    /// <summary>Initializes a script's top-level <c>let</c>, <c>const</c> or <c>class</c> binding.</summary>
    public static void InitGlobalLexical(Realm realm, string name, JsValue value) => realm.Lexicals[name].Value = value;

    /// <summary>
    /// GlobalDeclarationInstantiation (§16.1.7): checks a script's top-level names against what earlier scripts declared,
    /// then creates its <c>var</c> bindings and uninitialized lexical bindings. Function declarations are bound after,
    /// by <see cref="DeclareGlobalFunction"/>.
    /// </summary>
    public static void DeclareGlobals(Realm realm, string[] vars, string[] functions, string[] lets, string[] consts)
    {
        var g = realm.GlobalObject;
        foreach (string name in lets.Concat(consts))
        {
            if (realm.VarNames.Contains(name) || realm.Lexicals.ContainsKey(name))
                throw JsException.SyntaxError($"Identifier '{name}' has already been declared");
            if (g.TryGetOwnSlot(name, out _, out var flags) && (flags & PropertyFlags.Configurable) == 0)
                throw JsException.SyntaxError($"Identifier '{name}' has already been declared");
        }
        foreach (string name in vars.Concat(functions))
            if (realm.Lexicals.ContainsKey(name))
                throw JsException.SyntaxError($"Identifier '{name}' has already been declared");
        foreach (string name in functions)
        {
            if (!g.TryGetOwnSlot(name, out var v, out var flags))
            {
                if (!g.IsExtensible())
                    throw JsException.TypeError($"Cannot declare global function '{name}'");
            }
            else if ((flags & PropertyFlags.Configurable) == 0 && ((flags & PropertyFlags.Accessor) != 0 || (flags & (PropertyFlags.Writable | PropertyFlags.Enumerable)) != (PropertyFlags.Writable | PropertyFlags.Enumerable)))
                throw JsException.TypeError($"Cannot redefine global function '{name}'");
        }
        foreach (string name in vars)
            if (!g.HasOwnProperty(name) && !g.IsExtensible())
                throw JsException.TypeError($"Cannot declare global variable '{name}'");
        foreach (string name in lets)
            realm.Lexicals[name] = new LexicalCell();
        foreach (string name in consts)
            realm.Lexicals[name] = new LexicalCell { IsConst = true };
        if (lets.Length + consts.Length > 0)
        {
            realm.LexicalVersion++;
            g.Shape.Map.Invalidate();
        }
        foreach (string name in vars)
        {
            if (!g.HasOwnProperty(name))
                g.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.Undefined, PropertyFlags.Writable | PropertyFlags.Enumerable));
            realm.VarNames.Add(name);
        }
    }

    /// <summary>CreateGlobalFunctionBinding.</summary>
    public static void DeclareGlobalFunction(Realm realm, string name, JsValue fn, bool deletable)
    {
        var g = realm.GlobalObject;
        bool fresh = !g.TryGetOwnSlot(name, out _, out var flags) || (flags & PropertyFlags.Configurable) != 0;
        var desc = fresh
            ? PropertyDescriptor.Data(fn, deletable ? PropertyFlags.Default : PropertyFlags.Writable | PropertyFlags.Enumerable)
            : new PropertyDescriptor { Value = fn, Present = PropertyDescriptor.Fields.Value };
        if (!g.DefineOwnProperty(name, desc))
            throw JsException.TypeError($"Cannot redefine global function '{name}'");
        g.Set(name, fn);
        realm.VarNames.Add(name);
    }

    // ---- for-in

    /// <summary>EnumerateObjectProperties: enumerable string keys along the prototype chain, each once, skipping keys
    /// deleted before they are reached.</summary>
    public sealed class ForInIterator
    {
        JsObject current;
        List<object> keys;
        int index;
        HashSet<string> visited;
        // The keys cached for the receiver's shape and chain, while the receiver keeps the shape and no prototype changes
        // (Shape.Epoch); after a change each key is looked up again before it is visited.
        readonly string[] cached;
        readonly Shape cachedShape;
        readonly int cachedEpoch;

        public ForInIterator(JsObject o)
        {
            current = o;
            if (o is not null && ForInKeys.For(o) is { } keys)
            {
                cached = keys;
                cachedShape = o.Shape;
                cachedEpoch = Shape.Epoch;
            }
        }

        public bool Next(out JsValue key)
        {
            if (cached is not null)
            {
                while (index < cached.Length)
                {
                    string k = cached[index++];
                    if (current.Shape == cachedShape && Shape.Epoch == cachedEpoch || StillEnumerable(current, k))
                    {
                        key = new JsValue(k);
                        return true;
                    }
                }
                key = default;
                return false;
            }
            visited ??= new(StringComparer.Ordinal);
            while (current is not null)
            {
                keys ??= current.OwnPropertyKeys();
                while (index < keys.Count)
                {
                    if (keys[index++] is not string k || !visited.Add(k))
                        continue;
                    if (current.GetOwnProperty(k, out var d) && d.Enumerable)
                    {
                        key = new JsValue(k);
                        return true;
                    }
                }
                current = current.GetPrototypeOf();
                keys = null;
                index = 0;
            }
            key = default;
            return false;
        }

        /// <summary>Whether the first object along the chain that has <paramref name="k"/> has it enumerable.</summary>
        static bool StillEnumerable(JsObject o, string k)
        {
            for (; o is not null; o = o.GetPrototypeOf())
                if (o.GetOwnProperty(k, out var d))
                    return d.Enumerable;
            return false;
        }
    }

    /// <summary>The keys a <c>for-in</c> visits for an ordinary object of a shape (V8's enum cache), kept on the shape with
    /// the shapes of the prototype chain they were taken from.</summary>
    /// <remarks>A prototype with a shape that is not a dictionary gets a new shape whenever its keys or their flags change,
    /// so comparing the chain's shapes suffices; a dictionary prototype changes in place, so a chain holding one is also
    /// checked against <see cref="Shape.Epoch"/>, which every change to a prototype bumps.</remarks>
    public sealed class ForInKeys
    {
        readonly Shape[] chain;
        readonly int epoch;
        readonly bool hasDictionary;
        readonly string[] keys;

        ForInKeys(Shape[] chain, int epoch, bool hasDictionary, string[] keys)
        {
            this.chain = chain;
            this.epoch = epoch;
            this.hasDictionary = hasDictionary;
            this.keys = keys;
        }

        /// <summary>The keys for <paramref name="o"/>, or null when they cannot be cached (a dictionary receiver, an exotic
        /// object or a proxy anywhere on the chain).</summary>
        public static string[] For(JsObject o)
        {
            Shape s = o.Shape;
            if (s.IsDictionary || !o.HasOrdinaryKeys)
                return null;
            if (s.ForInKeys is { } cached && cached.Valid(s))
                return cached.keys;
            var made = Make(o);
            s.ForInKeys = made;
            return made?.keys;
        }

        bool Valid(Shape s)
        {
            if (hasDictionary && epoch != Shape.Epoch)
                return false;
            JsObject p = s.Proto;
            foreach (Shape expected in chain)
            {
                if (p is null || p.Shape != expected)
                    return false;
                p = p.GetPrototypeOf();
            }
            return p is null;
        }

        static ForInKeys Make(JsObject o)
        {
            var chain = new List<Shape>();
            bool hasDictionary = false;
            for (JsObject p = o.GetPrototypeOf(); p is not null; p = p.GetPrototypeOf())
            {
                if (p.IsProxy || !p.HasOrdinaryKeys || chain.Count == 32)
                    return null;
                hasDictionary |= p.Shape.IsDictionary;
                chain.Add(p.Shape);
            }
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var keys = new List<string>();
            for (JsObject p = o; p is not null; p = p.GetPrototypeOf())
                foreach (object key in p.OwnPropertyKeys())
                    if (key is string k && visited.Add(k) && p.TryGetOwnSlot(k, out _, out var flags) && (flags & PropertyFlags.Enumerable) != 0)
                        keys.Add(k);
            return new ForInKeys(chain.ToArray(), Shape.Epoch, hasDictionary, keys.ToArray());
        }
    }

    public static ForInIterator ForInStart(JsValue v) => new(v.IsNullish ? null : Conversions.ToObject(v));

    // ---- for-of

    /// <summary>A <c>for-of</c> loop's iterator: an array with its default iterator walked by index, else the protocol.</summary>
    public sealed class ForOfIterator
    {
        public IteratorBuiltins.Record Record;
        public JsArray Array;
        public uint Index;
    }

    public static ForOfIterator ForOfStart(JsValue v, Realm realm)
    {
        if (v.O is JsArray a && a.Get(JsSymbol.Iterator).O == realm.ArrayProtoValues && realm.ArrayIteratorPrototype.Get("next").O == realm.ArrayIteratorNext)
            return new ForOfIterator { Array = a };
        return new ForOfIterator { Record = IteratorBuiltins.GetIterator(v) };
    }

    public static bool ForOfNext(ForOfIterator it, out JsValue value)
    {
        if (it.Array is { } a)
        {
            if (it.Index >= a.Length)
            {
                it.Array = null;
                value = default;
                return false;
            }
            uint i = it.Index++;
            if (!a.TryGetDense(i, out value))
                value = a.Get(Conversions.IndexToString(i));
            return true;
        }
        if (it.Record is null || it.Record.Done)
        {
            value = default;
            return false;
        }
        return IteratorBuiltins.Step(it.Record, out value);
    }

    /// <summary>Leaving a <c>for-of</c> early by <c>break</c>, <c>return</c> or <c>continue</c> to an outer loop.</summary>
    public static void ForOfClose(ForOfIterator it)
    {
        if (it.Record is { Done: false } r)
        {
            r.Done = true;
            IteratorBuiltins.Close(r);
        }
        it.Array = null;
    }

    /// <summary>Leaving a <c>for-of</c> by an exception from its body.</summary>
    public static void ForOfCloseAfterThrow(ForOfIterator it)
    {
        if (it.Record is { Done: false } r)
        {
            r.Done = true;
            IteratorBuiltins.CloseAfterThrow(r);
        }
        it.Array = null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static JsException Unresolvable(GlobalSite site) => JsException.ReferenceError($"{site.Name} is not defined").At(site.Position);
}
