namespace BlazorNative.Browser.JavaScript;

/// <summary>Installs the ECMAScript built-ins in a new realm, in dependency order, and the helpers they share.</summary>
static class Builtins
{
    public static void Install(Realm r)
    {
        r.ThrowTypeError = new NativeFunction(r, "", 0, static (_, _) => throw JsException.TypeError("'caller', 'callee', and 'arguments' properties may not be accessed on strict mode functions or the arguments objects for calls to them"));
        var frozen = new PropertyDescriptor { Configurable = false, Present = PropertyDescriptor.Fields.Configurable };
        r.ThrowTypeError.DefineOwnProperty("length", frozen);
        r.ThrowTypeError.DefineOwnProperty("name", frozen);
        r.ThrowTypeError.PreventExtensions();
        ObjectBuiltins.Install(r);
        ReflectBuiltins.Install(r);
        ProxyBuiltins.Install(r);
        FunctionBuiltins.Install(r);
        SymbolBuiltins.Install(r);
        IteratorBuiltins.Install(r);
        AsyncIteratorBuiltins.Install(r);
        GeneratorBuiltins.Install(r);
        ArrayBuiltins.Install(r);
        StringBuiltins.Install(r);
        RegExpBuiltins.Install(r);
        NumberBuiltins.Install(r);
        BigIntBuiltins.Install(r);
        ArrayBufferBuiltins.Install(r);
        TypedArrayBuiltins.Install(r);
        DataViewBuiltins.Install(r);
        AtomicsBuiltins.Install(r);
        MathBuiltins.Install(r);
        ErrorBuiltins.Install(r);
        JsonBuiltins.Install(r);
        DateBuiltins.Install(r);
        Intl.Install(r);
        Collections.Install(r);
        WeakRefBuiltins.Install(r);
        PromiseBuiltins.Install(r);
        GlobalBuiltins.Install(r);
        UriBuiltins.Install(r);
        AnnexB.InstallEscape(r);
    }

    public static JsValue Arg(ReadOnlySpan<JsValue> args, int i) => i < args.Length ? args[i] : JsValue.Undefined;

    /// <summary>GetFunctionRealm: a bound function's is its target's.</summary>
    public static Realm FunctionRealm(JsObject f, Realm fallback)
    {
        while (f is BoundFunction bound)
            f = bound.Target;
        return JsFunction.RealmOf(f, fallback);
    }

    /// <summary>GetPrototypeFromConstructor: <paramref name="intrinsic"/> of <paramref name="newTarget"/>'s realm when its
    /// <c>prototype</c> is not an object.</summary>
    public static JsObject PrototypeFrom(JsObject newTarget, Realm realm, Func<Realm, JsObject> intrinsic)
    {
        if (newTarget is null)
            return intrinsic(realm);
        return newTarget.Get("prototype").O as JsObject ?? intrinsic(FunctionRealm(newTarget, realm));
    }

    public static JsObject RequireObject(JsValue v, string what) =>
        v.O as JsObject ?? throw JsException.TypeError($"{what} called on non-object");

    public static JsValue RequireObjectCoercible(JsValue v, string what) =>
        v.IsNullish ? throw JsException.TypeError($"{what} called on null or undefined") : v;

    public static JsFunction RequireCallable(JsValue v, string what) =>
        v.O as JsFunction ?? throw JsException.TypeError($"{what}: {Conversions.ToDisplayString(v)} is not a function");

    /// <summary>FromPropertyDescriptor: only the fields present (a proxy's <c>defineProperty</c> trap gets a partial one).</summary>
    public static JsValue FromDescriptor(Realm r, in PropertyDescriptor d)
    {
        var o = r.NewObject();
        if (d.Has(PropertyDescriptor.Fields.Value))
            o.AddProperty("value", d.Value, PropertyFlags.Default);
        if (d.Has(PropertyDescriptor.Fields.Writable))
            o.AddProperty("writable", d.Writable, PropertyFlags.Default);
        if (d.Has(PropertyDescriptor.Fields.Get))
            o.AddProperty("get", d.Get is null ? JsValue.Undefined : new JsValue(d.Get), PropertyFlags.Default);
        if (d.Has(PropertyDescriptor.Fields.Set))
            o.AddProperty("set", d.Set is null ? JsValue.Undefined : new JsValue(d.Set), PropertyFlags.Default);
        if (d.Has(PropertyDescriptor.Fields.Enumerable))
            o.AddProperty("enumerable", d.Enumerable, PropertyFlags.Default);
        if (d.Has(PropertyDescriptor.Fields.Configurable))
            o.AddProperty("configurable", d.Configurable, PropertyFlags.Default);
        return o;
    }

    /// <summary>ToPropertyDescriptor.</summary>
    public static PropertyDescriptor ToDescriptor(JsValue v)
    {
        if (v.O is not JsObject o)
            throw JsException.TypeError("Property description must be an object: " + Conversions.ToDisplayString(v));
        var d = new PropertyDescriptor();
        if (o.HasProperty("enumerable"))
        {
            d.Enumerable = Conversions.ToBoolean(o.Get("enumerable"));
            d.Present |= PropertyDescriptor.Fields.Enumerable;
        }
        if (o.HasProperty("configurable"))
        {
            d.Configurable = Conversions.ToBoolean(o.Get("configurable"));
            d.Present |= PropertyDescriptor.Fields.Configurable;
        }
        if (o.HasProperty("value"))
        {
            d.Value = o.Get("value");
            d.Present |= PropertyDescriptor.Fields.Value;
        }
        if (o.HasProperty("writable"))
        {
            d.Writable = Conversions.ToBoolean(o.Get("writable"));
            d.Present |= PropertyDescriptor.Fields.Writable;
        }
        if (o.HasProperty("get"))
        {
            var g = o.Get("get");
            if (!g.IsUndefined && !Operators.IsCallable(g))
                throw JsException.TypeError("Getter must be a function: " + Conversions.ToDisplayString(g));
            d.Get = g.O as JsFunction;
            d.Present |= PropertyDescriptor.Fields.Get;
        }
        if (o.HasProperty("set"))
        {
            var s = o.Get("set");
            if (!s.IsUndefined && !Operators.IsCallable(s))
                throw JsException.TypeError("Setter must be a function: " + Conversions.ToDisplayString(s));
            d.Set = s.O as JsFunction;
            d.Present |= PropertyDescriptor.Fields.Set;
        }
        if (d.IsAccessor && d.IsData)
            throw JsException.TypeError("Invalid property descriptor. Cannot both specify accessors and a value or writable attribute");
        return d;
    }

    /// <summary>A property assignment that throws when it fails, as built-ins do (Set with Throw = true).</summary>
    public static void SetOrThrow(JsObject o, object key, JsValue value)
    {
        if (!o.Set(key, value, new JsValue(o)))
            throw JsException.TypeError($"Cannot assign to read only property '{JsFunction.NameFor(key)}'");
    }

    public static void DefineOrThrow(JsObject o, object key, in PropertyDescriptor desc)
    {
        if (!o.DefineOwnProperty(key, desc))
            throw JsException.TypeError($"Cannot redefine property: {JsFunction.NameFor(key)}");
    }

    /// <summary>SetterThatIgnoresPrototypeProperties: an own data property on the receiver, never one on <paramref name="home"/>.</summary>
    public static void SetIgnoringPrototype(JsObject o, JsObject home, object key, JsValue v)
    {
        if (o == home)
            throw JsException.TypeError($"Cannot assign to read only property '{JsFunction.NameFor(key)}' of the prototype");
        if (o.GetOwnProperty(key, out _))
            SetOrThrow(o, key, v);
        else if (!o.CreateDataProperty(key, v))
            throw JsException.TypeError($"Cannot define property {JsFunction.NameFor(key)}, object is not extensible");
    }

    public static void DeleteOrThrow(JsObject o, object key)
    {
        if (!o.Delete(key))
            throw JsException.TypeError($"Cannot delete property '{JsFunction.NameFor(key)}'");
    }

    /// <summary>ToIntegerOrInfinity of a relative index, clamped to [0, length].</summary>
    public static double RelativeIndex(JsValue v, double length, double fallback)
    {
        if (v.IsUndefined)
            return fallback;
        double i = Conversions.ToIntegerOrInfinity(v);
        if (i < 0)
            return Math.Max(length + i, 0);
        return Math.Min(i, length);
    }

    public static JsValue Index(double i) => new(Conversions.NumberToString(i));

    public static object Key(double i) => i < uint.MaxValue ? Conversions.IndexToString((uint)i) : Conversions.NumberToString(i);
}
