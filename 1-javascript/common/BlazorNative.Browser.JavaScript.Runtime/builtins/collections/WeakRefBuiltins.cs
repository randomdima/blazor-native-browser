using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>A WeakRef (ECMA-262 §26.1): its target held weakly, and strongly until the current job ends.</summary>
public sealed class WeakRefObject(Shape shape, object target) : JsObject(shape)
{
    readonly WeakReference<object> target = new(target);

    [ThreadStatic] static List<object> keptAlive;

    /// <summary>The target, or null once collected.</summary>
    public object Target => target.TryGetTarget(out var t) ? t : null;

    /// <summary>AddToKeptObjects: the target lives at least until <see cref="ClearKeptObjects"/>.</summary>
    internal static void Keep(object o) => (keptAlive ??= []).Add(o);

    /// <summary>ClearKeptObjects (§9.10.2): the host calls it when a job's synchronous run ends; the microtask queue does
    /// at each checkpoint.</summary>
    public static void ClearKeptObjects() => keptAlive?.Clear();
}

/// <summary>A FinalizationRegistry (ECMA-262 §26.2).</summary>
/// <remarks>
/// A registered target carries a sentinel in a <see cref="ConditionalWeakTable{TKey, TValue}"/>: when the target is
/// collected, the sentinel's finalizer (on the finalizer thread) queues the target's cells and asks the realm's host to
/// run the cleanup job on the agent's thread (<see cref="Realm.HostEnqueueTask"/>). Unregister tokens are held weakly.
/// </remarks>
public sealed class FinalizationRegistryObject : JsObject
{
    internal readonly JsFunction Cleanup;
    readonly Realm realm;
    internal readonly List<Cell> Cells = [];
    readonly ConditionalWeakTable<object, Sentinel> sentinels = [];
    readonly ConcurrentQueue<Cell> collected = new();

    internal sealed class Cell
    {
        public JsValue HeldValue;
        public WeakReference<object> Token;
        public volatile bool Removed;
    }

    sealed class Sentinel(FinalizationRegistryObject registry)
    {
        public readonly List<Cell> Cells = [];

        ~Sentinel() => registry.OnCollected(Cells);
    }

    internal FinalizationRegistryObject(Shape shape, JsFunction cleanup, Realm realm) : base(shape)
    {
        Cleanup = cleanup;
        this.realm = realm;
    }

    internal void Register(object target, JsValue heldValue, object token)
    {
        var cell = new Cell { HeldValue = heldValue, Token = token is null ? null : new WeakReference<object>(token) };
        lock (Cells)
            Cells.Add(cell);
        lock (sentinels)
            sentinels.GetValue(target, _ => new Sentinel(this)).Cells.Add(cell);
    }

    internal bool Unregister(object token)
    {
        bool removed = false;
        lock (Cells)
        {
            for (int i = Cells.Count - 1; i >= 0; i--)
            {
                var c = Cells[i];
                if (c.Token is not null && c.Token.TryGetTarget(out var t) && t == token)
                {
                    c.Removed = true;
                    Cells.RemoveAt(i);
                    removed = true;
                }
            }
        }
        return removed;
    }

    void OnCollected(List<Cell> cells)
    {
        bool any = false;
        foreach (var c in cells)
        {
            if (!c.Removed)
            {
                collected.Enqueue(c);
                any = true;
            }
        }
        if (any)
            realm.HostEnqueueTask?.Invoke(realm, RunCleanup);
    }

    /// <summary>The cleanup job: the callback once per collected, still registered cell.</summary>
    void RunCleanup()
    {
        while (collected.TryDequeue(out var c))
        {
            lock (Cells)
            {
                if (c.Removed)
                    continue;
                c.Removed = true;
                Cells.Remove(c);
            }
            Cleanup.Call1(JsValue.Undefined, c.HeldValue);
        }
    }
}

/// <summary>WeakRef and FinalizationRegistry, their prototypes.</summary>
static class WeakRefBuiltins
{
    public static void Install(Realm r)
    {
        var refProto = r.WeakRefPrototype = r.NewObject();
        r.Constructor("WeakRef", 1, refProto,
            (_, _) => throw JsException.TypeError("Constructor WeakRef requires 'new'"),
            (a, nt) =>
            {
                var target = Arg(a, 0);
                if (!Collections.CanBeHeldWeakly(target))
                    throw JsException.TypeError("WeakRef: invalid target " + Conversions.ToDisplayString(target));
                var proto = PrototypeFrom(nt, r, static realm => realm.WeakRefPrototype);
                WeakRefObject.Keep(target.O);
                return new WeakRefObject(Shape.Root(proto, 0), target.O);
            });
        r.Method(refProto, "deref", 0, (t, _) =>
        {
            if (t.O is not WeakRefObject w)
                throw JsException.TypeError($"Method WeakRef.prototype.deref called on incompatible receiver {Conversions.ToDisplayString(t)}");
            var target = w.Target;
            if (target is null)
                return JsValue.Undefined;
            WeakRefObject.Keep(target);
            return new JsValue(target);
        });
        refProto.AddProperty(JsSymbol.ToStringTag, "WeakRef", PropertyFlags.Configurable);

        var regProto = r.FinalizationRegistryPrototype = r.NewObject();
        r.Constructor("FinalizationRegistry", 1, regProto,
            (_, _) => throw JsException.TypeError("Constructor FinalizationRegistry requires 'new'"),
            (a, nt) =>
            {
                var cleanup = RequireCallable(Arg(a, 0), "FinalizationRegistry");
                var proto = PrototypeFrom(nt, r, static realm => realm.FinalizationRegistryPrototype);
                return new FinalizationRegistryObject(Shape.Root(proto, 0), cleanup, r);
            });
        r.Method(regProto, "register", 2, (t, a) =>
        {
            var registry = This(t, "register");
            var target = Arg(a, 0);
            if (!Collections.CanBeHeldWeakly(target))
                throw JsException.TypeError("FinalizationRegistry.prototype.register: invalid target");
            if (Operators.SameValue(target, Arg(a, 1)))
                throw JsException.TypeError("FinalizationRegistry.prototype.register: target and holdings must not be the same");
            var token = Arg(a, 2);
            if (!Collections.CanBeHeldWeakly(token) && !token.IsUndefined)
                throw JsException.TypeError("FinalizationRegistry.prototype.register: invalid unregister token");
            registry.Register(target.O, Arg(a, 1), token.IsUndefined ? null : token.O);
            return JsValue.Undefined;
        });
        r.Method(regProto, "unregister", 1, (t, a) =>
        {
            var registry = This(t, "unregister");
            var token = Arg(a, 0);
            if (!Collections.CanBeHeldWeakly(token))
                throw JsException.TypeError("FinalizationRegistry.prototype.unregister: invalid unregister token");
            return registry.Unregister(token.O);
        });
        regProto.AddProperty(JsSymbol.ToStringTag, "FinalizationRegistry", PropertyFlags.Configurable);
    }

    static FinalizationRegistryObject This(JsValue t, string method) =>
        t.O as FinalizationRegistryObject
        ?? throw JsException.TypeError($"Method FinalizationRegistry.prototype.{method} called on incompatible receiver {Conversions.ToDisplayString(t)}");
}
