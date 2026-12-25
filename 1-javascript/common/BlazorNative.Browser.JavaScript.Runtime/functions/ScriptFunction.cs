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
    /// <summary>A module's top level: its bindings are the module environment it is given.</summary>
    Module,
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
    /// <summary>The shape a closure of this code starts from and the shape its own properties (<c>length</c>, <c>name</c>
    /// and a sloppy function's legacy ones and <c>prototype</c>) give it, learned from the first closure made
    /// (<see cref="Op.MakeFunction"/>, <see cref="Op.MakeArrow"/>); with <see cref="PrototypeShape"/>, the
    /// <c>prototype</c> object's with its <c>constructor</c>.</summary>
    internal Shape ClosureRoot, ClosureShape, PrototypeShape;
    /// <summary>A generator, an async function or both: its calls bind the parameters and start <see cref="Body"/>.</summary>
    public bool IsGenerator, IsAsync;
    /// <summary>The <c>length</c> property: parameters before the first with a default.</summary>
    public int Length;
    /// <summary>How many arguments the compiled method takes as IL arguments, or <see cref="ArraySignature"/>.</summary>
    public int Signature;
    public Delegate Delegate;
    /// <summary>A tier-0 method's heat: calls count 32, loop back edges 1 (J22).</summary>
    public int Heat;
    /// <summary>Compiles a hot tier-0 function again, optimised, and replaces <see cref="Delegate"/>; null when the
    /// function is not at tier 0.</summary>
    public Action<FunctionCode> Promoter;
    /// <summary>A tier-0 function's loops' entries into optimised code, by the loop's index (on-stack replacement, J23):
    /// each a method of the function's signature that starts at the loop's head with the locals of <see cref="OsrState"/>.</summary>
    public Delegate[] OsrEntries;
    /// <summary>Called at a hot loop's back edge while it has no entry: asks for one, and returns it if already made.</summary>
    public Func<FunctionCode, int, Delegate> OnHotLoop;
    /// <summary>The tier-0 frame's locals, handed to the entry it calls next (<c>Op.TakeOsrState</c>).</summary>
    public object[] OsrState;
    /// <summary>Compiles the function on its first call; set by the compiler.</summary>
    public Func<FunctionCode, Delegate> Compiler;
    /// <summary>The compiler's state for a function not yet compiled; dropped once compiled.</summary>
    public object Pending;
    /// <summary>The objects the compiled method refers to: inline caches, strings, nested functions' code.</summary>
    public object[] Constants;
    /// <summary>A suspending function's body method (a <see cref="CodeBody"/>, or an <see cref="AsyncBody"/> for a
    /// runtime-async one) and its constants; made with <see cref="Delegate"/>.</summary>
    public Delegate Body;
    public object[] BodyConstants;
    /// <summary>The source text, for <c>Function.prototype.toString</c>.</summary>
    public ScriptSource Source;
    public int SourceStart, SourceEnd;
    /// <summary>The script's URL, as error stacks name it.</summary>
    public string SourceName;
    /// <summary>Where in <see cref="Source"/> the function's latest call (or <c>new</c>) is: compiled code stores it before
    /// each, and an error stack reads it as the frame's position (-1: none yet).</summary>
    /// <remarks>Per code, not per frame: frames of one function in a recursion all show the innermost's call, and a frame
    /// read after its error was thrown shows a later call if the function ran again meanwhile (ErrorStacks).</remarks>
    public int Position = -1;
    /// <summary>For a chunk of a long function's body (the compiler's split, Youtube-Plan YT2): that function's code. An
    /// error stack shows the chunk's frame, named as the function, in place of the function's own.</summary>
    public FunctionCode ChunkOf;

    /// <summary>The properties a constructor's body assigns on <c>this</c> (and a class's fields): its instances' preset size.</summary>
    public int ThisProperties;

    public bool IsConstructorKind => Kind is FunctionKind.Normal or FunctionKind.BaseConstructor or FunctionKind.DerivedConstructor && !IsGenerator && !IsAsync;

    /// <remarks>The compiler serializes compilations and sets <see cref="Delegate"/> itself.</remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public Delegate Compile() => Delegate ?? Compiler(this);

    public Delegate CompileBody()
    {
        Compile();
        return Body;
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

    public override JsValue Call4(JsValue t, JsValue a0, JsValue a1, JsValue a2, JsValue a3)
    {
        var d = Compiled();
        return Code.Signature == 4 ? Unsafe.As<Code4>(d)(this, t, null, a0, a1, a2, a3) : Invoke(t, null, [a0, a1, a2, a3]);
    }

    public override JsValue Call5(JsValue t, JsValue a0, JsValue a1, JsValue a2, JsValue a3, JsValue a4)
    {
        var d = Compiled();
        return Code.Signature == 5 ? Unsafe.As<Code5>(d)(this, t, null, a0, a1, a2, a3, a4) : Invoke(t, null, [a0, a1, a2, a3, a4]);
    }

    public override JsValue Call6(JsValue t, JsValue a0, JsValue a1, JsValue a2, JsValue a3, JsValue a4, JsValue a5)
    {
        var d = Compiled();
        return Code.Signature == 6 ? Unsafe.As<Code6>(d)(this, t, null, a0, a1, a2, a3, a4, a5) : Invoke(t, null, [a0, a1, a2, a3, a4, a5]);
    }

    public override JsValue Call(JsValue thisValue, ReadOnlySpan<JsValue> args) => Invoke(thisValue, null, args);

    /// <summary>A call whose argument array was made for it alone (compiled code's): a callee taking its arguments as an
    /// array takes this one, where <see cref="Invoke"/> copies a span it may not keep.</summary>
    public JsValue CallArray(JsValue t, JsValue[] args)
    {
        var d = Compiled();
        return Code.Signature == FunctionCode.ArraySignature ? Unsafe.As<CodeArray>(d)(this, t, null, args) : Invoke(t, null, args);
    }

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
        var instance = NewInstance(newTarget);
        var result = Invoke(new JsValue(instance), newTarget, args);
        return Finish(result, instance, newTarget);
    }

    /// <summary><c>new F(a0)</c> with F this function as <c>new.target</c>: no argument span.</summary>
    public JsObject Construct1(JsValue a0)
    {
        if (Code.Kind != FunctionKind.Normal && Code.Kind != FunctionKind.BaseConstructor || Code.Signature != 1)
            return Construct([a0], this);
        var instance = NewInstance(this);
        var result = Unsafe.As<Code1>(Compiled())(this, new JsValue(instance), this, a0);
        return Finish(result, instance, this);
    }

    /// <summary>OrdinaryCreateFromConstructor: a preset object sized as <paramref name="newTarget"/>'s instances grew.</summary>
    JsObject NewInstance(JsObject newTarget)
    {
        if (newTarget is ScriptFunction target)
        {
            if (!target.capacityHinted)
                target.HintCapacity();
            var proto = target.InstancePrototype();
            if (proto != target.instanceProto || target.instanceShape.InlineCapacity != target.InstanceCapacity)
            {
                target.instanceProto = proto;
                target.instanceShape = Shape.Root(proto, target.InstanceCapacity);
            }
            return PresetObjects.Create(target.instanceShape);
        }
        return PresetObjects.Create(Shape.Root(PrototypeFrom(newTarget, Realm), 4));
    }

    static JsObject Finish(JsValue result, JsObject instance, JsObject newTarget)
    {
        if (newTarget is ScriptFunction target && target.InstanceCapacity < 16 && instance.Shape.Count > target.InstanceCapacity && !instance.Shape.IsDictionary)
            target.InstanceCapacity = PresetObjects.CapacityFor(instance.Shape.Count);
        return result.ObjectOrNull ?? instance;
    }

    JsObject instanceProto;
    Shape instanceShape;
    bool capacityHinted;

    /// <summary>Sizes instances from the constructors' bodies, before the first is made: the class's own and, through
    /// <c>extends</c>, its parents' (each compiled now, as it is about to run).</summary>
    void HintCapacity()
    {
        capacityHinted = true;
        int properties = 0;
        for (var f = this; f is not null; f = f.GetPrototypeOf() as ScriptFunction)
        {
            if (f.Code.Delegate is null)
                f.Code.Compile();
            properties += f.Code.ThisProperties;
            if (f.Code.Kind != FunctionKind.DerivedConstructor)
                break;
        }
        if (properties > 0)
            InstanceCapacity = Math.Max(InstanceCapacity, PresetObjects.CapacityFor(properties));
    }

    /// <summary>GetPrototypeFromConstructor for this function as <c>new.target</c>, with the <c>prototype</c> slot cached.</summary>
    public JsObject InstancePrototype()
    {
        if (Shape == prototypeShape && SlotRef(prototypeSlot).ObjectOrNull is { } cached)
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
        newTarget.Get("prototype").O as JsObject ?? JsFunction.RealmOf(newTarget, fallbackRealm).ObjectPrototype;
}
