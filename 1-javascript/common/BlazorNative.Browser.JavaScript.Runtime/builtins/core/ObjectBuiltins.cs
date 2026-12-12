using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Object, Object.prototype and Reflect (ECMA-262 §20.1, §28.1).</summary>
static class ObjectBuiltins
{
    public static void Install(Realm r)
    {
        var proto = r.ObjectPrototype;
        var ctor = r.Constructor("Object", 1, proto,
            (_, args) => Arg(args, 0).IsNullish ? r.NewObject() : Conversions.ToObject(args[0]),
            (args, nt) =>
            {
                if (nt != r.ObjectConstructor)
                    return new JsObject(Shape.Root(ScriptFunction.PrototypeFrom(nt, r), 0));
                return Arg(args, 0).IsNullish ? r.NewObject() : Conversions.ToObject(args[0]);
            });
        r.ObjectConstructor = ctor;

        r.Method(ctor, "getPrototypeOf", 1, (_, a) => Proto(Conversions.ToObject(Arg(a, 0)).GetPrototypeOf()));
        r.Method(ctor, "setPrototypeOf", 2, (_, a) =>
        {
            var o = RequireObjectCoercible(Arg(a, 0), "Object.setPrototypeOf");
            var p = Arg(a, 1);
            if (!p.IsObject && !p.IsNull)
                throw JsException.TypeError("Object prototype may only be an Object or null");
            if (o.O is JsObject obj && !obj.SetPrototypeOf(p.AsObject))
                throw JsException.TypeError("Cyclic or non-extensible [[SetPrototypeOf]]");
            return o;
        });
        r.Method(ctor, "create", 2, (_, a) =>
        {
            var p = Arg(a, 0);
            if (!p.IsObject && !p.IsNull)
                throw JsException.TypeError("Object prototype may only be an Object or null");
            var o = new JsObject(Shape.Root(p.AsObject, 0));
            if (!Arg(a, 1).IsUndefined)
                DefineProperties(o, a[1]);
            return o;
        });
        r.Method(ctor, "defineProperty", 3, (_, a) =>
        {
            var o = RequireObject(Arg(a, 0), "Object.defineProperty");
            var key = Conversions.ToPropertyKey(Arg(a, 1));
            DefineOrThrow(o, key, ToDescriptor(Arg(a, 2)));
            return a[0];
        });
        r.Method(ctor, "defineProperties", 2, (_, a) =>
        {
            DefineProperties(RequireObject(Arg(a, 0), "Object.defineProperties"), Arg(a, 1));
            return a[0];
        });
        r.Method(ctor, "getOwnPropertyDescriptor", 2, (_, a) =>
        {
            var o = Conversions.ToObject(Arg(a, 0));
            var key = Conversions.ToPropertyKey(Arg(a, 1));
            return o.GetOwnProperty(key, out var d) ? FromDescriptor(r, d) : JsValue.Undefined;
        });
        r.Method(ctor, "getOwnPropertyDescriptors", 1, (_, a) =>
        {
            var o = Conversions.ToObject(Arg(a, 0));
            var result = r.NewObject();
            foreach (var key in o.OwnPropertyKeys())
                if (o.GetOwnProperty(key, out var d))
                    result.CreateDataProperty(key, FromDescriptor(r, d));
            return result;
        });
        r.Method(ctor, "getOwnPropertyNames", 1, (_, a) =>
            r.NewArray(Conversions.ToObject(Arg(a, 0)).OwnPropertyKeys().Where(k => k is string).Select(k => new JsValue(k))));
        r.Method(ctor, "getOwnPropertySymbols", 1, (_, a) =>
            r.NewArray(Conversions.ToObject(Arg(a, 0)).OwnPropertyKeys().Where(k => k is JsSymbol).Select(k => new JsValue(k))));
        r.Method(ctor, "keys", 1, (_, a) => r.NewArray(EnumerableOwn(Conversions.ToObject(Arg(a, 0))).Select(k => new JsValue(k))));
        r.Method(ctor, "values", 1, (_, a) =>
        {
            var o = Conversions.ToObject(Arg(a, 0));
            return r.NewArray(EnumerableOwn(o).Select(k => o.Get(k)));
        });
        r.Method(ctor, "entries", 1, (_, a) =>
        {
            var o = Conversions.ToObject(Arg(a, 0));
            return r.NewArray(EnumerableOwn(o).Select(k => new JsValue(r.NewArray([new JsValue(k), o.Get(k)]))));
        });
        r.Method(ctor, "assign", 2, (_, a) =>
        {
            var target = Conversions.ToObject(Arg(a, 0));
            for (int i = 1; i < a.Length; i++)
            {
                if (a[i].IsNullish)
                    continue;
                var from = Conversions.ToObject(a[i]);
                foreach (var key in from.OwnPropertyKeys())
                    if (from.GetOwnProperty(key, out var d) && d.Enumerable)
                        SetOrThrow(target, key, from.Get(key));
            }
            return target;
        });
        r.Method(ctor, "is", 2, (_, a) => Operators.SameValue(Arg(a, 0), Arg(a, 1)));
        r.Method(ctor, "preventExtensions", 1, (_, a) =>
        {
            if (Arg(a, 0).O is JsObject o && !o.PreventExtensions())
                throw JsException.TypeError("Cannot prevent extensions");
            return Arg(a, 0);
        });
        r.Method(ctor, "isExtensible", 1, (_, a) => Arg(a, 0).O is JsObject o && o.IsExtensible());
        r.Method(ctor, "freeze", 1, (_, a) => SetIntegrity(Arg(a, 0), frozen: true));
        r.Method(ctor, "seal", 1, (_, a) => SetIntegrity(Arg(a, 0), frozen: false));
        r.Method(ctor, "isFrozen", 1, (_, a) => TestIntegrity(Arg(a, 0), frozen: true));
        r.Method(ctor, "isSealed", 1, (_, a) => TestIntegrity(Arg(a, 0), frozen: false));
        r.Method(ctor, "fromEntries", 1, (_, a) =>
        {
            var result = r.NewObject();
            IteratorBuiltins.ForEach(RequireObjectCoercible(Arg(a, 0), "Object.fromEntries"), entry =>
            {
                if (entry.O is not JsObject e)
                    throw JsException.TypeError("Iterator value is not an entry object");
                result.CreateDataProperty(Conversions.ToPropertyKey(e.Get("0")), e.Get("1"));
            });
            return result;
        });
        r.Method(ctor, "hasOwn", 2, (_, a) => Conversions.ToObject(Arg(a, 0)).HasOwnProperty(Conversions.ToPropertyKey(Arg(a, 1))));

        r.Method(proto, "hasOwnProperty", 1, (t, a) =>
        {
            var key = Conversions.ToPropertyKey(Arg(a, 0));
            return Conversions.ToObject(t).HasOwnProperty(key);
        });
        r.Method(proto, "isPrototypeOf", 1, (t, a) =>
        {
            if (Arg(a, 0).O is not JsObject v)
                return false;
            var o = Conversions.ToObject(t);
            for (v = v.GetPrototypeOf(); v is not null; v = v.GetPrototypeOf())
                if (v == o)
                    return true;
            return false;
        });
        r.Method(proto, "propertyIsEnumerable", 1, (t, a) =>
        {
            var key = Conversions.ToPropertyKey(Arg(a, 0));
            return Conversions.ToObject(t).GetOwnProperty(key, out var d) && d.Enumerable;
        });
        r.Method(proto, "toString", 0, (t, _) => ToStringTag(t));
        r.Method(proto, "toLocaleString", 0, (t, _) =>
        {
            var f = Operators.GetV(t, "toString");
            return Operators.Call(f, t, default);
        });
        r.Method(proto, "valueOf", 0, (t, _) => Conversions.ToObject(t));
        r.Getter(proto, "__proto__",
            (t, _) => Proto(Conversions.ToObject(t).GetPrototypeOf()),
            (t, a) =>
            {
                RequireObjectCoercible(t, "Object.prototype.__proto__");
                var p = Arg(a, 0);
                if ((p.IsObject || p.IsNull) && t.O is JsObject o && !o.SetPrototypeOf(p.AsObject))
                    throw JsException.TypeError("Cyclic or non-extensible [[SetPrototypeOf]]");
                return JsValue.Undefined;
            });

        InstallReflect(r);
    }

    static JsValue Proto(JsObject p) => p is null ? JsValue.Null : new JsValue(p);

    public static IEnumerable<object> EnumerableOwn(JsObject o)
    {
        foreach (var key in o.OwnPropertyKeys())
            if (key is string && o.GetOwnProperty(key, out var d) && d.Enumerable)
                yield return key;
    }

    static void DefineProperties(JsObject o, JsValue properties)
    {
        var props = Conversions.ToObject(properties);
        var descriptors = new List<(object, PropertyDescriptor)>();
        foreach (var key in props.OwnPropertyKeys())
            if (props.GetOwnProperty(key, out var d) && d.Enumerable)
                descriptors.Add((key, ToDescriptor(props.Get(key))));
        foreach (var (key, d) in descriptors)
            DefineOrThrow(o, key, d);
    }

    static JsValue SetIntegrity(JsValue v, bool frozen)
    {
        if (v.O is not JsObject o)
            return v;
        if (!o.PreventExtensions())
            throw JsException.TypeError("Cannot prevent extensions");
        foreach (var key in o.OwnPropertyKeys())
        {
            var d = new PropertyDescriptor { Configurable = false, Present = PropertyDescriptor.Fields.Configurable };
            if (frozen && o.GetOwnProperty(key, out var current) && !current.IsAccessor)
            {
                d.Writable = false;
                d.Present |= PropertyDescriptor.Fields.Writable;
            }
            DefineOrThrow(o, key, d);
        }
        return v;
    }

    static bool TestIntegrity(JsValue v, bool frozen)
    {
        if (v.O is not JsObject o)
            return true;
        if (o.IsExtensible())
            return false;
        foreach (var key in o.OwnPropertyKeys())
        {
            if (!o.GetOwnProperty(key, out var d))
                continue;
            if (d.Configurable || frozen && d.IsData && d.Writable)
                return false;
        }
        return true;
    }

    /// <summary>Object.prototype.toString (§20.1.3.6).</summary>
    public static JsValue ToStringTag(JsValue t)
    {
        if (t.IsUndefined)
            return "[object Undefined]";
        if (t.IsNull)
            return "[object Null]";
        var o = Conversions.ToObject(t);
        string builtin = o.BuiltinTag;
        var tag = o.Get(JsSymbol.ToStringTag);
        return "[object " + (tag.O as string ?? builtin) + "]";
    }

    static void InstallReflect(Realm r)
    {
        var reflect = r.NewObject();
        r.GlobalObject.AddProperty("Reflect", new JsValue(reflect), PropertyFlags.Hidden);
        reflect.AddProperty(JsSymbol.ToStringTag, "Reflect", PropertyFlags.Configurable);
        r.Method(reflect, "apply", 3, (_, a) =>
            RequireCallable(Arg(a, 0), "Reflect.apply").Call(Arg(a, 1), Operators.ListFromArrayLike(Arg(a, 2))));
        r.Method(reflect, "construct", 2, (_, a) =>
        {
            if (!Operators.IsConstructor(Arg(a, 0)))
                throw JsException.TypeError("Reflect.construct: target is not a constructor");
            var nt = a.Length > 2 ? a[2] : a[0];
            if (!Operators.IsConstructor(nt))
                throw JsException.TypeError("Reflect.construct: newTarget is not a constructor");
            return ((JsFunction)a[0].O).Construct(Operators.ListFromArrayLike(Arg(a, 1)), (JsObject)nt.O);
        });
        r.Method(reflect, "defineProperty", 3, (_, a) =>
            RequireObject(Arg(a, 0), "Reflect.defineProperty").DefineOwnProperty(Conversions.ToPropertyKey(Arg(a, 1)), ToDescriptor(Arg(a, 2))));
        r.Method(reflect, "deleteProperty", 2, (_, a) =>
            RequireObject(Arg(a, 0), "Reflect.deleteProperty").Delete(Conversions.ToPropertyKey(Arg(a, 1))));
        r.Method(reflect, "get", 2, (_, a) =>
        {
            var o = RequireObject(Arg(a, 0), "Reflect.get");
            return o.Get(Conversions.ToPropertyKey(Arg(a, 1)), a.Length > 2 ? a[2] : a[0]);
        });
        r.Method(reflect, "getOwnPropertyDescriptor", 2, (_, a) =>
            RequireObject(Arg(a, 0), "Reflect.getOwnPropertyDescriptor").GetOwnProperty(Conversions.ToPropertyKey(Arg(a, 1)), out var d) ? FromDescriptor(r, d) : JsValue.Undefined);
        r.Method(reflect, "getPrototypeOf", 1, (_, a) => Proto(RequireObject(Arg(a, 0), "Reflect.getPrototypeOf").GetPrototypeOf()));
        r.Method(reflect, "has", 2, (_, a) => RequireObject(Arg(a, 0), "Reflect.has").HasProperty(Conversions.ToPropertyKey(Arg(a, 1))));
        r.Method(reflect, "isExtensible", 1, (_, a) => RequireObject(Arg(a, 0), "Reflect.isExtensible").IsExtensible());
        r.Method(reflect, "ownKeys", 1, (_, a) => r.NewArray(RequireObject(Arg(a, 0), "Reflect.ownKeys").OwnPropertyKeys().Select(k => new JsValue(k))));
        r.Method(reflect, "preventExtensions", 1, (_, a) => RequireObject(Arg(a, 0), "Reflect.preventExtensions").PreventExtensions());
        r.Method(reflect, "set", 3, (_, a) =>
        {
            var o = RequireObject(Arg(a, 0), "Reflect.set");
            return o.Set(Conversions.ToPropertyKey(Arg(a, 1)), Arg(a, 2), a.Length > 3 ? a[3] : a[0]);
        });
        r.Method(reflect, "setPrototypeOf", 2, (_, a) =>
        {
            var o = RequireObject(Arg(a, 0), "Reflect.setPrototypeOf");
            var p = Arg(a, 1);
            if (!p.IsObject && !p.IsNull)
                throw JsException.TypeError("Object prototype may only be an Object or null");
            return o.SetPrototypeOf(p.AsObject);
        });
    }
}
