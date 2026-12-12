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

    public static void Attribute(DomRealm dom, JsObject target, string name, NativeCall get, NativeCall set, PropertyFlags flags)
    {
        // A window with no document (a worker-like shell global, as the web-platform-tests' script tests run in) has no
        // `document` either, which is how testharness.js tells its environment.
        if (target == dom.Global && name == "document" && dom.Host == null)
            return;
        var g = new NativeFunction(dom.Realm, "get " + name, 0, get);
        var s = set == null ? null : new NativeFunction(dom.Realm, "set " + name, 1, set);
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
            node.HostData = wrapper;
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
