using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Making objects, functions and classes; private elements; exceptions and bindings.</summary>
public static partial class Op
{
    // ---- literals

    public static JsObject NewObject(AllocationSite site) => PresetObjects.Create(site.Root);

    /// <summary>A literal's <c>key: value</c> (CreateDataPropertyOrThrow on a fresh object), its transition cached at the site.</summary>
    public static void InitProperty(JsObject o, JsValue value, PropertySite site)
    {
        Shape s = o.Shape;
        if (s == site.AddFrom)
        {
            Shape next = site.AddTo;
            int slot = s.Count;
            o.EnsureSlot(slot, s.InlineCapacity);
            o.Shape = next;
            SlotOf(o, next, slot) = value;
            return;
        }
        o.CreateDataProperty(site.Key, value);
        Shape after = o.Shape;
        if (s.Kind == ShapeKind.Shared && after.Kind == ShapeKind.Shared && after.Count == s.Count + 1)
        {
            site.AddFrom = s;
            site.AddTo = after;
        }
    }

    public static void InitComputed(JsObject o, object key, JsValue value)
    {
        if (!o.CreateDataProperty(key, value))
            throw JsException.TypeError($"Cannot define property {JsFunction.NameFor(key)}");
    }

    /// <summary>A literal's or class's <c>get</c>/<c>set</c>, merged with the other half if it is already there.</summary>
    public static void DefineAccessor(JsObject o, object key, JsValue fn, bool getter, bool enumerable)
    {
        var f = (JsFunction)fn.O;
        var desc = new PropertyDescriptor
        {
            Enumerable = enumerable,
            Configurable = true,
            Present = PropertyDescriptor.Fields.Enumerable | PropertyDescriptor.Fields.Configurable | (getter ? PropertyDescriptor.Fields.Get : PropertyDescriptor.Fields.Set),
        };
        if (getter)
            desc.Get = f;
        else
            desc.Set = f;
        if (!o.DefineOwnProperty(key, desc))
            throw JsException.TypeError($"Cannot redefine property: {JsFunction.NameFor(key)}");
    }

    /// <summary>A class method: writable, configurable, not enumerable.</summary>
    public static void DefineMethod(JsObject o, object key, JsValue fn)
    {
        if (!o.DefineOwnProperty(key, PropertyDescriptor.Data(fn, PropertyFlags.Hidden)))
            throw JsException.TypeError($"Cannot redefine property: {JsFunction.NameFor(key)}");
    }

    /// <summary><c>__proto__: v</c> in a literal.</summary>
    public static void SetLiteralPrototype(JsObject o, JsValue v)
    {
        if (v.O is JsObject p)
            o.SetPrototypeOf(p);
        else if (v.IsNull)
            o.SetPrototypeOf(null);
    }

    public static JsValue NewArray(Realm realm, JsValue[] items) => new(realm.NewArray(items));

    public static JsValue GetTemplateObject(TemplateSite site, Realm realm)
    {
        if (site.Template is { } cached && cached.Shape.Proto == realm.ArrayPrototype)
            return cached;
        var raw = realm.NewArray(site.Raw.Select(s => new JsValue(s)).ToArray());
        var cooked = realm.NewArray(site.Cooked.Select(s => s is null ? JsValue.Undefined : new JsValue(s)).ToArray());
        SetIntegrityFrozen(raw);
        cooked.DefineOwnProperty("raw", PropertyDescriptor.Data(raw, PropertyFlags.None));
        SetIntegrityFrozen(cooked);
        site.Template = cooked;
        return cooked;
    }

    static void SetIntegrityFrozen(JsObject o)
    {
        o.PreventExtensions();
        foreach (var key in o.OwnPropertyKeys())
        {
            var d = new PropertyDescriptor { Present = PropertyDescriptor.Fields.Configurable | PropertyDescriptor.Fields.Writable };
            o.GetOwnProperty(key, out var current);
            if (current.IsAccessor)
                d.Present = PropertyDescriptor.Fields.Configurable;
            o.DefineOwnProperty(key, d);
        }
    }

    // ---- functions

    /// <summary>The shape of a new function of <paramref name="code"/>'s kind: its [[Prototype]] is %Function.prototype%
    /// or the generator or async kind's.</summary>
    static Shape FunctionShape(Realm realm, FunctionCode code) => Shape.Root(
        !code.IsGenerator && !code.IsAsync ? realm.FunctionPrototype
            : code.IsGenerator ? code.IsAsync ? realm.AsyncGeneratorFunctionPrototype : realm.GeneratorFunctionPrototype
            : realm.AsyncFunctionPrototype, 0);

    /// <summary>A generator's own <c>prototype</c>: the prototype of the generator objects it makes, with no <c>constructor</c>.</summary>
    static void AddGeneratorPrototype(ScriptFunction f, Realm realm)
    {
        if (!f.Code.IsGenerator)
            return;
        var proto = new JsObject(Shape.Root(f.Code.IsAsync ? realm.AsyncGeneratorPrototype : realm.GeneratorPrototype, 0));
        f.AddProperty("prototype", new JsValue(proto), PropertyFlags.Writable);
    }

    /// <summary>A <c>function</c> closure: <c>length</c>, <c>name</c> and its own <c>prototype</c> object.</summary>
    /// <summary>The heat at which a tier-0 function is compiled optimised: 32 calls, or as many loop iterations.</summary>
    /// <remarks>The environment variable <c>BNB_JS_TIER0_PROMOTE_AT</c> sets it: 1 promotes at the first call or back
    /// edge, which the gate's tier pass over test262 uses (<c>-t:Test262 -p:Test262PromoteAt=1</c>).</remarks>
    public static readonly int PromoteAt = int.TryParse(Environment.GetEnvironmentVariable("BNB_JS_TIER0_PROMOTE_AT"), out int p) && p > 0 ? p : 1024;

    /// <summary>A call's heat: <see cref="PromoteAt"/> / 32, so a function is compiled optimised at its 32nd call (the environment variable <c>BNB_JS_TIER0_CALLHEAT</c> sets it, for measuring).</summary>
    public static readonly int CallHeat = int.TryParse(Environment.GetEnvironmentVariable("BNB_JS_TIER0_CALLHEAT"), out int h) ? h : 32;

    /// <summary>A tier-0 method's entry (J22): counts the call, and promotes the function once hot.</summary>
    public static void Tier0Call(FunctionCode code)
    {
        if ((code.Heat += CallHeat) >= PromoteAt)
            code.Promoter?.Invoke(code);
    }

    /// <summary>A call's heat for a function with loops: <see cref="PromoteAt"/> / 2, so it is compiled optimised at its
    /// second call (the environment variable <c>BNB_JS_TIER0_LOOP_CALLHEAT</c> sets it, for measuring).</summary>
    /// <remarks>Its loops add their back edges; a function run once an iteration whose loops stop short of a promotion
    /// stayed at tier 0 for a benchmark's 20 iterations (regexp-octane's blocks, 10% slower: Jsfiddle-Plan JF7).</remarks>
    public static readonly int LoopCallHeat = int.TryParse(Environment.GetEnvironmentVariable("BNB_JS_TIER0_LOOP_CALLHEAT"), out int lh) ? lh : PromoteAt / 2;

    /// <summary><see cref="Tier0Call"/> for a function with loops.</summary>
    public static void Tier0LoopCall(FunctionCode code)
    {
        if ((code.Heat += LoopCallHeat) >= PromoteAt)
            code.Promoter?.Invoke(code);
    }

    /// <summary>A tier-0 method's loop back edge: the next call runs the optimised method once hot.</summary>
    public static void Tier0BackEdge(FunctionCode code)
    {
        if (++code.Heat >= PromoteAt)
            code.Promoter?.Invoke(code);
    }

    /// <summary>A tier-0 method's back edge of a loop it can leave for optimised code (J23's on-stack replacement):
    /// counts as <see cref="Tier0BackEdge"/>, and once hot returns the loop's entry into an optimised method of the
    /// function, which the caller enters with <see cref="FunctionCode.OsrState"/> set; null until there is one.</summary>
    public static Delegate Tier0LoopEdge(FunctionCode code, int loop)
    {
        if (++code.Heat < PromoteAt)
            return null;
        code.Promoter?.Invoke(code);
        return code.OsrEntries?[loop] ?? code.OnHotLoop?.Invoke(code, loop);
    }

    /// <summary>An on-stack replacement entry's prologue: the state its tier-0 frame handed over, taken once.</summary>
    public static object[] TakeOsrState(FunctionCode code)
    {
        var state = code.OsrState;
        code.OsrState = null;
        return state;
    }

    /// <summary>The hoisted function declarations of a scope whose bindings sit in one environment, made in a loop: a
    /// bundle's module function declares thousands, and one call in its IL instead of each one's keeps the method
    /// small enough to compile cheaply.</summary>
    public static void HoistFunctions(FunctionCode[] codes, string[] names, int[] slots, JsValue[] parentEnv, JsValue[] target, Realm realm)
    {
        for (int i = 0; i < codes.Length; i++)
            target[slots[i]] = MakeFunction(codes[i], parentEnv, realm, new JsValue(names[i]));
    }

    public static JsValue MakeFunction(FunctionCode code, JsValue[] env, Realm realm, JsValue name)
    {
        Shape root = FunctionShape(realm, code);
        if (root == code.ClosureRoot && !code.IsGenerator)
        {
            // The properties the slow path below adds, in its order, stored at once under the shapes it reached before.
            var fast = new ScriptFunction(code.ClosureShape, realm, code, env);
            JsValue[] slots;
            if (code.PrototypeShape is { } protoShape)
            {
                var prototype = new Preset2(protoShape);
                prototype.Inline(0) = new JsValue(fast);
                slots = code.Strict
                    ? [new JsValue((double)code.Length), name, new JsValue(prototype)]
                    : [new JsValue((double)code.Length), name, JsValue.Null, JsValue.Null, new JsValue(prototype)];
            }
            else
                slots = [new JsValue((double)code.Length), name];
            fast.Overflow = slots;
            return new JsValue(fast);
        }
        var f = new ScriptFunction(root, realm, code, env);
        f.InitLengthAndName(code.Length, name);
        if (code.IsGenerator)
            AddGeneratorPrototype(f, realm);
        else if (code.Kind == FunctionKind.Normal && !code.IsAsync)
        {
            if (!code.Strict)
            {
                // Sloppy functions' own legacy properties, as web engines define them (null: no caller is exposed),
                // instead of %Function.prototype%'s throwing accessors (Tech-Debt J9).
                f.AddProperty("arguments", JsValue.Null, PropertyFlags.None);
                f.AddProperty("caller", JsValue.Null, PropertyFlags.None);
            }
            var proto = new Preset2(realm.EmptyFunctionPrototypeShape);
            proto.AddProperty("constructor", new JsValue(f), PropertyFlags.Hidden);
            f.AddProperty("prototype", new JsValue(proto), PropertyFlags.Writable);
            if (proto.Shape.Kind == ShapeKind.Shared)
                LearnClosureShape(code, root, f, proto.Shape);
        }
        else if (!code.IsGenerator)
            LearnClosureShape(code, root, f, null);
        return new JsValue(f);
    }

    /// <summary>Keeps the shapes a closure reached by the slow path, when they are shared ones its later closures can take.</summary>
    static void LearnClosureShape(FunctionCode code, Shape root, ScriptFunction f, Shape prototypeShape)
    {
        int slots = prototypeShape is null ? 2 : code.Strict ? 3 : 5;
        if (f.Shape.Kind != ShapeKind.Shared || f.Shape.InlineCapacity != 0 || f.Shape.Count != slots
            || prototypeShape is not null && (prototypeShape.Count != 1 || prototypeShape.InlineCapacity < 1))
            return;
        (code.ClosureShape, code.PrototypeShape, code.ClosureRoot) = (f.Shape, prototypeShape, root);
    }

    /// <summary>An arrow function: it takes <c>this</c>, <c>super</c> and <c>new.target</c> from the function it is made in.</summary>
    public static JsValue MakeArrow(FunctionCode code, JsValue[] env, ScriptFunction current, JsValue name)
    {
        var realm = current.Realm;
        Shape root = FunctionShape(realm, code);
        bool learnt = root == code.ClosureRoot;
        var f = new ScriptFunction(learnt ? code.ClosureShape : root, realm, code, env);
        var outer = current.Code.Kind == FunctionKind.Arrow ? current.Outer : current;
        f.Outer = outer;
        f.HomeObject = outer?.HomeObject;
        if (learnt)
            f.Overflow = [new JsValue((double)code.Length), name];
        else
        {
            f.InitLengthAndName(code.Length, name);
            LearnClosureShape(code, root, f, null);
        }
        return new JsValue(f);
    }

    /// <summary>A method, getter or setter of a literal or class: <paramref name="home"/> is where <c>super</c> starts.</summary>
    public static JsValue MakeMethod(FunctionCode code, JsValue[] env, Realm realm, JsObject home, object key)
    {
        var f = new ScriptFunction(FunctionShape(realm, code), realm, code, env) { HomeObject = home };
        string prefix = code.Kind switch { FunctionKind.Getter => "get", FunctionKind.Setter => "set", _ => null };
        f.InitLengthAndName(code.Length, JsFunction.NameFor(key, prefix));
        AddGeneratorPrototype(f, realm);
        return new JsValue(f);
    }

    /// <summary>A class's field initializer or static block runner, sharing the class's elements for the field keys.</summary>
    public static JsValue MakeInitializer(FunctionCode code, JsValue[] env, Realm realm, JsObject home, ClassElements elements)
    {
        var f = new ScriptFunction(FunctionShape(realm, code), realm, code, env) { HomeObject = home, Elements = elements };
        return new JsValue(f);
    }

    /// <summary>The class's own elements object, made on first use.</summary>
    public static ClassElements Elements(ScriptFunction f) => f.Elements ??= new ClassElements();

    public static ClassElements ElementsWithKeys(object[] keys) => new() { FieldKeys = keys };

    /// <summary>The field key <paramref name="i"/> of the initializer running.</summary>
    public static object FieldKey(ScriptFunction initializer, int i) => initializer.Elements.FieldKeys[i];

    // ---- classes

    /// <summary>ClassDefinitionEvaluation's heritage: the prototype's parent and the constructor's.</summary>
    public static JsValue ClassProtoParent(JsValue superclass, Realm realm, out JsObject constructorParent)
    {
        if (superclass.IsNull)
        {
            constructorParent = realm.FunctionPrototype;
            return JsValue.Null;
        }
        if (!Operators.IsConstructor(superclass))
            throw JsException.TypeError($"Class extends value {Conversions.ToDisplayString(superclass)} is not a constructor or null");
        var sc = (JsObject)superclass.O;
        var protoParent = sc.Get("prototype");
        if (!protoParent.IsObject && !protoParent.IsNull)
            throw JsException.TypeError("Class extends value does not have valid prototype property");
        constructorParent = sc;
        return protoParent;
    }

    /// <summary>The class constructor <c>F</c> with its prototype object (its home object).</summary>
    public static JsValue MakeClass(FunctionCode code, JsValue[] env, Realm realm, JsValue protoParent, JsObject constructorParent, JsValue name, bool hasHeritage)
    {
        var proto = new JsObject(Shape.Root(hasHeritage ? protoParent.AsObject : realm.ObjectPrototype, 0));
        var f = new ScriptFunction(Shape.Root(constructorParent ?? realm.FunctionPrototype, 0), realm, code, env) { HomeObject = proto };
        f.InitLengthAndName(code.Length, name);
        f.AddProperty("prototype", new JsValue(proto), PropertyFlags.None);
        proto.AddProperty("constructor", new JsValue(f), PropertyFlags.Hidden);
        return new JsValue(f);
    }

    public static JsObject HomeOf(JsValue f) => ((ScriptFunction)f.O).HomeObject;

    public static void SetFieldKeys(JsValue f, object[] keys) => Elements((ScriptFunction)f.O).FieldKeys = keys;

    public static void SetFieldInitializer(JsValue f, JsValue initializer) => Elements((ScriptFunction)f.O).FieldInitializer = (ScriptFunction)initializer.O;

    /// <summary>An instance private method or accessor half, kept for InitializeInstance; a getter and setter of one name merge.</summary>
    public static void AddPrivateMethod(JsValue f, PrivateName name, JsValue fn, int kind)
    {
        var list = Elements((ScriptFunction)f.O).PrivateMethods ??= [];
        AddPrivateTo(list, name, fn, kind);
    }

    static void AddPrivateTo(List<(PrivateName, JsValue, JsObject.PrivateKind)> list, PrivateName name, JsValue fn, int kind)
    {
        if (kind == 0)
        {
            list.Add((name, fn, JsObject.PrivateKind.Method));
            return;
        }
        int i = list.FindIndex(e => e.Item1 == name);
        Accessor acc = i >= 0 ? (Accessor)list[i].Item2.O : new Accessor(null, null);
        if (kind == 1)
            acc.Get = (JsFunction)fn.O;
        else
            acc.Set = (JsFunction)fn.O;
        if (i < 0)
            list.Add((name, new JsValue(acc), JsObject.PrivateKind.Accessor));
    }

    /// <summary>A static private method or accessor half, added to the class itself.</summary>
    public static void AddStaticPrivateMethod(JsValue f, PrivateName name, JsValue fn, int kind)
    {
        var o = (JsObject)f.O;
        if (kind == 0)
        {
            o.AddPrivate(name, fn, JsObject.PrivateKind.Method);
            return;
        }
        int i = o.FindPrivate(name);
        if (i < 0)
        {
            o.AddPrivate(name, new JsValue(new Accessor(null, null)), JsObject.PrivateKind.Accessor);
            i = o.FindPrivate(name);
        }
        var acc = (Accessor)o.PrivateAt(i).Value.O;
        if (kind == 1)
            acc.Get = (JsFunction)fn.O;
        else
            acc.Set = (JsFunction)fn.O;
    }

    public static PrivateName NewPrivateName(string name) => new(name);

    public static void DefineField(JsValue target, object key, JsValue value)
    {
        var o = (JsObject)target.O;
        if (!o.CreateDataProperty(key, value))
            throw JsException.TypeError($"Cannot define property {JsFunction.NameFor(key)}");
    }

    public static void DefinePrivateField(JsValue target, PrivateName name, JsValue value)
    {
        var o = (JsObject)target.O;
        if (o.FindPrivate(name) >= 0)
            throw JsException.TypeError($"Cannot initialize {name.Name} twice on the same object");
        o.AddPrivate(name, value, JsObject.PrivateKind.Field);
    }

    public static JsValue GetPrivate(JsValue target, PrivateName name)
    {
        int i = target.O is JsObject o ? o.FindPrivate(name) : -1;
        if (i < 0)
            throw JsException.TypeError($"Cannot read private member {name.Name} from an object whose class did not declare it");
        ref var e = ref ((JsObject)target.O).PrivateAt(i);
        if (e.Kind != JsObject.PrivateKind.Accessor)
            return e.Value;
        var getter = ((Accessor)e.Value.O).Get ?? throw JsException.TypeError($"'{name.Name}' was defined without a getter");
        return getter.Call0(target);
    }

    public static void SetPrivate(JsValue target, PrivateName name, JsValue value)
    {
        int i = target.O is JsObject o ? o.FindPrivate(name) : -1;
        if (i < 0)
            throw JsException.TypeError($"Cannot write private member {name.Name} to an object whose class did not declare it");
        ref var e = ref ((JsObject)target.O).PrivateAt(i);
        switch (e.Kind)
        {
            case JsObject.PrivateKind.Field:
                e.Value = value;
                return;
            case JsObject.PrivateKind.Method:
                throw JsException.TypeError($"Private method '{name.Name}' is not writable");
            default:
                var setter = ((Accessor)e.Value.O).Set ?? throw JsException.TypeError($"'{name.Name}' was defined without a setter");
                setter.Call1(target, value);
                return;
        }
    }

    // ---- arguments, new.target

    /// <summary>An unmapped arguments object (CreateUnmappedArgumentsObject).</summary>
    /// <remarks>The shape its properties reach is learnt per argument count (up to <see cref="Realm.LearntArgumentsShapes"/>),
    /// and later objects take it with their slots at once, as closures do (<see cref="MakeFunction"/>).</remarks>
    public static JsValue CreateArguments(JsValue[] args, Realm realm)
    {
        int n = args.Length;
        var learnt = realm.ArgumentsShapes;
        if (n < learnt.Length && learnt[n] is { } shape)
        {
            var slots = new JsValue[n + 3];
            args.CopyTo(slots, 0);
            slots[n] = new JsValue((double)n);
            slots[n + 1] = new JsValue(realm.ArrayProtoValues);
            slots[n + 2] = new JsValue(new Accessor(realm.ThrowTypeError, realm.ThrowTypeError));
            return new JsValue(new ArgumentsObject(shape) { Overflow = slots });
        }
        var o = new ArgumentsObject(Shape.Root(realm.ObjectPrototype, 0));
        for (int i = 0; i < n; i++)
            o.AddProperty(Conversions.IndexToString((uint)i), args[i], PropertyFlags.Default);
        o.AddProperty("length", new JsValue((double)n), PropertyFlags.Hidden);
        o.AddProperty(JsSymbol.Iterator, new JsValue(realm.ArrayProtoValues), PropertyFlags.Hidden);
        o.AddProperty("callee", new JsValue(new Accessor(realm.ThrowTypeError, realm.ThrowTypeError)), PropertyFlags.Accessor);
        if (n < learnt.Length && o.Shape is { Kind: ShapeKind.Shared, InlineCapacity: 0 } reached && reached.Count == n + 3)
            learnt[n] = reached;
        return new JsValue(o);
    }

    /// <summary>A mapped arguments object (CreateMappedArgumentsObject): <paramref name="slots"/> gives each parameter
    /// index its environment slot (-1 for a name a later parameter repeats).</summary>
    public static JsValue CreateMappedArguments(JsValue[] args, Realm realm, JsValue[] env, int[] slots, ScriptFunction callee)
    {
        var map = new int[args.Length];
        for (int i = 0; i < map.Length; i++)
            map[i] = i < slots.Length ? slots[i] : -1;
        var o = new MappedArgumentsObject(Shape.Root(realm.ObjectPrototype, 0), env, map);
        for (int i = 0; i < args.Length; i++)
            o.AddProperty(Conversions.IndexToString((uint)i), args[i], PropertyFlags.Default);
        o.AddProperty("length", new JsValue((double)args.Length), PropertyFlags.Hidden);
        o.AddProperty(JsSymbol.Iterator, new JsValue(realm.ArrayProtoValues), PropertyFlags.Hidden);
        o.AddProperty("callee", new JsValue(callee), PropertyFlags.Hidden);
        return new JsValue(o);
    }

    public static JsValue NewTarget(JsObject newTarget) => newTarget is null ? JsValue.Undefined : new JsValue(newTarget);

    // ---- exceptions

    /// <summary>A <c>throw</c> statement's exception; <paramref name="position"/> is the statement's (its <c>new</c>
    /// expression's) source position, its error stack's first frame.</summary>
    public static Exception Throw(JsValue value, int position) => new JsException(value) { ThrowPosition = position };

    /// <summary>The JavaScript value of a caught exception; anything not from JavaScript propagates.</summary>
    public static JsValue CatchValue(Exception e, Realm realm)
    {
        // A `throw new` whose constructor threw before an Error constructor took the mark (ErrorStacks.ThrownNext).
        realm.NextErrorThrown = false;
        if (e is JsException js)
            return js.GetValue(realm);
        if (e is InsufficientExecutionStackException)
        {
            var error = realm.NewError(ErrorKind.RangeError, "Maximum call stack size exceeded");
            error.StackSource = e;
            return new JsValue(error);
        }
        ExceptionDispatchInfo.Capture(e).Throw();
        return default;
    }

    /// <summary>An exception entering <paramref name="code"/>'s <c>finally</c> block: the error's stack keeps the position
    /// the function was at.</summary>
    public static Exception EnterFinally(Exception e, FunctionCode code)
    {
        if (e is JsException js)
            (js.Finally ??= []).Add((code, code.Position));
        return e;
    }

    /// <summary><see cref="CatchValue"/> for a <c>catch</c> clause of <paramref name="code"/>: the error's stack keeps the
    /// position the function was at, as its catch block goes on calling.</summary>
    public static JsValue Catch(Exception e, Realm realm, FunctionCode code)
    {
        var value = CatchValue(e, realm);
        if (e is JsException { CatchCode: null } js)
        {
            js.CatchCode = code;
            js.CatchPosition = code.Position;
        }
        return value;
    }

    /// <summary>How many realms have an interrupt requested: compiled code's check at loop back edges is one read of
    /// this static (a fixed address, no register), its call to <see cref="Interrupted"/> only when it is not zero.</summary>
    public static int InterruptsPending;

    /// <summary>The slow side of compiled code's interrupt check: some realm has a request, perhaps this one.</summary>
    public static void Interrupted(Realm realm)
    {
        if (Volatile.Read(ref realm.InterruptRequested) != 0)
            throw new ScriptTerminatedException();
    }

    /// <summary>Rethrows an exception a lowered <c>finally</c> held.</summary>
    public static void Rethrow(Exception e) => ExceptionDispatchInfo.Capture(e).Throw();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowTdz(string name) => throw JsException.ReferenceError($"Cannot access '{name}' before initialization");

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowConstAssign(string name) => throw JsException.TypeError($"Assignment to constant variable '{name}'.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowUnresolvable(string name) => throw JsException.ReferenceError($"{name} is not defined");

    public static JsValue CheckTdz(JsValue v, string name)
    {
        if (v.IsUninitialized)
            ThrowTdz(name);
        return v;
    }
}
