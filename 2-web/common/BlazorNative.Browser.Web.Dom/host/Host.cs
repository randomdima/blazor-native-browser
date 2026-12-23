using System.Runtime.CompilerServices;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// What the generated bindings call (Web IDL §3.7, §3.8): interface objects and prototypes, the members' properties,
/// brand checks, the node-and-wrapper pair (Browser-Plan §3.7: one wrapper per node, held in the node's host slot, so
/// identity holds and the wrapper dies with its node), and the [SameObject] cache.
/// </summary>
public static class Host
{
    // ---- installing an interface

    public static InterfaceInfo Interface(DomRealm dom, string name, int id, InterfaceInfo parent, int length, NativeConstruct construct)
    {
        Realm realm = dom.Realm;
        var info = new InterfaceInfo(dom, name, id, parent);
        var proto = new JsObject(parent?.Prototype ?? realm.ObjectPrototype);
        bool constructible = construct != null;
        NativeConstruct make = construct ?? ((_, _) => throw JsException.TypeError("Illegal constructor"));
        var ctor = new NativeFunction(realm, name, length,
            (_, _) => throw JsException.TypeError(constructible ? $"Failed to construct '{name}': Please use the 'new' operator, this DOM object constructor cannot be called as a function." : "Illegal constructor"),
            make, parent?.InterfaceObject ?? (JsObject)realm.FunctionPrototype);
        ctor.AddProperty("prototype", new JsValue(proto), PropertyFlags.None);
        proto.AddProperty("constructor", new JsValue(ctor), PropertyFlags.Hidden);
        proto.AddProperty(JsSymbol.ToStringTag, new JsValue((object)name), PropertyFlags.Configurable);
        info.Prototype = proto;
        info.InterfaceObject = ctor;
        return info;
    }

    /// <summary>
    /// A legacy factory function (Web IDL §3.7.2, <c>Image</c>, <c>Option</c>, <c>Audio</c>) on the global: constructible
    /// only, its <c>prototype</c> the interface's prototype object.
    /// </summary>
    public static void FactoryFunction(DomRealm dom, string name, int length, NativeConstruct construct, JsObject proto)
    {
        var function = new NativeFunction(dom.Realm, name, length,
            (_, _) => throw JsException.TypeError($"Failed to construct '{name}': Please use the 'new' operator, this DOM object constructor cannot be called as a function."),
            construct, (JsObject)dom.Realm.FunctionPrototype);
        function.AddProperty("prototype", new JsValue(proto), PropertyFlags.None);
        dom.Global.FastSet(name, function, PropertyFlags.Hidden);
    }

    /// <summary>What a legacy factory function returns: a node's wrapper, else a new wrapper of the interface's prototype.</summary>
    public static JsObject Factory(DomRealm dom, object native, int id) => native is Node node ? WrapperOf(dom, node) : Construct(dom, native, id, null);

    /// <summary>A legacy callback interface object (Web IDL §3.11): a function that throws, holding the interface's constants.</summary>
    public static InterfaceInfo CallbackInterface(DomRealm dom, string name, int id)
    {
        var info = new InterfaceInfo(dom, name, id, null)
        {
            InterfaceObject = new NativeFunction(dom.Realm, name, 0, (_, _) => throw JsException.TypeError("Illegal constructor")),
        };
        info.Prototype = dom.Realm.ObjectPrototype;
        return info;
    }

    public static void Constant(JsObject ctor, JsObject proto, string name, double value)
    {
        ctor.AddProperty(name, new JsValue(value), PropertyFlags.Enumerable);
        proto?.AddProperty(name, new JsValue(value), PropertyFlags.Enumerable);
    }

    /// <summary>Each attribute's accessor names, made once for every realm that installs it (a page's frames install
    /// thousands each).</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Get, string Set)> AccessorNames = new(StringComparer.Ordinal);

    public static void Attribute(DomRealm dom, JsObject target, string name, NativeCall get, NativeCall set, PropertyFlags flags)
    {
        // A window with no document (a worker-like shell global, as the web-platform-tests' script tests run in) has no
        // `document` either, which is how testharness.js tells its environment.
        if (target == dom.Global && name == "document" && dom.Host?.Document == null)
            return;
        var (getName, setName) = AccessorNames.GetOrAdd(name, static n => ("get " + n, "set " + n));
        var g = new NativeFunction(dom.Realm, getName, 0, get);
        var s = set == null ? null : new NativeFunction(dom.Realm, setName, 1, set);
        Define(target, name, new JsValue(new Accessor(g, s)), flags | PropertyFlags.Accessor);
    }

    public static void Operation(DomRealm dom, JsObject target, object key, int length, NativeCall call, PropertyFlags flags = PropertyFlags.Default)
        => Define(target, key, new JsValue(new NativeFunction(dom.Realm, JsFunction.NameFor(key), length, call)), flags);

    private static void Define(JsObject target, object key, JsValue value, PropertyFlags flags)
    {
        if (target.HasOwnProperty(key))
            target.DefineOwnProperty(key, PropertyDescriptor.FromSlot(value, flags));
        else
            target.AddProperty(key, value, flags);
    }

    public static void Unscopables(DomRealm dom, JsObject proto, string[] names)
    {
        var unscopables = new JsObject(Shape.NewDictionary(null, 0));
        foreach (string name in names)
            unscopables.AddProperty(name, JsValue.True, PropertyFlags.Default);
        proto.AddProperty(JsSymbol.Unscopables, new JsValue(unscopables), PropertyFlags.Configurable);
    }

    /// <summary>A value iterator over indexed properties (Web IDL §3.7.9): <c>entries</c>, <c>keys</c>, <c>values</c>, <c>forEach</c> and @@iterator are %Array.prototype%'s.</summary>
    public static void IndexedIterable(DomRealm dom, JsObject proto)
    {
        JsObject array = dom.Realm.ArrayPrototype;
        foreach (string name in (string[])["entries", "keys", "values", "forEach"])
            proto.AddProperty(name, array.Get(name), PropertyFlags.Default);
        proto.AddProperty(JsSymbol.Iterator, array.Get("values"), PropertyFlags.Hidden);
    }

    /// <summary>
    /// A pair iterator (Web IDL §3.7.10): <c>entries</c>, <c>keys</c>, <c>values</c>, <c>forEach</c> and @@iterator over
    /// the pairs <paramref name="pairs"/> gives at each step, so changes during iteration are seen, as the standard says.
    /// </summary>
    public static void PairIterable(DomRealm dom, JsObject proto, string name, Func<DomRealm, PlatformObject, IReadOnlyList<KeyValuePair<JsValue, JsValue>>> pairs, int id, int depth)
    {
        Realm realm = dom.Realm;
        var iteratorProto = new JsObject(Shape.Root(realm.IteratorPrototype, 0));
        iteratorProto.AddProperty(JsSymbol.ToStringTag, new JsValue((object)(name + " Iterator")), PropertyFlags.Configurable);
        PlatformObject Self(JsValue thisValue, string op)
            => thisValue.O is PlatformObject p && p.Info.Is(id, depth) ? p : throw JsException.TypeError($"Illegal invocation: {name}.prototype.{op}'s receiver is not a {name}");
        Operation(dom, iteratorProto, "next", 0, (t, _) =>
        {
            if (t.O is not PairIteratorState state)
                throw JsException.TypeError($"next called on an object that is not a {name} Iterator");
            JsObject result = realm.NewObject();
            IReadOnlyList<KeyValuePair<JsValue, JsValue>> list = state.Target == null ? [] : pairs(dom, state.Target);
            if (state.Target == null || state.Index >= list.Count)
            {
                state.Target = null;
                result.CreateDataProperty("value", JsValue.Undefined);
                result.CreateDataProperty("done", JsValue.True);
                return new JsValue(result);
            }
            KeyValuePair<JsValue, JsValue> pair = list[state.Index++];
            JsValue value = state.Kind switch
            {
                0 => pair.Key,
                1 => pair.Value,
                _ => new JsValue(realm.NewArray([pair.Key, pair.Value])),
            };
            result.CreateDataProperty("value", value);
            result.CreateDataProperty("done", JsValue.False);
            return new JsValue(result);
        });
        NativeCall make(int kind, string op) => (t, _) => new JsValue(new PairIteratorState(Shape.Root(iteratorProto, 0)) { Target = Self(t, op), Kind = kind });
        var entries = new NativeFunction(realm, "entries", 0, make(2, "entries"));
        proto.AddProperty("entries", new JsValue(entries), PropertyFlags.Default);
        Operation(dom, proto, "keys", 0, make(0, "keys"));
        Operation(dom, proto, "values", 0, make(1, "values"));
        Operation(dom, proto, "forEach", 1, (t, a) =>
        {
            PlatformObject self = Self(t, "forEach");
            if (Realm.Arg(a, 0).O is not JsFunction callback)
                throw JsException.TypeError($"Failed to execute 'forEach' on '{name}': parameter 1 is not of type 'Function'.");
            JsValue thisArg = Realm.Arg(a, 1);
            IReadOnlyList<KeyValuePair<JsValue, JsValue>> list = pairs(dom, self);
            for (int i = 0; i < list.Count; i++)
            {
                callback.Call3(thisArg, list[i].Value, list[i].Key, new JsValue(self));
                list = pairs(dom, self);
            }
            return JsValue.Undefined;
        });
        proto.AddProperty(JsSymbol.Iterator, new JsValue(entries), PropertyFlags.Hidden);
    }

    /// <summary>An asynchronous iterable (Web IDL §3.7.11): <c>values</c> and @@asyncIterator make the hand-written iterator.</summary>
    public static void AsyncIterable(DomRealm dom, JsObject proto, string name, Func<DomRealm, PlatformObject, ReadOnlySpan<JsValue>, JsObject> make, int id, int depth)
    {
        NativeCall call = (t, a) => t.O is PlatformObject p && p.Info.Is(id, depth) ? new JsValue(make(dom, p, a)) : throw JsException.TypeError($"Illegal invocation: the receiver is not a {name}");
        var values = new NativeFunction(dom.Realm, "values", 0, call);
        proto.AddProperty("values", new JsValue(values), PropertyFlags.Default);
        proto.AddProperty(JsSymbol.AsyncIterator, new JsValue(values), PropertyFlags.Hidden);
    }

    /// <summary>A pair iterator's state: its target (null once done), the next index and what it yields (keys, values, entries).</summary>
    private sealed class PairIteratorState(Shape shape) : JsObject(shape)
    {
        public PlatformObject Target;
        public int Index;
        public int Kind;
    }

    /// <summary>@@iterator alone, for an interface with an indexed getter and no iterable declaration (Web IDL §3.7.9).</summary>
    public static void IndexedIterator(DomRealm dom, JsObject proto) => proto.AddProperty(JsSymbol.Iterator, dom.Realm.ArrayPrototype.Get("values"), PropertyFlags.Hidden);

    // ---- brand checks and arguments

    /// <summary>The receiver's native when it implements the interface (the "this" conversion), else a TypeError.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T This<T>(JsValue thisValue, int id, int depth, string name) where T : class
    {
        if (thisValue.O is PlatformObject p && p.Native is T native && p.Info.Is(id, depth))
            return native;
        return Illegal<T>(name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static T Illegal<T>(string name) => throw JsException.TypeError($"Illegal invocation: the receiver is not a {name}");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Is(JsValue v, int id, int depth) => v.O is PlatformObject p && p.Info.Is(id, depth);

    public static bool IsInterface(JsValue thisValue, int id, int depth) => Is(thisValue, id, depth);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T NativeOf<T>(JsValue v) where T : class => ((PlatformObject)v.O).Native as T;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Arg<T>(JsValue v, int id, int depth, string iface, string where) where T : class
    {
        if (v.O is PlatformObject p && p.Native is T native && p.Info.Is(id, depth))
            return native;
        return NotA<T>(iface, where);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T NotA<T>(string iface, string where) => throw JsException.TypeError($"{where} is not of type '{iface}'.");

    /// <summary>An event target as a receiver: a platform object that is one, or the window (also for an undefined or null receiver).</summary>
    public static JsObject Target(DomRealm dom, JsValue thisValue)
    {
        if (thisValue.O is PlatformObject p && p.Info.Inherits(InterfaceIds.EventTarget))
            return p;
        if (thisValue.O == dom.Global || thisValue.IsNullish)
            return dom.Global;
        throw JsException.TypeError("Illegal invocation: the receiver is not an EventTarget");
    }

    /// <summary>The window as a receiver ([Global]: undefined and null are it).</summary>
    public static JsObject Global(DomRealm dom, JsValue thisValue)
    {
        if (thisValue.O == dom.Global || thisValue.IsNullish)
            return dom.Global;
        throw JsException.TypeError("Illegal invocation: the receiver is not a Window");
    }

    /// <summary>The interface of an HTML element of <paramref name="localName"/> (webref's element table): HTMLElement for a custom element name, HTMLUnknownElement for an unknown one.</summary>
    public static int ElementInterfaceOf(DomRealm dom, string localName)
        => Bindings.HtmlElements.TryGetValue(localName, out int id) ? id : CustomElements.IsValidName(localName) ? InterfaceIds.HTMLElement : InterfaceIds.HTMLUnknownElement;

    /// <summary>Where a [Global] interface's members go: the global object of a realm whose global it is, else <paramref name="proto"/>.</summary>
    public static JsObject GlobalTarget(DomRealm dom, int id, JsObject proto)
        => id == (dom.IsWorker ? InterfaceIds.DedicatedWorkerGlobalScope : InterfaceIds.Window) ? dom.Global : proto;

    public static bool IsTarget(DomRealm dom, JsValue v) => v.O == dom.Global || v.O is PlatformObject p && p.Info.Inherits(InterfaceIds.EventTarget);

    public static JsObject TargetArg(DomRealm dom, JsValue v, string where)
        => IsTarget(dom, v) ? (JsObject)v.O : throw JsException.TypeError($"{where} is not of type 'EventTarget'.");

    // ---- wrappers

    /// <summary>A node's wrapper: the one in its host slot, else a new one, of the interface its kind and tag give.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue Wrap(DomRealm dom, Node node)
    {
        if (node == null)
            return JsValue.Null;
        if (node.HostData is PlatformObject wrapper)
            return new JsValue(wrapper);
        return new JsValue(Make(dom, node));
    }

    public static PlatformObject WrapperOf(DomRealm dom, Node node) => node.HostData as PlatformObject ?? Make(dom, node);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static PlatformObject Make(DomRealm dom, Node node)
    {
        InterfaceInfo info = dom.InterfaceOf(node);
        var wrapper = new PlatformObject(info.InstanceShape, node, info);
        node.HostData = wrapper;
        dom.Wrapped(node);
        dom.WrappersMade++;
        if (info.HasUnforgeables)
            Unforgeables(info, wrapper);
        return wrapper;
    }

    public static JsValue Wrap(DomRealm dom, DomNative native) => native == null ? JsValue.Null : new JsValue(native.Wrapper);

    /// <summary>The wrapper of a browser-side native, made with it.</summary>
    public static T Make<T>(DomRealm dom, T native, int id) where T : DomNative
    {
        InterfaceInfo info = dom.Interfaces[id];
        var wrapper = new PlatformObject(info.InstanceShape, native, info);
        native.Wrapper = wrapper;
        Unforgeables(info, wrapper);
        return native;
    }

    /// <summary>What a constructor returns: the native's wrapper, its prototype taken from <paramref name="newTarget"/> (a subclass's).</summary>
    public static JsObject Construct(DomRealm dom, object native, int id, JsObject newTarget)
    {
        InterfaceInfo info = dom.Interfaces[id];
        JsObject proto = newTarget?.Get("prototype").O as JsObject ?? info.Prototype;
        Shape shape = proto == info.Prototype ? info.InstanceShape : Shape.Root(proto, 2);
        var wrapper = new PlatformObject(shape, native, info);
        if (native is DomNative d)
            d.Wrapper = wrapper;
        else if (native is Node node)
        {
            node.HostData = wrapper;
            dom.Wrapped(node);
        }
        Unforgeables(info, wrapper);
        return wrapper;
    }

    private static void Unforgeables(InterfaceInfo info, PlatformObject wrapper)
    {
        for (InterfaceInfo i = info; i != null; i = i.Parent)
        {
            if (i.Unforgeable is not { } members)
                continue;
            foreach (object key in members.OwnPropertyKeys())
            {
                members.TryGetOwnSlot(key, out JsValue value, out PropertyFlags flags);
                wrapper.AddProperty(key, value, flags);
            }
        }
    }

    // ---- extended attributes

    /// <summary>A [SameObject] attribute's value: made once per object, then the same each time.</summary>
    public static JsValue SameObject(JsValue thisValue, int index, DomRealm dom, Func<DomRealm, PlatformObject, JsValue> make)
    {
        var wrapper = (PlatformObject)thisValue.O;
        JsValue[] cache = wrapper.SameObjects ??= new JsValue[InterfaceIds.SameObjectCount];
        if (cache[index].O == null)
            cache[index] = make(dom, wrapper);
        return cache[index];
    }

    /// <summary>[PutForwards=name]: the assignment goes to the attribute's object.</summary>
    public static void PutForwards(JsValue target, string name, JsValue value)
    {
        if (target.O is not JsObject o)
            throw JsException.TypeError("[PutForwards]: not an object");
        if (!o.Set(name, value, target))
            throw JsException.TypeError($"Cannot assign to read only property '{name}'");
    }

    /// <summary>[Replaceable]: the assignment makes an own data property that hides the attribute.</summary>
    public static void Replace(JsValue thisValue, string name, JsValue value)
    {
        if (thisValue.O is JsObject o)
            o.DefineOwnProperty(name, PropertyDescriptor.Data(value, PropertyFlags.Default));
    }
}
