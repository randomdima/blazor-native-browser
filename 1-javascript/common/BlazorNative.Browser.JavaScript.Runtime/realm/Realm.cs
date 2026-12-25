namespace BlazorNative.Browser.JavaScript;

/// <summary>A global lexical binding (a script's top-level <c>let</c>, <c>const</c> or <c>class</c>), shared by every script of its realm.</summary>
public sealed class LexicalCell
{
    public JsValue Value = JsValue.Uninitialized;
    public bool IsConst;
}

/// <summary>
/// A realm (ECMA-262 §9.3): the intrinsics, the global object and the global lexical bindings. Compiled code is compiled
/// for one realm; the runtime's slow paths that need intrinsics without a function at hand use <see cref="Current"/>.
/// </summary>
public sealed partial class Realm
{
    [ThreadStatic] static Realm current;

    /// <summary>The realm whose code is running on this thread.</summary>
    public static Realm Current
    {
        get => current ?? throw new InvalidOperationException("no JavaScript realm is active on this thread");
        set => current = value;
    }

    public static Realm CurrentOrNull => current;

    public readonly JsObject ObjectPrototype;
    public readonly NativeFunction FunctionPrototype;
    public JsArray ArrayPrototype;
    public JsObject StringPrototype, NumberPrototype, BooleanPrototype, SymbolPrototype, DatePrototype;
    public JsObject IteratorPrototype, ArrayIteratorPrototype, StringIteratorPrototype;
    public JsObject MapPrototype, SetPrototype, WeakMapPrototype, WeakSetPrototype, MapIteratorPrototype, SetIteratorPrototype;
    public JsObject WeakRefPrototype, FinalizationRegistryPrototype;
    /// <summary>The Intl constructors' prototypes, by constructor name.</summary>
    public readonly Dictionary<string, JsObject> IntlPrototypes = [];
    public JsObject ErrorPrototype;
    public readonly JsObject[] ErrorPrototypes = new JsObject[8];
    public readonly JsFunction[] ErrorConstructors = new JsFunction[8];
    public JsFunction ObjectConstructor, FunctionConstructor, ArrayConstructor, StringConstructor, NumberConstructor, BooleanConstructor, SymbolConstructor;
    /// <summary>%RegExp%, which String.prototype.match, matchAll and search create a regular expression with.</summary>
    public JsFunction RegExpConstructor;
    /// <summary>%RegExp.prototype%, %RegExpStringIteratorPrototype% and what the RegExp built-ins' fast paths check.</summary>
    public RegExpIntrinsics RegExp;
    public JsFunction ArrayProtoValues;
    /// <summary>%ArrayIteratorPrototype%.next as installed: a <c>for-of</c> over an array walks it directly while it is.</summary>
    public JsFunction ArrayIteratorNext;
    public JsObject BigIntPrototype;
    public JsObject ArrayBufferPrototype, SharedArrayBufferPrototype, DataViewPrototype;
    public JsFunction ArrayBufferConstructor;
    /// <summary>%TypedArray% and %TypedArray.prototype%.</summary>
    public JsObject TypedArrayConstructor, TypedArrayPrototype;
    /// <summary>Each element type's constructor and prototype, indexed by <see cref="TypedArrayKind"/>.</summary>
    public readonly JsFunction[] TypedArrayConstructors = new JsFunction[12];
    public readonly JsObject[] TypedArrayPrototypes = new JsObject[12];
    public JsObject PromisePrototype, AsyncIteratorPrototype, AsyncFromSyncIteratorPrototype;
    /// <summary>%GeneratorFunction.prototype% and its <c>prototype</c> (%GeneratorPrototype%); the async and async
    /// generator kinds likewise.</summary>
    public JsObject GeneratorFunctionPrototype, GeneratorPrototype, AsyncFunctionPrototype, AsyncGeneratorFunctionPrototype, AsyncGeneratorPrototype;
    public JsFunction PromiseConstructor;
    /// <summary>Where this realm's promise jobs go; realms of one agent share one.</summary>
    public IJobQueue Jobs = new MicrotaskQueue();
    /// <summary>
    /// Queues a job to run on this realm's agent thread, from any thread: FinalizationRegistry cleanups (called on the
    /// finalizer thread) and <c>Atomics.waitAsync</c> timeouts. The default hands it to the realm's
    /// <see cref="MicrotaskQueue"/>, which runs it at its next turn; a host with an event loop sets one that also wakes it.
    /// </summary>
    public Action<Realm, Action> HostEnqueueTask = static (realm, job) => (realm.Jobs as MicrotaskQueue)?.EnqueueFromAnyThread(realm, job);
    /// <summary>HostLoadImportedModule's host side; null: imports fail with a TypeError.</summary>
    public IModuleLoader ModuleLoader;
    /// <summary>The module map: one record per URL and type (§16.2.1.10).</summary>
    public readonly Dictionary<(string Url, ModuleType Type), ModuleRecord> Modules = [];
    /// <summary>ParseModule: compiles a module's source into its record; set by the compiler's host.</summary>
    public Func<Realm, string, string, ModuleRecord> ModuleCompiler;
    /// <summary>HostPromiseRejectionTracker (§27.2.1.9); null when the host does not track rejections.</summary>
    public Action<JsObject, PromiseRejectionOperation> PromiseRejectionTracker;
    /// <summary>%ThrowTypeError%: the accessor of strict arguments' <c>callee</c>.</summary>
    public NativeFunction ThrowTypeError;
    public readonly JsObject GlobalObject;
    public readonly Dictionary<string, LexicalCell> Lexicals = new(StringComparer.Ordinal);
    /// <summary>The names scripts declared with <c>var</c> or <c>function</c> (VarNames of the global environment).</summary>
    public readonly HashSet<string> VarNames = new(StringComparer.Ordinal);
    /// <summary>Bumped when a global lexical binding is made: cached global object entries may now be shadowed.</summary>
    public int LexicalVersion;
    /// <summary>Compiles source for <c>$262.evalScript</c> and the like; set by the compiler's host.</summary>
    public Func<Realm, string, JsValue> ScriptEvaluator;
    /// <summary>Evaluates eval code (the source, whether the caller is strict, the base URL its <c>import()</c> resolves
    /// against, and for a direct eval its caller's scope); set by the compiler's host.</summary>
    public Func<Realm, string, bool, string, EvalScope, JsValue> EvalEvaluator;
    /// <summary>%eval%: a call to it by the name <c>eval</c> is a direct eval.</summary>
    public JsFunction EvalFunction;
    /// <summary>Compiles <c>new Function(params, body)</c> and its generator and async kinds (the keyword prefix:
    /// <c>function</c>, <c>function*</c>, <c>async function</c>, <c>async function*</c>); set by the compiler's host.</summary>
    public Func<Realm, string, string[], string, JsFunction> DynamicFunction;

    /// <summary>Nonzero once <see cref="RequestInterrupt"/> was called; compiled code reads it when
    /// <see cref="Op.InterruptsPending"/> says some realm has a request.</summary>
    public int InterruptRequested;

    /// <summary>Stops this realm's running script from any thread (<c>Worker.terminate()</c>, a hung page script): it
    /// throws <see cref="ScriptTerminatedException"/> at its next loop back edge, which no JavaScript
    /// <c>catch</c> stops, until <see cref="ClearInterrupt"/>; so does an <c>Atomics.wait</c> it is blocked in. Other
    /// native built-ins in a long loop of their own finish it first.</summary>
    /// <remarks>Until it is cleared every realm's checks take their slow call, so a host clears a terminated agent's
    /// request once its script has stopped.</remarks>
    public void RequestInterrupt()
    {
        if (Interlocked.Exchange(ref InterruptRequested, 1) != 0)
            return;
        Interlocked.Increment(ref Op.InterruptsPending);
        AtomicsBuiltins.WakeInterrupted();
    }

    /// <summary>Drops the <c>Atomics.waitAsync</c> promises still waiting, whose page or worker has gone.</summary>
    public void ForgetWaits() => AtomicsBuiltins.Forget(this);

    public void ClearInterrupt()
    {
        if (Interlocked.Exchange(ref InterruptRequested, 0) == 1)
            Interlocked.Decrement(ref Op.InterruptsPending);
    }

    /// <summary>The lowest stack address compiled code may reach without the runtime's stack check (Op.CheckStack).</summary>
    public nuint StackLimit;

    /// <summary>Set by compiled code around a <c>throw new</c>'s construction: the Error constructor that runs then leaves
    /// its stack to the exception about to throw it instead of walking the stack (ErrorStacks).</summary>
    public bool NextErrorThrown;

    /// <summary><c>Math.random</c>'s generator.</summary>
    public Random Random = new();

    public readonly Shape EmptyObjectShape;
    /// <summary>The shape a function's own <c>prototype</c> object starts with (it gets <c>constructor</c>, often more).</summary>
    public readonly Shape EmptyFunctionPrototypeShape;
    public readonly Shape ArrayShape;
    /// <summary>The shapes unmapped arguments objects reach, by argument count, once one has (<see cref="Op.CreateArguments"/>).</summary>
    internal readonly Shape[] ArgumentsShapes = new Shape[LearntArgumentsShapes];
    internal const int LearntArgumentsShapes = 8;

    public Realm()
    {
        ObjectPrototype = new RealmObjectPrototype(Shape.Root(null, 0));
        FunctionPrototype = new NativeFunction(this, "", 0, static (_, _) => JsValue.Undefined, proto: ObjectPrototype);
        GlobalObject = new JsObject(Shape.NewDictionary(ObjectPrototype, 0));
        EmptyObjectShape = Shape.Root(ObjectPrototype, 4);
        EmptyFunctionPrototypeShape = Shape.Root(ObjectPrototype, 2);
        var previous = current;
        current = this;
        try
        {
            Builtins.Install(this);
            ArrayShape = Shape.Root(ArrayPrototype, 0);
        }
        finally
        {
            current = previous;
        }
    }

    // ---- making objects

    public JsObject NewObject() => new Preset4(EmptyObjectShape);

    public JsArray NewArray(int capacity = 0) => new(ArrayShape, capacity);

    public JsArray NewArray(JsValue[] items) => new(ArrayShape, items);

    public JsArray NewArray(IEnumerable<JsValue> items) => new(ArrayShape, items.ToArray());

    public ErrorObject NewError(ErrorKind kind, string message)
    {
        var error = new ErrorObject(Shape.Root(ErrorPrototypes[(int)kind], 0));
        if (message is not null)
            error.AddProperty("message", new JsValue(message), PropertyFlags.Hidden);
        return error;
    }

    /// <summary>ToObject of a primitive.</summary>
    public JsObject Wrap(JsValue v) => new PrimitiveObject(Shape.Root(PrototypeOfPrimitive(v), 0), v);

    public JsObject PrototypeOfPrimitive(JsValue v) => v.O switch
    {
        null => NumberPrototype,
        string => StringPrototype,
        JsSymbol => SymbolPrototype,
        JsBigInt => BigIntPrototype,
        _ when v.IsBoolean => BooleanPrototype,
        _ => throw JsException.TypeError($"Cannot convert {Conversions.ToDisplayString(v)} to object"),
    };

    // ---- defining built-ins

    public NativeFunction Function(string name, int length, NativeCall call) => new(this, name, length, call);

    public NativeFunction Method(JsObject target, object key, int length, NativeCall call)
    {
        var f = new NativeFunction(this, JsFunction.NameFor(key), length, call);
        target.AddProperty(key, new JsValue(f), PropertyFlags.Hidden);
        return f;
    }

    public void Getter(JsObject target, object key, NativeCall get, NativeCall set = null, PropertyFlags flags = PropertyFlags.Configurable)
    {
        var g = new NativeFunction(this, JsFunction.NameFor(key, "get"), 0, get);
        var s = set is null ? null : new NativeFunction(this, JsFunction.NameFor(key, "set"), 1, set);
        target.AddProperty(key, new JsValue(new Accessor(g, s)), flags | PropertyFlags.Accessor);
    }

    /// <summary>A constructor with its prototype object linked both ways, installed on the global object.</summary>
    public NativeFunction Constructor(string name, int length, JsObject prototype, NativeCall call, NativeConstruct construct, JsObject proto = null)
    {
        var c = new NativeFunction(this, name, length, call, construct, proto);
        c.AddProperty("prototype", new JsValue(prototype), PropertyFlags.None);
        prototype.AddProperty("constructor", new JsValue(c), PropertyFlags.Hidden);
        GlobalObject.AddProperty(name, new JsValue(c), PropertyFlags.Hidden);
        return c;
    }

    public static JsValue Arg(ReadOnlySpan<JsValue> args, int i) => i < args.Length ? args[i] : JsValue.Undefined;
}

/// <summary>A realm's %Object.prototype%: what tells an object's realm by the end of its prototype chain
/// (<see cref="PropertySite.Caches"/>) from a chain ending in an object made with a null prototype.</summary>
sealed class RealmObjectPrototype(Shape shape) : JsObject(shape);
