namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// A Proxy exotic object's [[ProxyTarget]] and [[ProxyHandler]] and its internal methods (ECMA-262 §10.5), each trap's
/// invariants checked against the target. Shared by <see cref="ProxyObject"/> and <see cref="ProxyFunction"/>, since a
/// proxy for a function must itself be a <see cref="JsFunction"/>.
/// </summary>
/// <remarks>
/// Every proxy has <see cref="ProxyShape"/>, a dictionary shape no inline cache ever stores, and claims every key as
/// exotic (<see cref="JsObject.IsExoticKey"/>), so compiled code's fast paths never see past it: it costs ordinary
/// objects nothing on a cache hit.
/// </remarks>
public sealed class ProxyCore
{
    /// <summary>The shape of every proxy; its properties are never stored there.</summary>
    public static readonly Shape ProxyShape = Shape.NewDictionary(null, 0);

    JsObject target, handler;

    public ProxyCore(JsObject target, JsObject handler)
    {
        this.target = target;
        this.handler = handler;
    }

    /// <summary>ProxyCreate: a <see cref="ProxyFunction"/> when the target is callable.</summary>
    public static JsObject Create(JsValue target, JsValue handler)
    {
        if (target.O is not JsObject t)
            throw JsException.TypeError("Cannot create proxy with a non-object as target or handler");
        if (handler.O is not JsObject h)
            throw JsException.TypeError("Cannot create proxy with a non-object as target or handler");
        var core = new ProxyCore(t, h);
        return t.IsCallable ? new ProxyFunction(core, t.IsConstructor, (t as JsFunction)?.Realm ?? Realm.Current) : new ProxyObject(core);
    }

    public void Revoke() => target = handler = null;

    /// <summary>The handler's trap <paramref name="name"/> (null when undefined), with the target and the handler as they
    /// were before the lookup (which may revoke the proxy); a TypeError once revoked.</summary>
    JsFunction Trap(string name, out JsObject t, out JsValue h)
    {
        h = new JsValue(handler ?? throw JsException.TypeError($"Cannot perform '{name}' on a proxy that has been revoked"));
        t = target;
        return Operators.GetMethod(h, name);
    }

    static JsValue KeyValue(object key) => new(key);

    static bool TargetDesc(JsObject t, object key, out JsValue value, out PropertyFlags flags) => t.TryGetOwnSlot(key, out value, out flags);

    static bool IsConfigurable(PropertyFlags flags) => (flags & PropertyFlags.Configurable) != 0;

    static JsException Invariant(string trap, string what) => JsException.TypeError($"'{trap}' on proxy: {what}");

    // ---- §10.5.1–§10.5.4

    public JsObject GetPrototypeOf()
    {
        var trap = Trap("getPrototypeOf", out var t, out var h);
        if (trap is null)
            return t.GetPrototypeOf();
        var result = trap.Call1(h, t);
        if (!result.IsObject && !result.IsNull)
            throw Invariant("getPrototypeOf", "trap returned neither object nor null");
        var proto = result.AsObject;
        if (t.IsExtensible())
            return proto;
        if (proto != t.GetPrototypeOf())
            throw Invariant("getPrototypeOf", "proxy target is non-extensible but the trap did not return its actual prototype");
        return proto;
    }

    public bool SetPrototypeOf(JsObject proto)
    {
        var trap = Trap("setPrototypeOf", out var t, out var h);
        if (trap is null)
            return t.SetPrototypeOf(proto);
        if (!Conversions.ToBoolean(trap.Call2(h, t, proto is null ? JsValue.Null : proto)))
            return false;
        if (t.IsExtensible())
            return true;
        if (proto != t.GetPrototypeOf())
            throw Invariant("setPrototypeOf", "trap returned truish for setting a new prototype on the non-extensible proxy target");
        return true;
    }

    public bool IsExtensible()
    {
        var trap = Trap("isExtensible", out var t, out var h);
        if (trap is null)
            return t.IsExtensible();
        bool result = Conversions.ToBoolean(trap.Call1(h, t));
        if (result != t.IsExtensible())
            throw Invariant("isExtensible", $"trap result does not reflect extensibility of proxy target (which is '{!result}')");
        return result;
    }

    public bool PreventExtensions()
    {
        var trap = Trap("preventExtensions", out var t, out var h);
        if (trap is null)
            return t.PreventExtensions();
        bool result = Conversions.ToBoolean(trap.Call1(h, t));
        if (result && t.IsExtensible())
            throw Invariant("preventExtensions", "trap returned truish but the proxy target is extensible");
        return result;
    }

    // ---- §10.5.5 [[GetOwnProperty]], §10.5.6 [[DefineOwnProperty]]

    public bool GetOwnProperty(object key, out JsValue value, out PropertyFlags flags)
    {
        const string name = "getOwnPropertyDescriptor";
        var trap = Trap(name, out var t, out var h);
        if (trap is null)
            return t.TryGetOwnSlot(key, out value, out flags);
        var result = trap.Call2(h, t, KeyValue(key));
        if (!result.IsObject && !result.IsUndefined)
            throw Invariant(name, "trap returned neither object nor undefined");
        bool targetHas = TargetDesc(t, key, out var targetValue, out var targetFlags);
        if (result.IsUndefined)
        {
            value = default;
            flags = 0;
            if (!targetHas)
                return false;
            if (!IsConfigurable(targetFlags))
                throw Invariant(name, $"trap returned undefined for property '{JsFunction.NameFor(key)}' which is non-configurable in the proxy target");
            if (!t.IsExtensible())
                throw Invariant(name, $"trap returned undefined for property '{JsFunction.NameFor(key)}' which exists in the non-extensible proxy target");
            return false;
        }
        bool extensible = t.IsExtensible();
        var desc = Builtins.ToDescriptor(result);
        if (!desc.IsAccessor)
        {
            if (!desc.Has(PropertyDescriptor.Fields.Value))
                desc.Value = JsValue.Undefined;
            desc.Present |= PropertyDescriptor.Fields.Value | PropertyDescriptor.Fields.Writable;
        }
        if (!IsCompatible(extensible, desc, targetHas, targetValue, targetFlags))
            throw Invariant(name, $"trap returned descriptor for property '{JsFunction.NameFor(key)}' that is incompatible with the existing property in the proxy target");
        if (!desc.Configurable)
        {
            if (!targetHas || IsConfigurable(targetFlags))
                throw Invariant(name, $"trap reported non-configurability for property '{JsFunction.NameFor(key)}' which is either non-existent or configurable in the proxy target");
            if (!desc.IsAccessor && !desc.Writable && (targetFlags & PropertyFlags.Writable) != 0)
                throw Invariant(name, $"trap reported non-configurable and writable for property '{JsFunction.NameFor(key)}' which is non-configurable, non-writable in the proxy target");
        }
        flags = desc.ToFlags();
        value = desc.IsAccessor ? new JsValue(new Accessor(desc.Get, desc.Set)) : desc.Value;
        return true;
    }

    /// <summary>IsCompatiblePropertyDescriptor.</summary>
    static bool IsCompatible(bool extensible, in PropertyDescriptor desc, bool has, JsValue current, PropertyFlags flags) =>
        has ? JsObject.ValidateChange(desc, current, flags, out _, out _) : extensible;

    public bool DefineOwnProperty(object key, in PropertyDescriptor desc)
    {
        const string name = "defineProperty";
        var trap = Trap(name, out var t, out var h);
        if (trap is null)
            return t.DefineOwnProperty(key, desc);
        var descObj = Builtins.FromDescriptor(Realm.Current, desc);
        if (!Conversions.ToBoolean(trap.Call3(h, t, KeyValue(key), descObj)))
            return false;
        bool targetHas = TargetDesc(t, key, out var targetValue, out var targetFlags);
        bool extensible = t.IsExtensible();
        bool settingConfigFalse = desc.Has(PropertyDescriptor.Fields.Configurable) && !desc.Configurable;
        if (!targetHas)
        {
            if (!extensible)
                throw Invariant(name, $"trap returned truish for adding property '{JsFunction.NameFor(key)}' to the non-extensible proxy target");
            if (settingConfigFalse)
                throw Invariant(name, $"trap returned truish for defining non-configurable property '{JsFunction.NameFor(key)}' which is non-existent in the proxy target");
            return true;
        }
        if (!IsCompatible(extensible, desc, true, targetValue, targetFlags))
            throw Invariant(name, $"trap returned truish for adding property '{JsFunction.NameFor(key)}' that is incompatible with the existing property in the proxy target");
        if (settingConfigFalse && IsConfigurable(targetFlags))
            throw Invariant(name, $"trap returned truish for defining non-configurable property '{JsFunction.NameFor(key)}' which is configurable in the proxy target");
        if ((targetFlags & (PropertyFlags.Accessor | PropertyFlags.Configurable | PropertyFlags.Writable)) == PropertyFlags.Writable
            && desc.Has(PropertyDescriptor.Fields.Writable) && !desc.Writable)
            throw Invariant(name, $"trap returned truish for defining non-configurable property '{JsFunction.NameFor(key)}' which cannot be non-writable, unless there exists a corresponding non-configurable, non-writable own property of the target object");
        return true;
    }

    // ---- §10.5.7–§10.5.10

    public bool HasProperty(object key)
    {
        var trap = Trap("has", out var t, out var h);
        if (trap is null)
            return t.HasProperty(key);
        bool result = Conversions.ToBoolean(trap.Call2(h, t, KeyValue(key)));
        if (!result && TargetDesc(t, key, out _, out var flags))
        {
            if (!IsConfigurable(flags))
                throw Invariant("has", $"trap returned falsish for property '{JsFunction.NameFor(key)}' which exists in the proxy target as non-configurable");
            if (!t.IsExtensible())
                throw Invariant("has", $"trap returned falsish for property '{JsFunction.NameFor(key)}' but the proxy target is not extensible");
        }
        return result;
    }

    public JsValue Get(object key, JsValue receiver)
    {
        var trap = Trap("get", out var t, out var h);
        if (trap is null)
            return t.Get(key, receiver);
        var result = trap.Call3(h, t, KeyValue(key), receiver);
        if (TargetDesc(t, key, out var value, out var flags) && !IsConfigurable(flags))
        {
            if ((flags & (PropertyFlags.Accessor | PropertyFlags.Writable)) == 0 && !Operators.SameValue(result, value))
                throw Invariant("get", $"property '{JsFunction.NameFor(key)}' is a read-only and non-configurable data property on the proxy target but the proxy did not return its actual value");
            if ((flags & PropertyFlags.Accessor) != 0 && ((Accessor)value.O).Get is null && !result.IsUndefined)
                throw Invariant("get", $"property '{JsFunction.NameFor(key)}' is a non-configurable accessor property on the proxy target and does not have a getter function, but the trap did not return 'undefined'");
        }
        return result;
    }

    public bool Set(object key, JsValue v, JsValue receiver)
    {
        var trap = Trap("set", out var t, out var h);
        if (trap is null)
            return t.Set(key, v, receiver);
        if (!Conversions.ToBoolean(trap.Call(h, [t, KeyValue(key), v, receiver])))
            return false;
        if (TargetDesc(t, key, out var value, out var flags) && !IsConfigurable(flags))
        {
            if ((flags & (PropertyFlags.Accessor | PropertyFlags.Writable)) == 0 && !Operators.SameValue(v, value))
                throw Invariant("set", $"trap returned truish for property '{JsFunction.NameFor(key)}' which exists in the proxy target as a non-configurable and non-writable data property with a different value");
            if ((flags & PropertyFlags.Accessor) != 0 && ((Accessor)value.O).Set is null)
                throw Invariant("set", $"trap returned truish for property '{JsFunction.NameFor(key)}' which exists in the proxy target as a non-configurable and non-writable accessor property without a setter");
        }
        return true;
    }

    public bool Delete(object key)
    {
        var trap = Trap("deleteProperty", out var t, out var h);
        if (trap is null)
            return t.Delete(key);
        if (!Conversions.ToBoolean(trap.Call2(h, t, KeyValue(key))))
            return false;
        if (!TargetDesc(t, key, out _, out var flags))
            return true;
        if (!IsConfigurable(flags))
            throw Invariant("deleteProperty", $"trap returned truish for property '{JsFunction.NameFor(key)}' which is non-configurable in the proxy target");
        if (!t.IsExtensible())
            throw Invariant("deleteProperty", $"trap returned truish for property '{JsFunction.NameFor(key)}' but the proxy target is non-extensible");
        return true;
    }

    // ---- §10.5.11 [[OwnPropertyKeys]]

    public List<object> OwnPropertyKeys()
    {
        const string name = "ownKeys";
        var trap = Trap(name, out var t, out var h);
        if (trap is null)
            return t.OwnPropertyKeys();
        var array = trap.Call1(h, t);
        if (array.O is not JsObject list)
            throw Invariant(name, "trap result must be an object");
        double length = Operators.LengthOf(list);
        var keys = new List<object>();
        var unique = new HashSet<object>(KeyComparer.Instance);
        for (uint i = 0; i < length; i++)
        {
            var k = list.Get(Conversions.IndexToString(i));
            if (k.O is not (string or JsSymbol))
                throw Invariant(name, $"{Conversions.ToDisplayString(k)} is not a valid property name");
            if (!unique.Add(k.O))
                throw Invariant(name, $"trap returned duplicate entries");
            keys.Add(k.O);
        }
        bool extensible = t.IsExtensible();
        var targetKeys = t.OwnPropertyKeys();
        var configurable = new List<object>();
        var nonConfigurable = new List<object>();
        foreach (var k in targetKeys)
        {
            if (TargetDesc(t, k, out _, out var flags) && !IsConfigurable(flags))
                nonConfigurable.Add(k);
            else
                configurable.Add(k);
        }
        if (extensible && nonConfigurable.Count == 0)
            return keys;
        foreach (var k in nonConfigurable)
            if (!unique.Remove(k))
                throw Invariant(name, $"trap result did not include '{JsFunction.NameFor(k)}'");
        if (extensible)
            return keys;
        foreach (var k in configurable)
            if (!unique.Remove(k))
                throw Invariant(name, $"trap result did not include '{JsFunction.NameFor(k)}'");
        if (unique.Count > 0)
            throw Invariant(name, "trap returned extra keys but proxy target is non-extensible");
        return keys;
    }

    // ---- §10.5.12 [[Call]], §10.5.13 [[Construct]], IsArray

    public JsValue Call(JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        var trap = Trap("apply", out var t, out var h);
        if (trap is null)
            return Operators.Call(t, thisValue, args);
        return trap.Call3(h, t, thisValue, Realm.Current.NewArray(args.ToArray()));
    }

    public JsObject Construct(ReadOnlySpan<JsValue> args, JsObject newTarget)
    {
        var trap = Trap("construct", out var t, out var h);
        if (trap is null)
            return Operators.Construct(t, args, newTarget);
        var result = trap.Call3(h, t, Realm.Current.NewArray(args.ToArray()), newTarget);
        return result.O as JsObject ?? throw Invariant("construct", "trap returned non-object");
    }

    public Realm FunctionRealm(Realm fallback) =>
        JsFunction.RealmOf(target ?? throw JsException.TypeError("Cannot get the realm of a proxy that has been revoked"), fallback);

    public bool IsArray =>(target ?? throw JsException.TypeError("Cannot perform 'IsArray' on a proxy that has been revoked")).IsArray;
}

/// <summary>A Proxy exotic object whose target is not callable.</summary>
public sealed class ProxyObject : JsObject
{
    public readonly ProxyCore Core;

    public ProxyObject(ProxyCore core) : base(ProxyCore.ProxyShape) => Core = core;

    public override bool HasOrdinaryKeys => false;

    public override string BuiltinTag => Core.IsArray ? "Array" : "Object";
    public override bool IsArray => Core.IsArray;
    public override bool IsExoticKey(object key) => true;
    public override JsObject GetPrototypeOf() => Core.GetPrototypeOf();
    public override bool SetPrototypeOf(JsObject proto) => Core.SetPrototypeOf(proto);
    public override bool IsExtensible() => Core.IsExtensible();
    public override bool PreventExtensions() => Core.PreventExtensions();
    public override bool TryGetOwnSlot(object key, out JsValue value, out PropertyFlags flags) => Core.GetOwnProperty(key, out value, out flags);
    public override bool DefineOwnProperty(object key, in PropertyDescriptor desc) => Core.DefineOwnProperty(key, desc);
    public override bool HasProperty(object key) => Core.HasProperty(key);
    public override JsValue Get(object key, JsValue receiver) => Core.Get(key, receiver);
    public override bool Set(object key, JsValue value, JsValue receiver) => Core.Set(key, value, receiver);
    public override bool Delete(object key) => Core.Delete(key);
    public override List<object> OwnPropertyKeys() => Core.OwnPropertyKeys();
}

/// <summary>A Proxy exotic object whose target is callable: [[Call]], and [[Construct]] when the target has it.</summary>
public sealed class ProxyFunction : JsFunction
{
    public readonly ProxyCore Core;
    readonly bool isConstructor;

    public ProxyFunction(ProxyCore core, bool isConstructor, Realm realm) : base(ProxyCore.ProxyShape, realm)
    {
        Core = core;
        this.isConstructor = isConstructor;
    }

    public override bool IsConstructor => isConstructor;
    public override bool HasOrdinaryKeys => false;
    public override string BuiltinTag => Core.IsArray ? "Array" : "Function";
    public override bool IsArray => Core.IsArray;
    public override bool IsExoticKey(object key) => true;
    public override JsObject GetPrototypeOf() => Core.GetPrototypeOf();
    public override bool SetPrototypeOf(JsObject proto) => Core.SetPrototypeOf(proto);
    public override bool IsExtensible() => Core.IsExtensible();
    public override bool PreventExtensions() => Core.PreventExtensions();
    public override bool TryGetOwnSlot(object key, out JsValue value, out PropertyFlags flags) => Core.GetOwnProperty(key, out value, out flags);
    public override bool DefineOwnProperty(object key, in PropertyDescriptor desc) => Core.DefineOwnProperty(key, desc);
    public override bool HasProperty(object key) => Core.HasProperty(key);
    public override JsValue Get(object key, JsValue receiver) => Core.Get(key, receiver);
    public override bool Set(object key, JsValue value, JsValue receiver) => Core.Set(key, value, receiver);
    public override bool Delete(object key) => Core.Delete(key);
    public override List<object> OwnPropertyKeys() => Core.OwnPropertyKeys();

    public override JsValue Call(JsValue thisValue, ReadOnlySpan<JsValue> args) => Core.Call(thisValue, args);

    public override JsObject Construct(ReadOnlySpan<JsValue> args, JsObject newTarget) =>
        isConstructor ? Core.Construct(args, newTarget) : throw JsException.TypeError("proxy is not a constructor");
}
