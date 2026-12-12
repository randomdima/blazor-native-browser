namespace BlazorNative.Browser.JavaScript;

/// <summary>Async generators (ECMA-262 §27.6.3): a queue of <c>next</c>/<c>throw</c>/<c>return</c> requests, each
/// with its promise, served one at a time by the body.</summary>
public static class AsyncGenerators
{
    internal enum State { SuspendedStart, SuspendedYield, Executing, AwaitingReturn, Completed }

    internal sealed class Request(int mode, JsValue value, PromiseCapability capability)
    {
        public readonly int Mode = mode;
        public readonly JsValue Value = value;
        public readonly PromiseCapability Capability = capability;
    }

    /// <summary>AsyncGenerator.prototype.next, throw and return: a promise of the request's result.</summary>
    public static JsValue Enqueue(Realm realm, JsValue thisValue, int mode, JsValue value)
    {
        var capability = Promises.NewPromiseCapability(realm);
        if (thisValue.O is not GeneratorObject { Kind: GeneratorKind.AsyncGenerator } g)
        {
            capability.Reject(new JsValue(realm.NewError(ErrorKind.TypeError, "not an async generator")));
            return new JsValue(capability.Promise);
        }
        var state = g.AsyncState;
        if (mode == GeneratorObject.ModeThrow && state == State.SuspendedStart)
            g.AsyncState = state = State.Completed;
        if (state == State.Completed && mode != GeneratorObject.ModeReturn)
        {
            if (mode == GeneratorObject.ModeThrow)
                capability.Reject(value);
            else
                capability.Resolve(IteratorBuiltins.Result(realm, JsValue.Undefined, true));
            return new JsValue(capability.Promise);
        }
        (g.Requests ??= new()).Enqueue(new Request(mode, value, capability));
        if (mode == GeneratorObject.ModeReturn && state is State.SuspendedStart or State.Completed)
        {
            g.AsyncState = State.AwaitingReturn;
            AwaitReturn(g);
        }
        else if (state is State.SuspendedStart or State.SuspendedYield)
            Resume(g, mode, value);
        return new JsValue(capability.Promise);
    }

    public static JsValue Start(ScriptFunction f, JsValue[] env)
    {
        var proto = f.Get("prototype").O as JsObject ?? f.Realm.AsyncGeneratorPrototype;
        return new JsValue(new GeneratorObject(Shape.Root(proto, 0), f, GeneratorKind.AsyncGenerator, env));
    }

    /// <summary>AsyncGeneratorResume, and the body's run until it yields with no request waiting, awaits, or ends.</summary>
    static void Resume(GeneratorObject g, int mode, JsValue value)
    {
        var realm = g.Function.Realm;
        while (true)
        {
            g.AsyncState = State.Executing;
            JsValue result;
            try
            {
                result = g.RunBody(mode, value);
            }
            catch (JsException e)
            {
                g.AsyncState = State.Completed;
                CompleteStep(g, GeneratorObject.ModeThrow, e.GetValue(realm), true);
                DrainQueue(g);
                return;
            }
            if (g.State == GeneratorObject.Completed)
            {
                g.AsyncState = State.Completed;
                CompleteStep(g, GeneratorObject.ModeNext, result, true);
                DrainQueue(g);
                return;
            }
            if (g.SuspendKind == GeneratorObject.SuspendAwait)
            {
                if (Generators.Await(g, result, Resume, out mode, out value))
                    return;
                continue;
            }
            // AsyncGeneratorYield: settle the request, then go on with the next one, or wait for one.
            CompleteStep(g, GeneratorObject.ModeNext, result, false);
            if (g.Requests.Count == 0)
            {
                g.AsyncState = State.SuspendedYield;
                return;
            }
            var next = g.Requests.Peek();
            mode = next.Mode;
            value = next.Value;
        }
    }

    /// <summary>AsyncGeneratorCompleteStep: settles the oldest request's promise.</summary>
    static void CompleteStep(GeneratorObject g, int mode, JsValue value, bool done)
    {
        var request = g.Requests.Dequeue();
        var realm = g.Function.Realm;
        if (mode == GeneratorObject.ModeThrow)
            request.Capability.Reject(value);
        else
            request.Capability.Resolve(IteratorBuiltins.Result(realm, value, done));
    }

    /// <summary>AsyncGeneratorAwaitReturn: a <c>return</c> request on a generator not suspended at a yield.</summary>
    static void AwaitReturn(GeneratorObject g)
    {
        var realm = g.Function.Realm;
        var request = g.Requests.Peek();
        PromiseObject promise;
        try
        {
            promise = Promises.PromiseResolve(realm, request.Value);
        }
        catch (JsException e)
        {
            g.AsyncState = State.Completed;
            CompleteStep(g, GeneratorObject.ModeThrow, e.GetValue(realm), true);
            DrainQueue(g);
            return;
        }
        Promises.PerformPromiseThen(promise,
            v =>
            {
                g.AsyncState = State.Completed;
                CompleteStep(g, GeneratorObject.ModeNext, v, true);
                DrainQueue(g);
            },
            e =>
            {
                g.AsyncState = State.Completed;
                CompleteStep(g, GeneratorObject.ModeThrow, e, true);
                DrainQueue(g);
            });
    }

    /// <summary>AsyncGeneratorDrainQueue: requests made of a completed generator.</summary>
    static void DrainQueue(GeneratorObject g)
    {
        while (g.Requests is { Count: > 0 })
        {
            var next = g.Requests.Peek();
            if (next.Mode == GeneratorObject.ModeReturn)
            {
                g.AsyncState = State.AwaitingReturn;
                AwaitReturn(g);
                return;
            }
            if (next.Mode == GeneratorObject.ModeThrow)
                CompleteStep(g, GeneratorObject.ModeThrow, next.Value, true);
            else
                CompleteStep(g, GeneratorObject.ModeNext, JsValue.Undefined, true);
        }
    }
}
