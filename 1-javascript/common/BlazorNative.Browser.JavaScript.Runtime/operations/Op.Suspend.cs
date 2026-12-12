namespace BlazorNative.Browser.JavaScript;

/// <summary>What the body methods of generators and async functions call: starting them, resuming, <c>yield*</c> and
/// <c>for await</c>.</summary>
public static partial class Op
{
    // ---- starting

    /// <summary>A generator function's call, its parameters bound: the generator, suspended at its start.</summary>
    public static JsValue StartGenerator(ScriptFunction f, JsValue[] env)
    {
        var proto = f.Get("prototype").O as JsObject ?? f.Realm.GeneratorPrototype;
        return new JsValue(new GeneratorObject(Shape.Root(proto, 0), f, GeneratorKind.Sync, env));
    }

    public static JsValue StartAsync(ScriptFunction f, JsValue[] env) =>
        f.Code.Body is AsyncBody body ? RuntimeAsyncFunctions.Start(f, env, body) : Generators.StartAsync(f, env);

    /// <summary>A runtime-async body's <c>await</c>: the awaiter it suspends on.</summary>
    public static JsAwaiter AwaitValue(JsValue value, AsyncRun run) => JsAwaiter.Start(value, run);

    public static JsValue[] AsyncEnvironment(AsyncRun run) => run.Env;

    public static JsValue StartAsyncGenerator(ScriptFunction f, JsValue[] env) => AsyncGenerators.Start(f, env);

    /// <summary>An async function whose parameters failed to bind: a promise rejected with the error.</summary>
    public static JsValue RejectedPromise(Exception e, Realm realm)
    {
        var reason = CatchValue(e, realm);
        var capability = Promises.NewPromiseCapability(realm);
        capability.Reject(reason);
        return new JsValue(capability.Promise);
    }

    // ---- resuming

    /// <summary>The value a resumed <c>yield</c> or <c>await</c> gives, or the thrown value thrown.</summary>
    public static JsValue ResumeValue(GeneratorObject g) =>
        g.Mode == GeneratorObject.ModeThrow ? throw new JsException(g.Sent) : g.Sent;

    /// <summary>Spill arrays at least as large as a body method's locals need.</summary>
    public static void EnsureSpill(GeneratorObject g, int refs, int values, int numbers, int ints)
    {
        if (refs > 0 && (g.SpillRefs?.Length ?? 0) < refs)
            g.SpillRefs = new object[refs];
        if (values > 0 && (g.SpillValues?.Length ?? 0) < values)
            g.SpillValues = new JsValue[values];
        if (numbers > 0 && (g.SpillNumbers?.Length ?? 0) < numbers)
            g.SpillNumbers = new double[numbers];
        if (ints > 0 && (g.SpillInts?.Length ?? 0) < ints)
            g.SpillInts = new long[ints];
    }

    // ---- yield* (ECMA-262 §15.5.5)

    /// <summary>A <c>yield*</c> in progress: the inner iterator, the completion received from the generator's caller,
    /// and the value of the step's outcome.</summary>
    public sealed class YieldStar
    {
        internal enum Phase { None, AfterInner, AfterReturnInner, AfterReturnValue, AfterClose, AfterYieldReturn }

        internal IteratorBuiltins.Record Iterator;
        internal bool Async;
        internal int ReceivedMode;
        internal JsValue Received = JsValue.Undefined;
        internal Phase Waiting;
        internal int PendingCode = -1;
        /// <summary>What a step yields, awaits, returns or ends with.</summary>
        public JsValue Value;
    }

    const int StarYield = 0, StarDone = 1, StarReturn = 2, StarAwait = 3;

    public static YieldStar YieldStarStart(JsValue iterable, Realm realm, bool async) => new()
    {
        Iterator = async ? AsyncIteratorOf(iterable, realm) : IteratorBuiltins.GetIterator(iterable),
        Async = async,
    };

    /// <summary>One step: 0 yield <see cref="YieldStar.Value"/> (the inner result itself in a sync generator), 1 the
    /// expression's value, 2 return it from the generator, 3 await it (async generators).</summary>
    public static int YieldStarStep(YieldStar st, GeneratorObject g)
    {
        if (st.PendingCode >= 0)
        {
            int code = st.PendingCode;
            st.PendingCode = -1;
            return code;
        }
        var it = st.Iterator;
        switch (st.ReceivedMode)
        {
            case GeneratorObject.ModeNext:
            {
                var inner = Operators.Call(it.NextMethod, it.Iterator, [st.Received]);
                return st.Async ? Wait(st, YieldStar.Phase.AfterInner, inner) : AfterInner(st, inner);
            }
            case GeneratorObject.ModeThrow:
            {
                var thrower = Operators.GetMethod(it.Iterator, "throw");
                if (thrower is not null)
                {
                    var inner = thrower.Call(it.Iterator, [st.Received]);
                    return st.Async ? Wait(st, YieldStar.Phase.AfterInner, inner) : AfterInner(st, inner);
                }
                if (st.Async)
                {
                    var ret = Operators.GetMethod(it.Iterator, "return");
                    if (ret is not null)
                        return Wait(st, YieldStar.Phase.AfterClose, ret.Call0(it.Iterator));
                }
                else
                    IteratorBuiltins.Close(it);
                throw JsException.TypeError("The iterator does not provide a 'throw' method");
            }
            default:
            {
                var ret = Operators.GetMethod(it.Iterator, "return");
                if (ret is null)
                {
                    if (st.Async)
                        return Wait(st, YieldStar.Phase.AfterReturnValue, st.Received);
                    st.Value = st.Received;
                    return StarReturn;
                }
                var inner = ret.Call(it.Iterator, [st.Received]);
                return st.Async ? Wait(st, YieldStar.Phase.AfterReturnInner, inner) : AfterReturnInner(st, inner);
            }
        }
    }

    static int Wait(YieldStar st, YieldStar.Phase phase, JsValue value)
    {
        st.Waiting = phase;
        st.Value = value;
        return StarAwait;
    }

    static int AfterInner(YieldStar st, JsValue inner)
    {
        if (inner.O is not JsObject result)
            throw JsException.TypeError($"Iterator result {Conversions.ToDisplayString(inner)} is not an object");
        if (Conversions.ToBoolean(result.Get("done")))
        {
            st.Value = result.Get("value");
            return StarDone;
        }
        st.Value = st.Async ? result.Get("value") : inner;
        return StarYield;
    }

    static int AfterReturnInner(YieldStar st, JsValue inner)
    {
        if (inner.O is not JsObject result)
            throw JsException.TypeError($"Iterator result {Conversions.ToDisplayString(inner)} is not an object");
        if (Conversions.ToBoolean(result.Get("done")))
        {
            st.Value = result.Get("value");
            return StarReturn;
        }
        st.Value = st.Async ? result.Get("value") : inner;
        return StarYield;
    }

    /// <summary>The generator resumed after a <c>yield*</c> yield: what it received. In an async generator a
    /// <c>return</c> first awaits its value (AsyncGeneratorYield's resumption).</summary>
    public static void YieldStarReceive(YieldStar st, GeneratorObject g)
    {
        if (st.Async && g.Mode == GeneratorObject.ModeReturn)
        {
            st.Waiting = YieldStar.Phase.AfterYieldReturn;
            st.Value = g.Sent;
            st.PendingCode = StarAwait;
            return;
        }
        st.ReceivedMode = g.Mode;
        st.Received = g.Sent;
    }

    /// <summary>The generator resumed after a <c>yield*</c> await: the step goes on with the settled value.</summary>
    public static void YieldStarAwaited(YieldStar st, GeneratorObject g)
    {
        var phase = st.Waiting;
        st.Waiting = YieldStar.Phase.None;
        bool rejected = g.Mode == GeneratorObject.ModeThrow;
        var v = g.Sent;
        if (phase == YieldStar.Phase.AfterYieldReturn)
        {
            st.ReceivedMode = rejected ? GeneratorObject.ModeThrow : GeneratorObject.ModeReturn;
            st.Received = v;
            return;
        }
        if (rejected)
            throw new JsException(v);
        switch (phase)
        {
            case YieldStar.Phase.AfterInner:
                st.PendingCode = AfterInner(st, v);
                break;
            case YieldStar.Phase.AfterReturnInner:
                st.PendingCode = AfterReturnInner(st, v);
                break;
            case YieldStar.Phase.AfterReturnValue:
                st.Value = v;
                st.PendingCode = StarReturn;
                break;
            case YieldStar.Phase.AfterClose:
                if (!v.IsObject)
                    throw JsException.TypeError($"Iterator result {Conversions.ToDisplayString(v)} is not an object");
                throw JsException.TypeError("The iterator does not provide a 'throw' method");
        }
    }

    // ---- for await (ECMA-262 §14.7.5.6–§14.7.5.7)

    /// <summary>GetIterator(obj, async): <c>@@asyncIterator</c>, or the sync iterator wrapped.</summary>
    public static IteratorBuiltins.Record GetAsyncIterator(JsValue v, Realm realm) => AsyncIteratorOf(v, realm);

    static IteratorBuiltins.Record AsyncIteratorOf(JsValue v, Realm realm)
    {
        var method = Operators.GetMethod(v, JsSymbol.AsyncIterator);
        if (method is null)
            return AsyncIteratorBuiltins.CreateAsyncFromSyncIterator(realm, IteratorBuiltins.GetIterator(v));
        var iterator = method.Call0(v);
        if (iterator.O is not JsObject o)
            throw JsException.TypeError("Result of the Symbol.asyncIterator method is not an object");
        return new IteratorBuiltins.Record { Iterator = o, NextMethod = o.Get("next") };
    }

    /// <summary><c>next()</c>'s result, to be awaited.</summary>
    public static JsValue AsyncIteratorNext(IteratorBuiltins.Record r) => Operators.Call(r.NextMethod, r.Iterator, default);

    /// <summary>The awaited result of <c>next()</c>: an object, done or not.</summary>
    public static bool AsyncIteratorDone(IteratorBuiltins.Record r, JsValue result)
    {
        if (result.O is not JsObject o)
            throw JsException.TypeError($"Iterator result {Conversions.ToDisplayString(result)} is not an object");
        if (!Conversions.ToBoolean(o.Get("done")))
            return false;
        r.Done = true;
        return true;
    }

    public static JsValue IteratorResultValue(JsValue result) => ((JsObject)result.O).Get("value");

    /// <summary>AsyncIteratorClose on leaving the loop normally: <c>return()</c>'s result to await, or a hole when
    /// there is no <c>return</c>.</summary>
    public static JsValue AsyncIteratorReturn(IteratorBuiltins.Record r)
    {
        var ret = Operators.GetMethod(r.Iterator, "return");
        return ret is null ? JsValue.Hole : ret.Call0(r.Iterator);
    }

    public static void AsyncIteratorReturnResult(JsValue awaited)
    {
        if (!awaited.IsObject)
            throw JsException.TypeError($"Iterator result {Conversions.ToDisplayString(awaited)} is not an object");
    }

    /// <summary>AsyncIteratorClose after a throw: <c>return()</c>'s result to await, or a hole when there is none or
    /// it failed (the loop's error wins).</summary>
    public static JsValue AsyncIteratorReturnAfterThrow(IteratorBuiltins.Record r)
    {
        try
        {
            var ret = Operators.GetMethod(r.Iterator, "return");
            return ret is null ? JsValue.Hole : ret.Call0(r.Iterator);
        }
        catch (JsException)
        {
            return JsValue.Hole;
        }
    }
}
