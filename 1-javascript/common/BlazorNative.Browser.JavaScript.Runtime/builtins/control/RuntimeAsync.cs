using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript;

/// <summary>An async function's body as a runtime-async method (ECMA-335's async methods, .NET 11): the JIT keeps its
/// frame across each <c>await</c>, which suspends on an <see cref="JsAwaiter"/>.</summary>
public delegate Task<JsValue> AsyncBody(ScriptFunction f, JsValue thisValue, JsObject newTarget, AsyncRun run);

/// <summary>One call of a runtime-async body: the function scope's environment the calling method bound, the body's
/// task, and the promise it settles. The body settles it from the promise job that resumed it, in that job, as the
/// specification orders (never from a task continuation, which may run later or elsewhere).</summary>
public sealed class AsyncRun
{
    public readonly JsValue[] Env;
    internal Task<JsValue> Task;
    internal PromiseCapability Capability;
    internal Realm Realm;
    bool settled;

    internal AsyncRun(JsValue[] env) => Env = env;

    internal void SettleIfDone()
    {
        if (settled || Task is not { IsCompleted: true } task)
            return;
        settled = true;
        if (task.IsCompletedSuccessfully)
        {
            Capability.Resolve(task.Result);
            return;
        }
        var error = task.Exception?.InnerException;
        if (error is JsException js)
            Capability.Reject(js.GetValue(Realm));
        else if (error is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}

/// <summary>
/// What a JavaScript <c>await</c> suspends on in a runtime-async body (Await, ECMA-262 §27.7.5.3): the value made a
/// promise, its reactions registered when the body suspends. It is never complete when awaited, even on a settled
/// promise, so the body always resumes from a promise job, in the order test262 checks.
/// </summary>
public sealed class JsAwaiter : ICriticalNotifyCompletion
{
    readonly PromiseObject promise;
    readonly AsyncRun run;
    JsValue result;
    bool rejected;

    JsAwaiter(PromiseObject promise, AsyncRun run)
    {
        this.promise = promise;
        this.run = run;
    }

    /// <summary>PromiseResolve of the awaited value: a throw here is the <c>await</c>'s own, in the body.</summary>
    public static JsAwaiter Start(JsValue value, AsyncRun run) => new(Promises.PromiseResolve(run.Realm, value), run);

    public bool IsCompleted => false;

    public void OnCompleted(Action continuation) => UnsafeOnCompleted(continuation);

    public void UnsafeOnCompleted(Action continuation) => Promises.PerformPromiseThen(promise,
        v =>
        {
            result = v;
            continuation();
            run.SettleIfDone();
        },
        e =>
        {
            result = e;
            rejected = true;
            continuation();
            run.SettleIfDone();
        });

    public JsValue GetResult() => rejected ? throw new JsException(result) : result;
}

/// <summary>The driver of async functions whose bodies are runtime-async methods.</summary>
public static class RuntimeAsyncFunctions
{
    /// <summary>Runs the body to its first suspension: its promise, settled when the body returns or throws.</summary>
    public static JsValue Start(ScriptFunction f, JsValue[] env, AsyncBody body)
    {
        var realm = f.Realm;
        var run = new AsyncRun(env) { Realm = realm, Capability = Promises.NewPromiseCapability(realm) };
        try
        {
            run.Task = body(f, JsValue.Undefined, null, run);
        }
        catch (JsException e)
        {
            run.Capability.Reject(e.GetValue(realm));
            return new JsValue(run.Capability.Promise);
        }
        run.SettleIfDone();
        return new JsValue(run.Capability.Promise);
    }
}
