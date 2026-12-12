using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

public enum FunctionKind : byte
{
    /// <summary>A <c>function</c> declaration or expression: callable and a constructor.</summary>
    Normal,
    Arrow,
    /// <summary>A method of an object literal or a class: has a home object, is not a constructor.</summary>
    Method,
    Getter,
    Setter,
    /// <summary>A class without <c>extends</c>: a constructor that cannot be called.</summary>
    BaseConstructor,
    /// <summary>A class with <c>extends</c>: <c>this</c> is bound by <c>super()</c>.</summary>
    DerivedConstructor,
    /// <summary>A class's field initializers and static blocks, run with <c>this</c> the instance or the class.</summary>
    Initializer,
    /// <summary>A script's top level.</summary>
    Script,
}

// The compiled forms of a function (Browser-Plan §4.1): one DynamicMethod per function, with its parameters as IL
// arguments when it has at most six and does not use `arguments`, else all arguments in an array.
public delegate JsValue Code0(ScriptFunction f, JsValue thisValue, JsObject newTarget);
public delegate JsValue Code1(ScriptFunction f, JsValue thisValue, JsObject newTarget, JsValue a0);
public delegate JsValue Code2(ScriptFunction f, JsValue thisValue, JsObject newTarget, JsValue a0, JsValue a1);
public delegate JsValue Code3(ScriptFunction f, JsValue thisValue, JsObject newTarget, JsValue a0, JsValue a1, JsValue a2);
public delegate JsValue Code4(ScriptFunction f, JsValue thisValue, JsObject newTarget, JsValue a0, JsValue a1, JsValue a2, JsValue a3);
public delegate JsValue Code5(ScriptFunction f, JsValue thisValue, JsObject newTarget, JsValue a0, JsValue a1, JsValue a2, JsValue a3, JsValue a4);
public delegate JsValue Code6(ScriptFunction f, JsValue thisValue, JsObject newTarget, JsValue a0, JsValue a1, JsValue a2, JsValue a3, JsValue a4, JsValue a5);
public delegate JsValue CodeArray(ScriptFunction f, JsValue thisValue, JsObject newTarget, JsValue[] args);

/// <summary>
/// What the compiler knows of one function, shared by every closure over it. The code is compiled at the first call
/// (<see cref="Compile"/>); until then <see cref="Delegate"/> is null.
/// </summary>
public sealed class FunctionCode
{
    public const int MaxRegisterParameters = 6;
    /// <summary>The signature's value for a function taking its arguments as an array (<see cref="CodeArray"/>).</summary>
    public const int ArraySignature = -1;

    public string Name;
    public FunctionKind Kind;
    public bool Strict;
    /// <summary>The <c>length</c> property: parameters before the first with a default.</summary>
    public int Length;
    /// <summary>How many arguments the compiled method takes as IL arguments, or <see cref="ArraySignature"/>.</summary>
    public int Signature;
    public Delegate Delegate;
    /// <summary>Compiles the function on its first call; set by the compiler.</summary>
    public Func<FunctionCode, Delegate> Compiler;
    /// <summary>The compiler's state for a function not yet compiled; dropped once compiled.</summary>
    public object Pending;
    /// <summary>The objects the compiled method refers to: inline caches, strings, nested functions' code.</summary>
    public object[] Constants;
    /// <summary>The source text, for <c>Function.prototype.toString</c>.</summary>
    public string Source;
    public int SourceStart, SourceEnd;

    public bool IsConstructorKind => Kind is FunctionKind.Normal or FunctionKind.BaseConstructor or FunctionKind.DerivedConstructor;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Delegate Compile()
    {
        lock (this)
        {
            if (Delegate is null)
            {
                Delegate = Compiler(this);
                Pending = null;
            }
            return Delegate;
        }
    }

    public string SourceText => Source is null ? $"function {Name}() {{ [native code] }}" : Source.Substring(SourceStart, SourceEnd - SourceStart);
}

/// <summary>The fields, private methods and static blocks a class adds to its instances, run by its constructor.</summary>
public sealed class ClassElements
{
    /// <summary>Runs the instance field initializers in order, <c>this</c> the instance; null when there are none.</summary>
    public ScriptFunction FieldInitializer;
    /// <summary>The instance fields' keys (property keys or <see cref="PrivateName"/>s), evaluated with the class.</summary>
    public object[] FieldKeys;
    /// <summary>Private methods and accessors every instance gets before its fields.</summary>
    public List<(PrivateName Name, JsValue Value, JsObject.PrivateKind Kind)> PrivateMethods;
}

/// <summary>A closure over compiled code: the code, the environment it was made in, and what the function kind needs.</summary>
public sealed class ScriptFunction : JsFunction
{
    public readonly FunctionCode Code;
    /// <summary>The environment the function was made in: a chain of slot arrays, each's slot 0 its parent.</summary>
    public readonly JsValue[] Env;
    /// <summary>The object whose prototype <c>super.x</c> searches: a method's object or class prototype.</summary>
    public JsObject HomeObject;
    /// <summary>For an arrow function, the non-arrow function it was made in (its <c>super()</c> target and home object).</summary>
    public ScriptFunction Outer;
    /// <summary>For a class constructor, what it adds to instances.</summary>
    public ClassElements Elements;
    /// <summary>Inline slots given to objects this function constructs as <c>new.target</c>, learned from earlier ones.</summary>
    public int InstanceCapacity = 4;
    Shape prototypeShape;
    int prototypeSlot;

    public ScriptFunction(Shape shape, Realm realm, FunctionCode code, JsValue[] env) : base(shape, realm)
    {
        Code = code;
        Env = env;
    }

    public override bool IsConstructor => Code.IsConstructorKind;

    // ---- calls

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Delegate Compiled() => Code.Delegate ?? Code.Compile();

    public override JsValue Call0(JsValue t)
    {
        var d = Compiled();
        return Code.Signature == 0 ? Unsafe.As<Code0>(d)(this, t, null) : Invoke(t, null, default);
    }

    public override JsValue Call1(JsValue t, JsValue a0)
    {
        var d = Compiled();
        return Code.Signature == 1 ? Unsafe.As<Code1>(d)(this, t, null, a0) : Invoke(t, null, [a0]);
    }

    public override JsValue Call2(JsValue t, JsValue a0, JsValue a1)
    {
        var d = Compiled();
        return Code.Signature == 2 ? Unsafe.As<Code2>(d)(this, t, null, a0, a1) : Invoke(t, null, [a0, a1]);
    }

    public override JsValue Call3(JsValue t, JsValue a0, JsValue a1, JsValue a2)
    {
        var d = Compiled();
        return Code.Signature == 3 ? Unsafe.As<Code3>(d)(this, t, null, a0, a1, a2) : Invoke(t, null, [a0, a1, a2]);
    }

    public override JsValue Call(JsValue thisValue, ReadOnlySpan<JsValue> args) => Invoke(thisValue, null, args);

    /// <summary>Calls the compiled method whatever its signature: missing arguments are undefined, extra ones dropped
    /// unless it takes them as an array.</summary>
    public JsValue Invoke(JsValue t, JsObject newTarget, ReadOnlySpan<JsValue> args)
    {
        var d = Compiled();
        switch (Code.Signature)
        {
            case 0: return Unsafe.As<Code0>(d)(this, t, newTarget);
            case 1: return Unsafe.As<Code1>(d)(this, t, newTarget, Arg(args, 0));
            case 2: return Unsafe.As<Code2>(d)(this, t, newTarget, Arg(args, 0), Arg(args, 1));
            case 3: return Unsafe.As<Code3>(d)(this, t, newTarget, Arg(args, 0), Arg(args, 1), Arg(args, 2));
            case 4: return Unsafe.As<Code4>(d)(this, t, newTarget, Arg(args, 0), Arg(args, 1), Arg(args, 2), Arg(args, 3));
            case 5: return Unsafe.As<Code5>(d)(this, t, newTarget, Arg(args, 0), Arg(args, 1), Arg(args, 2), Arg(args, 3), Arg(args, 4));
            case 6: return Unsafe.As<Code6>(d)(this, t, newTarget, Arg(args, 0), Arg(args, 1), Arg(args, 2), Arg(args, 3), Arg(args, 4), Arg(args, 5));
            default: return Unsafe.As<CodeArray>(d)(this, t, newTarget, args.ToArray());
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static JsValue Arg(ReadOnlySpan<JsValue> args, int i) => i < args.Length ? args[i] : JsValue.Undefined;

    // ---- [[Construct]]

    public override JsObject Construct(ReadOnlySpan<JsValue> args, JsObject newTarget)
    {
        if (!Code.IsConstructorKind)
            throw JsException.TypeError($"{Code.Name} is not a constructor");
        if (Code.Kind == FunctionKind.DerivedConstructor)
            return (JsObject)Invoke(JsValue.Uninitialized, newTarget, args).O;
        var target = newTarget as ScriptFunction;
        JsObject proto = target is not null ? target.InstancePrototype() : PrototypeFrom(newTarget, Realm);
        var instance = PresetObjects.Create(Shape.Root(proto, target?.InstanceCapacity ?? 4));
        var result = Invoke(new JsValue(instance), newTarget, args);
        if (target is not null && !instance.Shape.IsDictionary && instance.Shape.Count > target.InstanceCapacity && target.InstanceCapacity < 16)
            target.InstanceCapacity = PresetObjects.CapacityFor(instance.Shape.Count);
        return result.O as JsObject ?? instance;
    }

    /// <summary>GetPrototypeFromConstructor for this function as <c>new.target</c>, with the <c>prototype</c> slot cached.</summary>
    public JsObject InstancePrototype()
    {
        if (Shape == prototypeShape && SlotRef(prototypeSlot).O is JsObject cached)
            return cached;
        if (!Shape.IsDictionary && Shape.IndexOf("prototype") is int i and >= 0 && (Shape.FlagsAt(i) & PropertyFlags.Accessor) == 0)
        {
            prototypeShape = Shape;
            prototypeSlot = i;
        }
        return Get("prototype").O as JsObject ?? Realm.ObjectPrototype;
    }

    /// <summary>GetPrototypeFromConstructor with %Object.prototype% as the fallback.</summary>
    public static JsObject PrototypeFrom(JsObject newTarget, Realm fallbackRealm) =>
        newTarget.Get("prototype").O as JsObject ?? ((newTarget as JsFunction)?.Realm ?? fallbackRealm).ObjectPrototype;
}
