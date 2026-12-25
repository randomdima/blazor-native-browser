using System.Numerics;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// The Atomics object (ECMA-262 §25.4). Operations on a SharedArrayBuffer hold one process-wide lock, which makes them
/// atomic towards each other across agents; <c>wait</c> and <c>notify</c> keep their waiter lists under it.
/// </summary>
/// <remarks><c>waitAsync</c>'s promises are settled by jobs queued through <see cref="Realm.HostEnqueueTask"/>, from
/// <c>notify</c> or from a timer thread for a timeout.</remarks>
static class AtomicsBuiltins
{
    static readonly object Gate = new();

    sealed class Waiter
    {
        public byte[] Block;
        public int ByteIndex;
        public bool Notified;
        /// <summary>An async waiter's promise and realm; null for a blocked agent.</summary>
        public PromiseCapability Capability;
        public Realm Realm;
        public Timer Timer;

        /// <summary>Settles an async waiter's promise in its agent; under <see cref="Gate"/>.</summary>
        public void Settle(string result)
        {
            Timer?.Dispose();
            var capability = Capability;
            Realm.HostEnqueueTask?.Invoke(Realm, () => capability.Resolve(result));
        }
    }

    static readonly List<Waiter> Waiters = [];

    /// <summary>Wakes the blocked agents, for one whose realm was asked to stop to see it.</summary>
    public static void WakeInterrupted()
    {
        lock (Gate)
            Monitor.PulseAll(Gate);
    }

    /// <summary>Drops the async waiters of a realm whose page or worker has gone, and their timers: they would keep it.</summary>
    public static void Forget(Realm realm)
    {
        lock (Gate)
        {
            foreach (var w in Waiters)
                if (w.Realm == realm)
                    w.Timer?.Dispose();
            Waiters.RemoveAll(w => w.Realm == realm);
        }
    }

    public static void Install(Realm r)
    {
        var atomics = r.NewObject();
        r.GlobalObject.AddProperty("Atomics", new JsValue(atomics), PropertyFlags.Hidden);
        ReadModifyWrite(r, atomics, "add", static (x, y) => x + y);
        ReadModifyWrite(r, atomics, "and", static (x, y) => x & y);
        r.Method(atomics, "compareExchange", 4, (_, a) =>
        {
            var (ta, at) = ValidateAccess(Arg(a, 0), Arg(a, 1), waitable: false);
            var expected = Convert(ta, Arg(a, 2));
            var replacement = Convert(ta, Arg(a, 3));
            at = Revalidate(ta, at);
            lock (Gate)
            {
                var old = TypedArrayObject.Read(ref ta.Buffer.Data[at], ta.Kind);
                Span<byte> e = stackalloc byte[8];
                TypedArrayObject.Write(ref e[0], ta.Kind, expected);
                if (e[..ta.ElementSize].SequenceEqual(ta.Buffer.Data.AsSpan(at, ta.ElementSize)))
                    TypedArrayObject.Write(ref ta.Buffer.Data[at], ta.Kind, replacement);
                return old;
            }
        });
        ReadModifyWrite(r, atomics, "exchange", static (_, y) => y);
        r.Method(atomics, "isLockFree", 1, static (_, a) => Conversions.ToIntegerOrInfinity(Arg(a, 0)) is 1 or 2 or 4 or 8);
        r.Method(atomics, "load", 2, (_, a) =>
        {
            var (ta, at) = ValidateAccess(Arg(a, 0), Arg(a, 1), waitable: false);
            at = Revalidate(ta, at);
            lock (Gate)
                return TypedArrayObject.Read(ref ta.Buffer.Data[at], ta.Kind);
        });
        ReadModifyWrite(r, atomics, "or", static (x, y) => x | y);
        r.Method(atomics, "store", 3, (_, a) =>
        {
            var (ta, at) = ValidateAccess(Arg(a, 0), Arg(a, 1), waitable: false);
            var v = Convert(ta, Arg(a, 2));
            at = Revalidate(ta, at);
            lock (Gate)
                TypedArrayObject.Write(ref ta.Buffer.Data[at], ta.Kind, v);
            return v;
        });
        ReadModifyWrite(r, atomics, "sub", static (x, y) => x - y);
        r.Method(atomics, "wait", 4, (_, a) => Wait(Arg(a, 0), Arg(a, 1), Arg(a, 2), Arg(a, 3)));
        r.Method(atomics, "waitAsync", 4, (_, a) => WaitAsync(r, Arg(a, 0), Arg(a, 1), Arg(a, 2), Arg(a, 3)));
        r.Method(atomics, "notify", 3, (_, a) => Notify(Arg(a, 0), Arg(a, 1), Arg(a, 2)));
        ReadModifyWrite(r, atomics, "xor", static (x, y) => x ^ y);
        atomics.AddProperty(JsSymbol.ToStringTag, "Atomics", PropertyFlags.Configurable);
    }

    /// <summary>AtomicReadModifyWrite: the operation over the element's integer value, wrapped by the store.</summary>
    static void ReadModifyWrite(Realm r, JsObject atomics, string name, Func<BigInteger, BigInteger, BigInteger> op) =>
        r.Method(atomics, name, 3, (_, a) =>
        {
            var (ta, at) = ValidateAccess(Arg(a, 0), Arg(a, 1), waitable: false);
            var v = Convert(ta, Arg(a, 2));
            at = Revalidate(ta, at);
            lock (Gate)
            {
                ref byte p = ref ta.Buffer.Data[at];
                var old = TypedArrayObject.Read(ref p, ta.Kind);
                var result = op(Integer(old), Integer(v));
                TypedArrayObject.Write(ref p, ta.Kind, ta.IsBigInt ? JsBigInt.Of(result) : new JsValue((double)(uint)(result & uint.MaxValue)));
                return old;
            }
        });

    static BigInteger Integer(JsValue v) => v.O is JsBigInt b ? b.Value : double.IsFinite(v.D) ? new BigInteger(v.D) : BigInteger.Zero;

    /// <summary>ToBigInt for BigInt arrays, else 𝔽(ToIntegerOrInfinity).</summary>
    static JsValue Convert(TypedArrayObject ta, JsValue v) =>
        ta.IsBigInt ? new JsValue(Conversions.ToBigInt(v)) : new JsValue(Conversions.ToIntegerOrInfinity(v) + 0.0);

    /// <summary>ValidateIntegerTypedArray and ValidateAtomicAccess: the element's byte index in the buffer.</summary>
    static (TypedArrayObject, int) ValidateAccess(JsValue typedArray, JsValue requestIndex, bool waitable, bool requireShared = false)
    {
        var ta = TypedArrayBuiltins.Validate(typedArray, "Atomics");
        bool ok = waitable
            ? ta.Kind is TypedArrayKind.Int32 or TypedArrayKind.BigInt64
            : ta.Kind is not (TypedArrayKind.Float16 or TypedArrayKind.Float32 or TypedArrayKind.Float64 or TypedArrayKind.Uint8Clamped);
        if (!ok)
            throw JsException.TypeError($"Atomics: {ta.Name} is not a valid array type for this operation");
        if (requireShared && !ta.Buffer.IsShared)
            throw JsException.TypeError("Atomics.wait: the typed array's buffer is not shared");
        // The length is taken before the index's conversion, which may shrink the buffer.
        int length = ta.Length;
        double index = Conversions.ToIndex(requestIndex);
        if (index >= length)
            throw JsException.RangeError("Atomics: index out of range");
        return (ta, ta.ByteOffset + (int)index * ta.ElementSize);
    }

    /// <summary>RevalidateAtomicAccess: the value's conversion may have detached or shrunk the buffer.</summary>
    static int Revalidate(TypedArrayObject ta, int byteIndex)
    {
        if (ta.IsOutOfBounds)
            throw JsException.TypeError("Atomics: the typed array's buffer is detached or out of bounds");
        if (byteIndex >= ta.ByteOffset + ta.ByteLength)
            throw JsException.RangeError("Atomics: index out of range");
        return byteIndex;
    }

    /// <summary>DoWait in synchronous mode (§25.4.3.14).</summary>
    static JsValue Wait(JsValue typedArray, JsValue index, JsValue value, JsValue timeout)
    {
        var (ta, at) = ValidateAccess(typedArray, index, waitable: true, requireShared: true);
        var v = ta.IsBigInt ? new JsValue(Conversions.ToBigInt(value)) : new JsValue(Conversions.ToInt32(value));
        double q = Conversions.ToNumber(timeout);
        double t = double.IsNaN(q) ? double.PositiveInfinity : Math.Max(q, 0);
        lock (Gate)
        {
            var current = TypedArrayObject.Read(ref ta.Buffer.Data[at], ta.Kind);
            if (!Operators.SameValue(current, v))
                return "not-equal";
            var waiter = new Waiter { Block = ta.Buffer.Data, ByteIndex = at };
            Waiters.Add(waiter);
            long deadline = double.IsPositiveInfinity(t) ? long.MaxValue : Environment.TickCount64 + (long)Math.Ceiling(t);
            var realm = Realm.Current;
            while (!waiter.Notified)
            {
                if (Volatile.Read(ref realm.InterruptRequested) != 0)
                {
                    Waiters.Remove(waiter);
                    throw new ScriptTerminatedException();
                }
                long left = deadline - Environment.TickCount64;
                if (left <= 0)
                    break;
                Monitor.Wait(Gate, left > int.MaxValue ? Timeout.Infinite : (int)left);
            }
            Waiters.Remove(waiter);
            return waiter.Notified ? "ok" : "timed-out";
        }
    }

    /// <summary>Atomics.notify (§25.4.15): wakes up to <paramref name="count"/> waiters on the element, oldest first.</summary>
    static JsValue Notify(JsValue typedArray, JsValue index, JsValue count)
    {
        var (ta, at) = ValidateAccess(typedArray, index, waitable: true);
        double c = count.IsUndefined ? double.PositiveInfinity : Math.Max(Conversions.ToIntegerOrInfinity(count), 0);
        if (!ta.Buffer.IsShared)
            return 0;
        int woken = 0;
        lock (Gate)
        {
            foreach (var w in Waiters)
            {
                if (woken >= c)
                    break;
                if (!w.Notified && w.Block == ta.Buffer.Data && w.ByteIndex == at)
                {
                    w.Notified = true;
                    woken++;
                    if (w.Capability is not null)
                        w.Settle("ok");
                }
            }
            Waiters.RemoveAll(w => w.Notified && w.Capability is not null);
            if (woken > 0)
                Monitor.PulseAll(Gate);
        }
        return woken;
    }

    /// <summary>DoWait in asynchronous mode (§25.4.3.14): a result object whose <c>value</c> is a string when the wait
    /// ends at once, else a promise.</summary>
    static JsValue WaitAsync(Realm r, JsValue typedArray, JsValue index, JsValue value, JsValue timeout)
    {
        var (ta, at) = ValidateAccess(typedArray, index, waitable: true, requireShared: true);
        var v = ta.IsBigInt ? new JsValue(Conversions.ToBigInt(value)) : new JsValue(Conversions.ToInt32(value));
        double q = Conversions.ToNumber(timeout);
        double t = double.IsNaN(q) ? double.PositiveInfinity : Math.Max(q, 0);
        var result = r.NewObject();
        lock (Gate)
        {
            var current = TypedArrayObject.Read(ref ta.Buffer.Data[at], ta.Kind);
            if (!Operators.SameValue(current, v) || t == 0)
            {
                result.CreateDataProperty("async", false);
                result.CreateDataProperty("value", Operators.SameValue(current, v) ? "timed-out" : "not-equal");
                return result;
            }
            var waiter = new Waiter { Block = ta.Buffer.Data, ByteIndex = at, Capability = Promises.NewPromiseCapability(r), Realm = r };
            Waiters.Add(waiter);
            if (!double.IsPositiveInfinity(t))
                waiter.Timer = new Timer(_ =>
                {
                    lock (Gate)
                    {
                        if (waiter.Notified)
                            return;
                        waiter.Notified = true;
                        Waiters.Remove(waiter);
                        waiter.Settle("timed-out");
                    }
                }, null, (long)Math.Min(Math.Ceiling(t), uint.MaxValue - 1L), Timeout.Infinite);
            result.CreateDataProperty("async", true);
            result.CreateDataProperty("value", waiter.Capability.Promise);
            return result;
        }
    }
}
