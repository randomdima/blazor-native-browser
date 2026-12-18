namespace BlazorNative.Browser.JavaScript;

/// <summary>A suspending function's body method: argument 3 is its frame (Browser-Plan §4.1, generators lowered to state
/// machines). It returns at each suspension with the value suspended on, and at its end with the function's result.</summary>
public delegate JsValue CodeBody(ScriptFunction f, JsValue thisValue, JsObject newTarget, GeneratorObject frame);

public enum GeneratorKind : byte { Sync, Async, AsyncGenerator }

/// <summary>
/// The frame of a running generator, async function or async generator: where its body method stopped
/// (<see cref="State"/>), what a resume sends in, and the IL locals saved across the suspension. A generator's frame is
/// the generator object script sees; an async function's is never seen.
/// </summary>
public sealed class GeneratorObject : JsObject
{
    public const int SuspendYield = 0, SuspendYieldRaw = 1, SuspendAwait = 2;
    public const int ModeNext = 0, ModeThrow = 1, ModeReturn = 2;
    /// <summary><see cref="State"/> of a body that returned.</summary>
    public const int Completed = -1;

    public readonly ScriptFunction Function;
    public readonly GeneratorKind Kind;
    /// <summary>The function scope's environment, bound by the calling method.</summary>
    public readonly JsValue[] Env;
    /// <summary>0 before the body first runs, the suspension point it stopped at, or <see cref="Completed"/>.</summary>
    public int State;
    /// <summary>Set while the body method branches back to <see cref="State"/>'s point.</summary>
    public bool Resuming;
    public int SuspendKind;
    /// <summary>How the body resumes (<see cref="ModeNext"/>, <see cref="ModeThrow"/>, <see cref="ModeReturn"/>) and with what.</summary>
    public int Mode;
    public JsValue Sent;
    public object[] SpillRefs;
    public JsValue[] SpillValues;
    public double[] SpillNumbers;
    public long[] SpillInts;
    internal bool Running, Done;
    /// <summary>The body method it started in: a promotion replaces the function's body, whose frame layout and
    /// suspension points a resume of this one need not match (Tech-Debt J35).</summary>
    CodeBody body;
    internal PromiseCapability Capability;
    internal Queue<AsyncGenerators.Request> Requests;
    internal AsyncGenerators.State AsyncState;

    public GeneratorObject(Shape shape, ScriptFunction function, GeneratorKind kind, JsValue[] env) : base(shape)
    {
        Function = function;
        Kind = kind;
        Env = env;
    }

    public override string BuiltinTag => "Object";

    /// <summary>Runs the body from where it stopped: returns what it suspended on or returned; throws what it threw.</summary>
    internal JsValue RunBody(int mode, JsValue value)
    {
        Mode = mode;
        Sent = value;
        Resuming = State > 0;
        var previous = Realm.CurrentOrNull;
        Realm.Current = Function.Realm;
        try
        {
            body ??= (CodeBody)(Function.Code.Body ?? Function.Code.CompileBody());
            return body(Function, JsValue.Undefined, null, this);
        }
        catch
        {
            State = Completed;
            throw;
        }
        finally
        {
            Realm.Current = previous;
            if (State == Completed)
                Release();
        }
    }

    void Release()
    {
        SpillRefs = null;
        SpillValues = null;
        SpillNumbers = null;
        SpillInts = null;
    }
}

/// <summary>GeneratorResume and the async function driver (ECMA-262 §27.5.3, §27.7.5).</summary>
public static class Generators
{
    /// <summary>A generator's <c>next</c>, <c>throw</c> or <c>return</c>.</summary>
    public static JsValue Resume(JsValue thisValue, int mode, JsValue value, string method)
    {
        if (thisValue.O is not GeneratorObject { Kind: GeneratorKind.Sync } g)
            throw JsException.TypeError($"{method} method called on incompatible receiver {Conversions.ToDisplayString(thisValue)}");
        var realm = g.Function.Realm;
        if (g.Running)
            throw JsException.TypeError("Generator is already running");
        if (g.State == 0 && mode != GeneratorObject.ModeNext || g.Done)
        {
            g.Done = true;
            g.State = GeneratorObject.Completed;
            return mode switch
            {
                GeneratorObject.ModeThrow => throw new JsException(value),
                GeneratorObject.ModeReturn => IteratorBuiltins.Result(realm, value, true),
                _ => IteratorBuiltins.Result(realm, JsValue.Undefined, true),
            };
        }
        g.Running = true;
        JsValue result;
        try
        {
            result = g.RunBody(mode, value);
        }
        catch
        {
            g.Done = true;
            throw;
        }
        finally
        {
            g.Running = false;
        }
        if (g.State == GeneratorObject.Completed)
        {
            g.Done = true;
            return IteratorBuiltins.Result(realm, result, true);
        }
        return g.SuspendKind == GeneratorObject.SuspendYieldRaw ? result : IteratorBuiltins.Result(realm, result, false);
    }

    /// <summary>Calls an async function's body: its promise, settled when the body returns or throws; each
    /// <c>await</c> resumes it from a promise job.</summary>
    public static JsValue StartAsync(ScriptFunction f, JsValue[] env)
    {
        var frame = new GeneratorObject(Shape.Root(f.Realm.ObjectPrototype, 0), f, GeneratorKind.Async, env)
        {
            Capability = Promises.NewPromiseCapability(f.Realm),
        };
        AsyncStep(frame, GeneratorObject.ModeNext, JsValue.Undefined);
        return new JsValue(frame.Capability.Promise);
    }

    static void AsyncStep(GeneratorObject frame, int mode, JsValue value)
    {
        var realm = frame.Function.Realm;
        while (true)
        {
            JsValue result;
            try
            {
                result = frame.RunBody(mode, value);
            }
            catch (JsException e)
            {
                frame.Capability.Reject(e.GetValue(realm));
                return;
            }
            if (frame.State == GeneratorObject.Completed)
            {
                frame.Capability.Resolve(result);
                return;
            }
            if (Await(frame, result, (f, m, v) => AsyncStep(f, m, v), out mode, out value))
                return;
        }
    }

    /// <summary>Await (§27.7.5.3): resumes <paramref name="frame"/> through <paramref name="resume"/> once the value
    /// settles; true when it will. False when making the promise threw: the frame resumes at once by a throw.</summary>
    internal static bool Await(GeneratorObject frame, JsValue value, Action<GeneratorObject, int, JsValue> resume, out int mode, out JsValue thrown)
    {
        var realm = frame.Function.Realm;
        PromiseObject promise;
        try
        {
            promise = Promises.PromiseResolve(realm, value);
        }
        catch (JsException e)
        {
            mode = GeneratorObject.ModeThrow;
            thrown = e.GetValue(realm);
            return false;
        }
        Promises.PerformPromiseThen(promise,
            v => resume(frame, GeneratorObject.ModeNext, v),
            e => resume(frame, GeneratorObject.ModeThrow, e));
        mode = 0;
        thrown = default;
        return true;
    }
}
