using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Calls, <c>new</c>, <c>super</c>, and the per-call checks compiled code makes.</summary>
public static partial class Op
{
    // Calls: a compiled function (sealed, so tested by its method table) inline, anything else out of line.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue Call0(JsValue f, JsValue thisValue) =>
        f.O is ScriptFunction sf ? sf.Call0(thisValue) : CallSlow(f, thisValue, default, null);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue Call1(JsValue f, JsValue thisValue, JsValue a0) =>
        f.O is ScriptFunction sf ? sf.Call1(thisValue, a0) : Call1Slow(f, thisValue, a0, null);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue Call2(JsValue f, JsValue thisValue, JsValue a0, JsValue a1) =>
        f.O is ScriptFunction sf ? sf.Call2(thisValue, a0, a1) : CallSlow(f, thisValue, [a0, a1], null);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue Call3(JsValue f, JsValue thisValue, JsValue a0, JsValue a1, JsValue a2) =>
        f.O is ScriptFunction sf ? sf.Call3(thisValue, a0, a1, a2) : CallSlow(f, thisValue, [a0, a1, a2], null);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue Call4(JsValue f, JsValue thisValue, JsValue a0, JsValue a1, JsValue a2, JsValue a3) =>
        f.O is ScriptFunction sf ? sf.Call4(thisValue, a0, a1, a2, a3) : CallSlow(f, thisValue, [a0, a1, a2, a3], null);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue Call5(JsValue f, JsValue thisValue, JsValue a0, JsValue a1, JsValue a2, JsValue a3, JsValue a4) =>
        f.O is ScriptFunction sf ? sf.Call5(thisValue, a0, a1, a2, a3, a4) : CallSlow(f, thisValue, [a0, a1, a2, a3, a4], null);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue Call6(JsValue f, JsValue thisValue, JsValue a0, JsValue a1, JsValue a2, JsValue a3, JsValue a4, JsValue a5) =>
        f.O is ScriptFunction sf ? sf.Call6(thisValue, a0, a1, a2, a3, a4, a5) : CallSlow(f, thisValue, [a0, a1, a2, a3, a4, a5], null);

    /// <remarks><paramref name="args"/> is made for this call alone (compiled code's spread or tagged template).</remarks>
    public static JsValue CallN(JsValue f, JsValue thisValue, JsValue[] args) =>
        f.O is ScriptFunction sf ? sf.CallArray(thisValue, args) : CallSlow(f, thisValue, args, null);

    /// <summary>A built-in or bound function, or not a function (a TypeError naming the member when there is one).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static JsValue CallSlow(JsValue f, JsValue thisValue, ReadOnlySpan<JsValue> args, PropertySite site)
    {
        if (f.O is JsFunction fn)
            return fn.Call(thisValue, args);
        throw site is null ? NotCallable(f) : NotCallableMember(f, site);
    }

    /// <summary>One argument: a numeric built-in (Math's) on a number runs without the generic call.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static JsValue Call1Slow(JsValue f, JsValue thisValue, JsValue a0, PropertySite site)
    {
        if (f.O is NativeFunction { Number1: { } unary } && a0.O is null)
            return new JsValue(unary(a0.D));
        if (f.O is JsFunction fn)
            return fn.Call1(thisValue, a0);
        throw site is null ? NotCallable(f) : NotCallableMember(f, site);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static JsException NotCallable(JsValue f) => JsException.TypeError($"{Conversions.ToDisplayString(f)} is not a function");

    [MethodImpl(MethodImplOptions.NoInlining)]
    static JsException NotCallableMember(JsValue f, PropertySite site) =>
        JsException.TypeError($"{(f.IsUndefined ? site.ToString() : Conversions.ToDisplayString(f))} is not a function");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue CallMethod0(JsValue target, PropertySite site)
    {
        var f = GetNamed(target, site);
        return f.O is ScriptFunction sf ? sf.Call0(target) : CallSlow(f, target, default, site);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue CallMethod1(JsValue target, PropertySite site, JsValue a0)
    {
        var f = GetNamed(target, site);
        return f.O is ScriptFunction sf ? sf.Call1(target, a0) : Call1Slow(f, target, a0, site);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue CallMethod2(JsValue target, PropertySite site, JsValue a0, JsValue a1)
    {
        var f = GetNamed(target, site);
        return f.O is ScriptFunction sf ? sf.Call2(target, a0, a1) : CallSlow(f, target, [a0, a1], site);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue CallMethod3(JsValue target, PropertySite site, JsValue a0, JsValue a1, JsValue a2)
    {
        var f = GetNamed(target, site);
        return f.O is ScriptFunction sf ? sf.Call3(target, a0, a1, a2) : CallSlow(f, target, [a0, a1, a2], site);
    }

    public static JsValue CallMethodN(JsValue target, PropertySite site, JsValue[] args)
    {
        var f = GetNamed(target, site);
        return f.O is ScriptFunction sf ? sf.CallArray(target, args) : CallSlow(f, target, args, site);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static JsException NotConstructor(JsValue f) => JsException.TypeError($"{Conversions.ToDisplayString(f)} is not a constructor");

    public static JsValue New(JsValue f, JsValue[] args) =>
        f.O is JsFunction fn && fn.IsConstructor ? new JsValue(fn.Construct(args, fn)) : throw NotConstructor(f);

    public static JsValue New0(JsValue f) =>
        f.O is JsFunction fn && fn.IsConstructor ? new JsValue(fn.Construct(default, fn)) : throw NotConstructor(f);

    public static JsValue New1(JsValue f, JsValue a0)
    {
        if (f.O is ScriptFunction sf)
            return new JsValue(sf.Construct1(a0));
        return f.O is JsFunction fn && fn.IsConstructor ? new JsValue(fn.Construct([a0], fn)) : throw NotConstructor(f);
    }

    public static JsValue New2(JsValue f, JsValue a0, JsValue a1) =>
        f.O is JsFunction fn && fn.IsConstructor ? new JsValue(fn.Construct([a0, a1], fn)) : throw NotConstructor(f);

    public static JsValue New3(JsValue f, JsValue a0, JsValue a1, JsValue a2) =>
        f.O is JsFunction fn && fn.IsConstructor ? new JsValue(fn.Construct([a0, a1, a2], fn)) : throw NotConstructor(f);

    /// <summary>
    /// <c>eval(...)</c>: when the name is still %eval%, a direct eval: compiled against the caller's scopes at
    /// <paramref name="site"/>, run over the caller's environment there (Browser-Plan JS7).
    /// </summary>
    public static JsValue CallEval(JsValue f, JsValue[] args, bool strict, object site, JsValue[] env, ScriptFunction current, ModuleCode referrer, Realm realm)
    {
        if (f.O is JsFunction fn && fn == realm.EvalFunction)
        {
            if (args.Length == 0)
                return JsValue.Undefined;
            if (args[0].O is not string code)
                return args[0];
            return realm.EvalEvaluator(realm, code, strict, referrer.BaseUrl, new EvalScope(site, env, current));
        }
        return CallN(f, JsValue.Undefined, args);
    }

    const int StackStep = 16 * 1024;
    const int StackWindow = 1024 * 1024;

    /// <summary>
    /// Deep recursion throws RangeError before the .NET stack overflows (Browser-Plan §4.1). The runtime's check
    /// (<see cref="RuntimeHelpers.TryEnsureSufficientExecutionStack"/>, whose margin exceeds <see cref="StackStep"/>) runs
    /// only when a call is deeper than any checked before, or outside the window above the realm's last checked point
    /// (another thread's stack): the common case is one subtraction and compare, with no thread-static access, which a
    /// DynamicMethod pays a helper call for.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static unsafe void CheckStack(Realm realm)
    {
        byte marker;
        if ((nuint)(&marker) - realm.StackLimit >= StackWindow)
            CheckStackSlow(realm, (nuint)(&marker));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CheckStackSlow(Realm realm, nuint address)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw JsException.RangeError("Maximum call stack size exceeded");
        realm.StackLimit = address - StackStep;
    }

    // ---- this and super

    /// <summary>Sloppy-mode <c>this</c> (OrdinaryCallBindThis): undefined and null become the global object, primitives objects.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static JsValue SloppyThis(JsValue thisValue, ScriptFunction f) => thisValue.ObjectOrNull is not null ? thisValue : SloppyThisSlow(thisValue, f);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static JsValue SloppyThisSlow(JsValue thisValue, ScriptFunction f)
    {
        if (thisValue.IsNullish)
            return new JsValue(f.Realm.GlobalObject);
        return new JsValue(f.Realm.Wrap(thisValue));
    }

    /// <summary>A derived constructor's <c>this</c> before <c>super()</c> bound it.</summary>
    public static JsValue CheckThis(JsValue thisValue)
    {
        if (thisValue.IsUninitialized)
            throw JsException.ReferenceError("Must call super constructor in derived class before accessing 'this' or returning from derived constructor");
        return thisValue;
    }

    /// <summary>A class constructor called without <c>new</c>.</summary>
    public static void ThrowClassCall(ScriptFunction f) =>
        throw JsException.TypeError($"Class constructor {f.Code.Name} cannot be invoked without 'new'");

    /// <summary><c>super(...args)</c>: constructs the parent with <c>new.target</c>, then runs the class's field
    /// initializers on the result. <paramref name="current"/> is the derived constructor's function object.</summary>
    public static JsValue SuperCall(ScriptFunction current, JsObject newTarget, JsValue thisValue, JsValue[] args)
    {
        var parent = current.GetPrototypeOf();
        if (parent is not JsFunction pf || !pf.IsConstructor)
            throw JsException.TypeError("Super constructor is not a constructor");
        if (newTarget is null)
            throw JsException.SyntaxError("'super' keyword unexpected here");
        var result = pf.Construct(args, newTarget);
        if (!thisValue.IsUninitialized)
            throw JsException.ReferenceError("Super constructor may only be called once");
        InitializeInstance(result, current);
        return new JsValue(result);
    }

    /// <summary>The <c>super.x</c> base: the home object's prototype.</summary>
    public static JsValue SuperBase(JsObject home)
    {
        var p = home?.GetPrototypeOf();
        return p is null ? JsValue.Null : new JsValue(p);
    }

    public static JsValue SuperGet(JsObject home, JsValue thisValue, object key)
    {
        var p = home.GetPrototypeOf();
        if (p is null)
            throw JsException.TypeError($"Cannot read properties of null (reading '{JsFunction.NameFor(key)}')");
        return p.Get(key, thisValue);
    }

    public static void SuperSet(JsObject home, JsValue thisValue, object key, JsValue value, bool strict)
    {
        var p = home.GetPrototypeOf();
        if (p is null)
            throw JsException.TypeError($"Cannot set properties of null (setting '{JsFunction.NameFor(key)}')");
        if (!p.Set(key, value, thisValue) && strict)
            throw JsException.TypeError($"Cannot assign to read only property '{JsFunction.NameFor(key)}' of object");
    }

    /// <summary>A derived constructor's result (§10.2.2 [[Construct]] step 10–12).</summary>
    public static JsValue DerivedReturn(JsValue result, JsValue thisValue)
    {
        if (result.IsObject)
            return result;
        if (!result.IsUndefined)
            throw JsException.TypeError("Derived constructors may only return object or undefined");
        return CheckThis(thisValue);
    }

    public static void ThrowSuperDelete(string message) => throw JsException.ReferenceError(message);

    /// <summary>Gives a new instance its class's private methods and fields (InitializeInstanceElements).</summary>
    public static void InitializeInstance(JsObject instance, ScriptFunction constructor)
    {
        var elements = constructor.Elements;
        if (elements is null)
            return;
        if (elements.PrivateMethods is { } methods)
        {
            foreach (var (name, value, kind) in methods)
            {
                if (instance.FindPrivate(name) >= 0)
                    throw JsException.TypeError("Cannot initialize private methods twice on the same object");
                instance.AddPrivate(name, value, kind);
            }
        }
        elements.FieldInitializer?.Call0(new JsValue(instance));
    }
}
