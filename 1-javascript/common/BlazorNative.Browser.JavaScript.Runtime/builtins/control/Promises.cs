namespace BlazorNative.Browser.JavaScript;

/// <summary>[[PromiseState]].</summary>
public enum PromiseState { Pending, Fulfilled, Rejected }

/// <summary>A promise (ECMA-262 §27.2.6): its state, its result once settled, and the reactions waiting while pending.</summary>
public sealed class PromiseObject : JsObject
{
    /// <summary>The realm the promise was made in: its jobs go to this realm's queue.</summary>
    public readonly Realm Realm;
    public PromiseState State { get; internal set; }
    /// <summary>The value or reason once settled.</summary>
    public JsValue Result { get; internal set; } = JsValue.Undefined;
    /// <summary>[[PromiseIsHandled]]: a reaction was ever added.</summary>
    public bool IsHandled { get; internal set; }
    /// <summary>[[PromiseFulfillReactions]] and [[PromiseRejectReactions]] as pairs, in the order added; null once settled.</summary>
    internal List<PromiseReaction> Reactions = [];

    public PromiseObject(Shape shape, Realm realm) : base(shape) => Realm = realm;
}

/// <summary>A pair of PromiseReaction records (§27.2.1.2): JavaScript handlers, or the runtime's own (as Await's are),
/// and the capability the handler's outcome settles, if any.</summary>
sealed class PromiseReaction
{
    public PromiseCapability Capability;
    public JsFunction OnFulfilled, OnRejected;
    public Action<JsValue> NativeFulfilled, NativeRejected;
    /// <summary>The realm native handlers run in.</summary>
    public Realm NativeRealm;
}

/// <summary>A PromiseCapability record (§27.2.1.1). One for %Promise% holds the promise's resolving state itself, so its
/// resolve and reject functions are made only when script can see them (<see cref="ResolveFunction"/>,
/// <see cref="RejectFunction"/>); that is unobservable, as nothing else can reach them.</summary>
public sealed class PromiseCapability
{
    public JsObject Promise { get; }
    readonly JsValue resolve, reject;
    readonly PromiseResolution own;

    internal PromiseCapability(JsObject promise, JsValue resolve, JsValue reject)
    {
        Promise = promise;
        this.resolve = resolve;
        this.reject = reject;
    }

    internal PromiseCapability(PromiseResolution own)
    {
        Promise = own.Promise;
        this.own = own;
    }

    public JsValue ResolveFunction => own is null ? resolve : own.ResolveFunction;
    public JsValue RejectFunction => own is null ? reject : own.RejectFunction;

    /// <summary>Calls [[Resolve]] with <paramref name="value"/>.</summary>
    public void Resolve(JsValue value)
    {
        if (own is null)
            Operators.Call(resolve, JsValue.Undefined, [value]);
        else
            own.Resolve(value);
    }

    /// <summary>Calls [[Reject]] with <paramref name="reason"/>.</summary>
    public void Reject(JsValue reason)
    {
        if (own is null)
            Operators.Call(reject, JsValue.Undefined, [reason]);
        else
            own.Reject(reason);
    }

    /// <summary>IfAbruptRejectPromise: rejects with what <paramref name="e"/> threw and returns the promise.</summary>
    internal JsValue RejectWith(Exception e, Realm realm)
    {
        Reject(Op.CatchValue(e, realm));
        return Promise;
    }
}

/// <summary>The state CreateResolvingFunctions' pair shares (§27.2.1.3): the promise and [[AlreadyResolved]].</summary>
sealed class PromiseResolution(PromiseObject promise, Realm realm)
{
    public readonly PromiseObject Promise = promise;
    bool alreadyResolved;
    JsFunction resolveFunction, rejectFunction;

    public JsFunction ResolveFunction => resolveFunction ??= new NativeFunction(realm, "", 1, (_, a) =>
    {
        Resolve(Builtins.Arg(a, 0));
        return JsValue.Undefined;
    });

    public JsFunction RejectFunction => rejectFunction ??= new NativeFunction(realm, "", 1, (_, a) =>
    {
        Reject(Builtins.Arg(a, 0));
        return JsValue.Undefined;
    });

    /// <summary>The promise resolve function (§27.2.1.3.2).</summary>
    public void Resolve(JsValue resolution)
    {
        if (alreadyResolved)
            return;
        alreadyResolved = true;
        if (resolution.O == Promise)
        {
            Promises.RejectPromise(Promise, realm.NewError(ErrorKind.TypeError, "Chaining cycle detected for promise"));
            return;
        }
        if (resolution.O is not JsObject thenable)
        {
            Promises.FulfillPromise(Promise, resolution);
            return;
        }
        JsValue then;
        try
        {
            then = thenable.Get("then");
        }
        catch (Exception e) when (Promises.IsJavaScript(e))
        {
            Promises.RejectPromise(Promise, Op.CatchValue(e, realm));
            return;
        }
        if (then.O is not JsFunction thenFunction || !thenFunction.IsCallable)
        {
            Promises.FulfillPromise(Promise, resolution);
            return;
        }
        var promise = Promise;
        var jobRealm = Promises.HandlerRealm(thenFunction, realm);
        realm.Jobs.Enqueue(jobRealm, () => Promises.ResolveThenableJob(promise, thenable, thenFunction, jobRealm));
    }

    /// <summary>The promise reject function (§27.2.1.3.1).</summary>
    public void Reject(JsValue reason)
    {
        if (alreadyResolved)
            return;
        alreadyResolved = true;
        Promises.RejectPromise(Promise, reason);
    }
}

/// <summary>The promise abstract operations (ECMA-262 §27.2.1–§27.2.2, §27.2.5.4.1), and the API compiled <c>async</c>
/// functions, <c>await</c> and async iteration call.</summary>
public static class Promises
{
    /// <summary>IsPromise.</summary>
    public static bool IsPromise(JsValue v) => v.O is PromiseObject;

    /// <summary>NewPromiseCapability(%Promise%) of <paramref name="realm"/>: a pending promise and its resolving state.</summary>
    public static PromiseCapability NewPromiseCapability(Realm realm)
    {
        var promise = new PromiseObject(Shape.Root(realm.PromisePrototype, 0), realm);
        return new PromiseCapability(new PromiseResolution(promise, realm));
    }

    /// <summary>NewPromiseCapability(C) (§27.2.1.5); <paramref name="realm"/> is the current realm, the executor's.</summary>
    public static PromiseCapability NewPromiseCapability(Realm realm, JsValue constructor)
    {
        // %Promise% itself: its executor and resolving functions cannot be observed, so none are made.
        if (constructor.O is JsFunction f && f == f.Realm.PromiseConstructor)
            return NewPromiseCapability(f.Realm);
        if (!Operators.IsConstructor(constructor))
            throw JsException.TypeError($"{Conversions.ToDisplayString(constructor)} is not a constructor");
        JsValue resolve = JsValue.Undefined, reject = JsValue.Undefined;
        var executor = new NativeFunction(realm, "", 2, (_, a) =>
        {
            if (!resolve.IsUndefined)
                throw JsException.TypeError("Promise executor has already been invoked with a resolve function");
            if (!reject.IsUndefined)
                throw JsException.TypeError("Promise executor has already been invoked with a reject function");
            resolve = Builtins.Arg(a, 0);
            reject = Builtins.Arg(a, 1);
            return JsValue.Undefined;
        });
        var promise = Operators.Construct(constructor, [executor]);
        if (!Operators.IsCallable(resolve))
            throw JsException.TypeError("Promise resolve function is not callable");
        if (!Operators.IsCallable(reject))
            throw JsException.TypeError("Promise reject function is not callable");
        return new PromiseCapability(promise, resolve, reject);
    }

    /// <summary>PromiseResolve(%Promise%, <paramref name="value"/>) (§27.2.4.7.1): the value itself when it is a promise
    /// whose <c>constructor</c> is %Promise%, else a new promise resolved with it.</summary>
    public static PromiseObject PromiseResolve(Realm realm, JsValue value) =>
        (PromiseObject)PromiseResolve(realm, realm.PromiseConstructor, value);

    /// <summary>PromiseResolve(C, x).</summary>
    public static JsObject PromiseResolve(Realm realm, JsObject constructor, JsValue value)
    {
        if (value.O is PromiseObject p && p.Get("constructor").O == constructor)
            return p;
        var capability = NewPromiseCapability(realm, constructor);
        capability.Resolve(value);
        return capability.Promise;
    }

    /// <summary>PerformPromiseThen(promise, onFulfilled, onRejected) with no result capability, as Await uses it: the
    /// handlers are the runtime's, run as jobs in the current realm, and never seen by script.</summary>
    public static void PerformPromiseThen(PromiseObject promise, Action<JsValue> onFulfilled, Action<JsValue> onRejected) =>
        AddReaction(promise, new PromiseReaction
        {
            NativeFulfilled = onFulfilled,
            NativeRejected = onRejected,
            NativeRealm = Realm.CurrentOrNull ?? promise.Realm,
        });

    /// <summary>PerformPromiseThen (§27.2.5.4.1): handlers that are not callable pass the value or reason through;
    /// returns the capability's promise, or undefined without one.</summary>
    public static JsValue PerformPromiseThen(PromiseObject promise, JsValue onFulfilled, JsValue onRejected, PromiseCapability resultCapability)
    {
        AddReaction(promise, new PromiseReaction
        {
            Capability = resultCapability,
            OnFulfilled = Operators.IsCallable(onFulfilled) ? (JsFunction)onFulfilled.O : null,
            OnRejected = Operators.IsCallable(onRejected) ? (JsFunction)onRejected.O : null,
        });
        return resultCapability is null ? JsValue.Undefined : resultCapability.Promise;
    }

    static void AddReaction(PromiseObject promise, PromiseReaction reaction)
    {
        switch (promise.State)
        {
            case PromiseState.Pending:
                promise.Reactions.Add(reaction);
                break;
            case PromiseState.Fulfilled:
                EnqueueReactionJob(promise, reaction, true, promise.Result);
                break;
            default:
                if (!promise.IsHandled)
                    promise.Realm.PromiseRejectionTracker?.Invoke(promise, PromiseRejectionOperation.Handle);
                EnqueueReactionJob(promise, reaction, false, promise.Result);
                break;
        }
        promise.IsHandled = true;
    }

    internal static void FulfillPromise(PromiseObject promise, JsValue value) => Settle(promise, PromiseState.Fulfilled, value);

    internal static void RejectPromise(PromiseObject promise, JsValue reason)
    {
        Settle(promise, PromiseState.Rejected, reason);
        if (!promise.IsHandled)
            promise.Realm.PromiseRejectionTracker?.Invoke(promise, PromiseRejectionOperation.Reject);
    }

    /// <summary>FulfillPromise and RejectPromise, then TriggerPromiseReactions (§27.2.1.4, §27.2.1.7, §27.2.1.8).</summary>
    static void Settle(PromiseObject promise, PromiseState state, JsValue result)
    {
        var reactions = promise.Reactions;
        promise.Result = result;
        promise.Reactions = null;
        promise.State = state;
        foreach (var reaction in reactions)
            EnqueueReactionJob(promise, reaction, state == PromiseState.Fulfilled, result);
    }

    /// <summary>NewPromiseReactionJob (§27.2.2.1) enqueued by HostEnqueuePromiseJob. A job with no handler runs in the
    /// promise's realm, where the spec leaves the realm null: nothing it does depends on the current realm.</summary>
    static void EnqueueReactionJob(PromiseObject promise, PromiseReaction reaction, bool fulfilled, JsValue argument)
    {
        if (reaction.NativeRealm is not null)
        {
            var native = fulfilled ? reaction.NativeFulfilled : reaction.NativeRejected;
            promise.Realm.Jobs.Enqueue(reaction.NativeRealm, () => native(argument));
            return;
        }
        var handler = fulfilled ? reaction.OnFulfilled : reaction.OnRejected;
        var capability = reaction.Capability;
        var realm = handler is null ? promise.Realm : HandlerRealm(handler, promise.Realm);
        promise.Realm.Jobs.Enqueue(realm, () =>
        {
            JsValue result = argument;
            bool normal = fulfilled;
            if (handler is not null)
            {
                try
                {
                    result = handler.Call1(JsValue.Undefined, argument);
                    normal = true;
                }
                catch (Exception e) when (IsJavaScript(e))
                {
                    result = Op.CatchValue(e, realm);
                    normal = false;
                }
            }
            if (capability is null)
                return;
            if (normal)
                capability.Resolve(result);
            else
                capability.Reject(result);
        });
    }

    /// <summary>NewPromiseResolveThenableJob's job (§27.2.2.2).</summary>
    internal static void ResolveThenableJob(PromiseObject promise, JsObject thenable, JsFunction then, Realm realm)
    {
        var resolution = new PromiseResolution(promise, realm);
        try
        {
            then.Call2(thenable, resolution.ResolveFunction, resolution.RejectFunction);
        }
        catch (Exception e) when (IsJavaScript(e))
        {
            resolution.Reject(Op.CatchValue(e, realm));
        }
    }

    /// <summary>GetFunctionRealm for a job's realm, <paramref name="fallback"/> when it throws (a revoked proxy).</summary>
    internal static Realm HandlerRealm(JsFunction handler, Realm fallback)
    {
        try
        {
            return Builtins.FunctionRealm(handler, fallback);
        }
        catch (JsException)
        {
            return fallback;
        }
    }

    /// <summary>Whether a caught exception is a JavaScript throw completion; anything else (a host timeout) propagates.</summary>
    internal static bool IsJavaScript(Exception e) => e is JsException or InsufficientExecutionStackException;
}
