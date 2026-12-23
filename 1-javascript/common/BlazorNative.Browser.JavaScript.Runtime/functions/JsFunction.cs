namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// A callable object. Calls with up to three arguments have their own entry points, so a call site passes arguments in
/// registers and no array is made; <see cref="Call(JsValue, ReadOnlySpan{JsValue})"/> takes any number.
/// </summary>
public abstract class JsFunction : JsObject
{
    public readonly Realm Realm;

    protected JsFunction(Shape shape, Realm realm) : base(shape) => Realm = realm;

    public override string BuiltinTag => "Function";
    public override bool IsCallable => true;

    public abstract JsValue Call(JsValue thisValue, ReadOnlySpan<JsValue> args);

    public virtual JsValue Call0(JsValue thisValue) => Call(thisValue, default);
    public virtual JsValue Call1(JsValue thisValue, JsValue a0) => Call(thisValue, [a0]);
    public virtual JsValue Call2(JsValue thisValue, JsValue a0, JsValue a1) => Call(thisValue, [a0, a1]);
    public virtual JsValue Call3(JsValue thisValue, JsValue a0, JsValue a1, JsValue a2) => Call(thisValue, [a0, a1, a2]);
    public virtual JsValue Call4(JsValue thisValue, JsValue a0, JsValue a1, JsValue a2, JsValue a3) => Call(thisValue, [a0, a1, a2, a3]);
    public virtual JsValue Call5(JsValue thisValue, JsValue a0, JsValue a1, JsValue a2, JsValue a3, JsValue a4) => Call(thisValue, [a0, a1, a2, a3, a4]);
    public virtual JsValue Call6(JsValue thisValue, JsValue a0, JsValue a1, JsValue a2, JsValue a3, JsValue a4, JsValue a5) => Call(thisValue, [a0, a1, a2, a3, a4, a5]);

    /// <summary>[[Construct]]; only for objects whose <see cref="JsObject.IsConstructor"/> is true.</summary>
    public virtual JsObject Construct(ReadOnlySpan<JsValue> args, JsObject newTarget) => throw JsException.TypeError("not a constructor");

    /// <summary>GetFunctionRealm (§7.3.24): a proxy's is its target's, a TypeError once revoked; <paramref name="fallback"/>
    /// for an object that is not a function.</summary>
    public static Realm RealmOf(JsObject f, Realm fallback) => f switch
    {
        ProxyFunction p => p.Core.FunctionRealm(fallback),
        JsFunction fn => fn.Realm,
        _ => fallback,
    };

    /// <summary>Sets <c>length</c> and <c>name</c>, in that order, as every function has them (SetFunctionLength, SetFunctionName).</summary>
    public void InitLengthAndName(double length, JsValue name)
    {
        AddProperty("length", new JsValue(length), PropertyFlags.Configurable);
        AddProperty("name", name, PropertyFlags.Configurable);
    }

    /// <summary>The name a property key gives a function (SetFunctionName): a symbol's description in brackets, with an
    /// optional <c>get</c> or <c>set</c> prefix.</summary>
    public static string NameFor(object key, string prefix = null)
    {
        string name = key switch
        {
            JsSymbol { Description: null } => "",
            JsSymbol symbol => "[" + symbol.Description + "]",
            PrivateName p => p.Name,
            _ => (string)key,
        };
        return prefix is null ? name : prefix + " " + name;
    }
}

/// <summary>A built-in's behaviour when called: <paramref name="args"/> holds exactly what the caller passed.</summary>
public delegate JsValue NativeCall(JsValue thisValue, ReadOnlySpan<JsValue> args);

/// <summary>A built-in constructor's behaviour under <c>new</c> (or <c>super()</c>).</summary>
public delegate JsObject NativeConstruct(ReadOnlySpan<JsValue> args, JsObject newTarget);

/// <summary>A built-in function (ECMA-262 §10.3).</summary>
public sealed class NativeFunction : JsFunction
{
    readonly NativeCall call;
    readonly NativeConstruct construct;

    public NativeFunction(Realm realm, string name, int length, NativeCall call, NativeConstruct construct = null, JsObject proto = null)
        : base(Shape.Root(proto ?? realm.FunctionPrototype, 0), realm)
    {
        this.call = call;
        this.construct = construct;
        InitLengthAndName(length, name);
    }

    public override bool IsConstructor => construct is not null;

    /// <summary>For a built-in of one number to one number (Math's): called directly when the argument is a number.</summary>
    public Func<double, double> Number1;

    public override JsValue Call(JsValue thisValue, ReadOnlySpan<JsValue> args) => call(thisValue, args);
    public override JsValue Call0(JsValue thisValue) => call(thisValue, default);

    public override JsObject Construct(ReadOnlySpan<JsValue> args, JsObject newTarget) =>
        construct is null ? throw JsException.TypeError("not a constructor") : construct(args, newTarget);
}

/// <summary>A function made by <c>Function.prototype.bind</c> (ECMA-262 §10.4.1).</summary>
public sealed class BoundFunction : JsFunction
{
    public readonly JsFunction Target;
    public readonly JsValue BoundThis;
    public readonly JsValue[] BoundArgs;

    public BoundFunction(Realm realm, JsFunction target, JsValue boundThis, JsValue[] boundArgs)
        : base(Shape.Root(target.GetPrototypeOf(), 0), realm)
    {
        Target = target;
        BoundThis = boundThis;
        BoundArgs = boundArgs;
    }

    public override bool IsConstructor => Target.IsConstructor;

    public override JsValue Call(JsValue thisValue, ReadOnlySpan<JsValue> args) => Target.Call(BoundThis, Concat(args));

    // A bound function with no bound arguments, or one, passes the arguments on without an array (W46: React-Redux's
    // bound callbacks made one per call).
    public override JsValue Call0(JsValue thisValue) => BoundArgs.Length switch
    {
        0 => Target.Call0(BoundThis),
        1 => Target.Call1(BoundThis, BoundArgs[0]),
        _ => Target.Call(BoundThis, BoundArgs),
    };

    public override JsValue Call1(JsValue thisValue, JsValue a0) => BoundArgs.Length switch
    {
        0 => Target.Call1(BoundThis, a0),
        1 => Target.Call2(BoundThis, BoundArgs[0], a0),
        _ => Target.Call(BoundThis, Concat([a0])),
    };

    public override JsValue Call2(JsValue thisValue, JsValue a0, JsValue a1) => BoundArgs.Length switch
    {
        0 => Target.Call2(BoundThis, a0, a1),
        1 => Target.Call3(BoundThis, BoundArgs[0], a0, a1),
        _ => Target.Call(BoundThis, Concat([a0, a1])),
    };

    public override JsValue Call3(JsValue thisValue, JsValue a0, JsValue a1, JsValue a2) => BoundArgs.Length == 0
        ? Target.Call3(BoundThis, a0, a1, a2)
        : Target.Call(BoundThis, Concat([a0, a1, a2]));

    public override JsObject Construct(ReadOnlySpan<JsValue> args, JsObject newTarget) =>
        Target.Construct(Concat(args), newTarget == this ? Target : newTarget);

    ReadOnlySpan<JsValue> Concat(ReadOnlySpan<JsValue> args)
    {
        if (BoundArgs.Length == 0)
            return args;
        var all = new JsValue[BoundArgs.Length + args.Length];
        BoundArgs.CopyTo(all, 0);
        args.CopyTo(all.AsSpan(BoundArgs.Length));
        return all;
    }
}
