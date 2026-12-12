using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>The Promise constructor, its functions and Promise.prototype (ECMA-262 §27.2.3–§27.2.5), with
/// <c>Promise.allKeyed</c> and <c>allSettledKeyed</c> (the await-dictionary proposal, as test262 tests it).</summary>
static class PromiseBuiltins
{
    public static void Install(Realm r)
    {
        var proto = r.PromisePrototype = r.NewObject();
        var ctor = r.PromiseConstructor = r.Constructor("Promise", 1, proto,
            (_, _) => throw JsException.TypeError("Promise constructor cannot be invoked without 'new'"),
            (a, nt) => Construct(r, Arg(a, 0), nt));
        Collections.Species(r, ctor);

        r.Method(ctor, "all", 1, (t, a) => Combine(r, t, Arg(a, 0), All));
        r.Method(ctor, "allSettled", 1, (t, a) => Combine(r, t, Arg(a, 0), AllSettled));
        r.Method(ctor, "allKeyed", 1, (t, a) => AllKeyed(r, t, Arg(a, 0), settled: false));
        r.Method(ctor, "allSettledKeyed", 1, (t, a) => AllKeyed(r, t, Arg(a, 0), settled: true));
        r.Method(ctor, "any", 1, (t, a) => Combine(r, t, Arg(a, 0), Any));
        r.Method(ctor, "race", 1, (t, a) => Combine(r, t, Arg(a, 0), Race));
        r.Method(ctor, "reject", 1, (t, a) =>
        {
            var capability = Promises.NewPromiseCapability(r, t);
            capability.Reject(Arg(a, 0));
            return capability.Promise;
        });
        r.Method(ctor, "resolve", 1, (t, a) =>
            Promises.PromiseResolve(r, t.O as JsObject ?? throw JsException.TypeError("Promise.resolve called on non-object"), Arg(a, 0)));
        // A callback's promise of the same constructor is returned as it is (test262 at its pinned commit: try/avoids-wrap.js).
        r.Method(ctor, "try", 1, (t, a) =>
        {
            if (t.O is not JsObject c)
                throw JsException.TypeError("Promise.try called on non-object");
            JsValue result;
            try
            {
                result = Operators.Call(Arg(a, 0), JsValue.Undefined, a.Length > 1 ? a[1..] : default);
            }
            catch (Exception e) when (Promises.IsJavaScript(e))
            {
                return Promises.NewPromiseCapability(r, t).RejectWith(e, r);
            }
            return Promises.PromiseResolve(r, c, result);
        });
        r.Method(ctor, "withResolvers", 0, (t, _) =>
        {
            var capability = Promises.NewPromiseCapability(r, t);
            var o = r.NewObject();
            o.CreateDataProperty("promise", capability.Promise);
            o.CreateDataProperty("resolve", capability.ResolveFunction);
            o.CreateDataProperty("reject", capability.RejectFunction);
            return o;
        });

        r.Method(proto, "catch", 1, (t, a) => Invoke(t, "then", JsValue.Undefined, Arg(a, 0)));
        r.Method(proto, "finally", 1, (t, a) => Finally(r, t, Arg(a, 0)));
        r.Method(proto, "then", 2, (t, a) =>
        {
            if (t.O is not PromiseObject promise)
                throw JsException.TypeError($"Method Promise.prototype.then called on incompatible receiver {Conversions.ToDisplayString(t)}");
            var c = Operators.SpeciesConstructor(promise, r.PromiseConstructor);
            return Promises.PerformPromiseThen(promise, Arg(a, 0), Arg(a, 1), Promises.NewPromiseCapability(r, c));
        });
        proto.AddProperty(JsSymbol.ToStringTag, "Promise", PropertyFlags.Configurable);
    }

    /// <summary>Promise(executor) (§27.2.3.1).</summary>
    static JsObject Construct(Realm r, JsValue executor, JsObject newTarget)
    {
        if (!Operators.IsCallable(executor))
            throw JsException.TypeError($"Promise resolver {Conversions.ToDisplayString(executor)} is not a function");
        var promise = new PromiseObject(Shape.Root(PrototypeFrom(newTarget, r, static realm => realm.PromisePrototype), 0), r);
        var resolution = new PromiseResolution(promise, r);
        try
        {
            ((JsFunction)executor.O).Call2(JsValue.Undefined, resolution.ResolveFunction, resolution.RejectFunction);
        }
        catch (Exception e) when (Promises.IsJavaScript(e))
        {
            resolution.Reject(Op.CatchValue(e, r));
        }
        return promise;
    }

    /// <summary>Promise.prototype.finally (§27.2.5.3).</summary>
    static JsValue Finally(Realm r, JsValue t, JsValue onFinally)
    {
        if (t.O is not JsObject promise)
            throw JsException.TypeError("Promise.prototype.finally called on non-object");
        var c = (JsObject)Operators.SpeciesConstructor(promise, r.PromiseConstructor).O;
        if (onFinally.O is not JsFunction callback || !callback.IsCallable)
            return Invoke(t, "then", onFinally, onFinally);
        var thenFinally = new NativeFunction(r, "", 1, (_, a) =>
        {
            var value = Arg(a, 0);
            var p = Promises.PromiseResolve(r, c, callback.Call0(JsValue.Undefined));
            return Invoke(p, "then", new NativeFunction(r, "", 0, (_, _) => value));
        });
        var catchFinally = new NativeFunction(r, "", 1, (_, a) =>
        {
            var reason = Arg(a, 0);
            var p = Promises.PromiseResolve(r, c, callback.Call0(JsValue.Undefined));
            return Invoke(p, "then", new NativeFunction(r, "", 0, (_, _) => throw new JsException(reason)));
        });
        return Invoke(t, "then", thenFinally, catchFinally);
    }

    delegate JsValue Perform(Realm r, IteratorBuiltins.Record record, JsValue c, PromiseCapability capability, JsFunction promiseResolve);

    /// <summary>The steps Promise.all, allSettled, any and race share (§27.2.4.1): the capability, GetPromiseResolve, the
    /// iterator, then <paramref name="perform"/>; an abrupt completion rejects the promise, closing the iterator first
    /// unless the iterator itself failed.</summary>
    static JsValue Combine(Realm r, JsValue c, JsValue iterable, Perform perform)
    {
        var capability = Promises.NewPromiseCapability(r, c);
        JsFunction promiseResolve;
        IteratorBuiltins.Record record;
        try
        {
            var resolve = Operators.GetV(c, "resolve");
            promiseResolve = Operators.IsCallable(resolve) ? (JsFunction)resolve.O : throw JsException.TypeError("Promise resolve is not a function");
            record = IteratorBuiltins.GetIterator(iterable);
        }
        catch (Exception e) when (Promises.IsJavaScript(e))
        {
            return capability.RejectWith(e, r);
        }
        try
        {
            return perform(r, record, c, capability, promiseResolve);
        }
        catch (Exception e) when (Promises.IsJavaScript(e))
        {
            if (!record.Done)
                IteratorBuiltins.CloseAfterThrow(record);
            return capability.RejectWith(e, r);
        }
    }

    /// <summary>IteratorStepValue: the record is done once <c>next</c>, <c>done</c> or <c>value</c> throws.</summary>
    static bool StepValue(IteratorBuiltins.Record record, out JsValue value)
    {
        try
        {
            return IteratorBuiltins.Step(record, out value);
        }
        catch
        {
            record.Done = true;
            throw;
        }
    }

    static JsValue Invoke(JsValue target, string name, JsValue a0) => Operators.Call(Operators.GetV(target, name), target, [a0]);

    static JsValue Invoke(JsValue target, string name, JsValue a0, JsValue a1) => Operators.Call(Operators.GetV(target, name), target, [a0, a1]);

    /// <summary>PerformPromiseAll (§27.2.4.1.2).</summary>
    static JsValue All(Realm r, IteratorBuiltins.Record record, JsValue c, PromiseCapability capability, JsFunction promiseResolve)
    {
        var values = new List<JsValue>();
        int remaining = 1;
        for (int index = 0; ; index++)
        {
            if (!StepValue(record, out var next))
            {
                if (--remaining == 0)
                    capability.Resolve(r.NewArray(values));
                return capability.Promise;
            }
            values.Add(JsValue.Undefined);
            var nextPromise = promiseResolve.Call1(c, next);
            int at = index;
            bool alreadyCalled = false;
            var onFulfilled = new NativeFunction(r, "", 1, (_, a) =>
            {
                if (alreadyCalled)
                    return JsValue.Undefined;
                alreadyCalled = true;
                values[at] = Arg(a, 0);
                if (--remaining == 0)
                    capability.Resolve(r.NewArray(values));
                return JsValue.Undefined;
            });
            remaining++;
            Invoke(nextPromise, "then", onFulfilled, capability.RejectFunction);
        }
    }

    /// <summary>PerformPromiseAllSettled (§27.2.4.2.1).</summary>
    static JsValue AllSettled(Realm r, IteratorBuiltins.Record record, JsValue c, PromiseCapability capability, JsFunction promiseResolve)
    {
        var values = new List<JsValue>();
        int remaining = 1;
        for (int index = 0; ; index++)
        {
            if (!StepValue(record, out var next))
            {
                if (--remaining == 0)
                    capability.Resolve(r.NewArray(values));
                return capability.Promise;
            }
            values.Add(JsValue.Undefined);
            var nextPromise = promiseResolve.Call1(c, next);
            int at = index;
            bool alreadyCalled = false;
            NativeFunction Element(string status, string key) => new(r, "", 1, (_, a) =>
            {
                if (alreadyCalled)
                    return JsValue.Undefined;
                alreadyCalled = true;
                var o = r.NewObject();
                o.CreateDataProperty("status", status);
                o.CreateDataProperty(key, Arg(a, 0));
                values[at] = o;
                if (--remaining == 0)
                    capability.Resolve(r.NewArray(values));
                return JsValue.Undefined;
            });
            var onFulfilled = Element("fulfilled", "value");
            var onRejected = Element("rejected", "reason");
            remaining++;
            Invoke(nextPromise, "then", onFulfilled, onRejected);
        }
    }

    /// <summary>PerformPromiseAny (§27.2.4.3.1).</summary>
    static JsValue Any(Realm r, IteratorBuiltins.Record record, JsValue c, PromiseCapability capability, JsFunction promiseResolve)
    {
        var errors = new List<JsValue>();
        int remaining = 1;
        for (int index = 0; ; index++)
        {
            if (!StepValue(record, out var next))
            {
                if (--remaining == 0)
                    throw new JsException(Aggregate(r, errors));
                return capability.Promise;
            }
            errors.Add(JsValue.Undefined);
            var nextPromise = promiseResolve.Call1(c, next);
            int at = index;
            bool alreadyCalled = false;
            var onRejected = new NativeFunction(r, "", 1, (_, a) =>
            {
                if (alreadyCalled)
                    return JsValue.Undefined;
                alreadyCalled = true;
                errors[at] = Arg(a, 0);
                if (--remaining == 0)
                    capability.Reject(Aggregate(r, errors));
                return JsValue.Undefined;
            });
            remaining++;
            Invoke(nextPromise, "then", capability.ResolveFunction, onRejected);
        }
    }

    /// <summary>Promise.allKeyed and allSettledKeyed: PerformPromiseAllKeyed over the own enumerable properties, the
    /// result a null-prototype object with the same keys in the same order.</summary>
    static JsValue AllKeyed(Realm r, JsValue c, JsValue promises, bool settled)
    {
        var capability = Promises.NewPromiseCapability(r, c);
        try
        {
            var resolve = Operators.GetV(c, "resolve");
            var promiseResolve = Operators.IsCallable(resolve) ? (JsFunction)resolve.O : throw JsException.TypeError("Promise resolve is not a function");
            if (promises.O is not JsObject source)
                throw JsException.TypeError("Promise keyed combinators need an object");
            var keys = new List<object>();
            var values = new List<JsValue>();
            int remaining = 1;
            void Settle()
            {
                if (--remaining != 0)
                    return;
                var result = new JsObject((JsObject)null);
                for (int i = 0; i < keys.Count; i++)
                    result.CreateDataProperty(keys[i], values[i]);
                capability.Resolve(result);
            }
            foreach (var key in source.OwnPropertyKeys())
            {
                if (!source.GetOwnProperty(key, out var desc) || !desc.Enumerable)
                    continue;
                var value = source.Get(key);
                keys.Add(key);
                values.Add(JsValue.Undefined);
                var nextPromise = promiseResolve.Call1(c, value);
                int at = values.Count - 1;
                bool alreadyCalled = false;
                NativeFunction Element(string status, string field) => new(r, "", 1, (_, a) =>
                {
                    if (alreadyCalled)
                        return JsValue.Undefined;
                    alreadyCalled = true;
                    if (status is null)
                    {
                        values[at] = Arg(a, 0);
                    }
                    else
                    {
                        var o = r.NewObject();
                        o.CreateDataProperty("status", status);
                        o.CreateDataProperty(field, Arg(a, 0));
                        values[at] = o;
                    }
                    Settle();
                    return JsValue.Undefined;
                });
                var onFulfilled = settled ? Element("fulfilled", "value") : Element(null, null);
                var onRejected = settled ? Element("rejected", "reason") : capability.RejectFunction;
                remaining++;
                Invoke(nextPromise, "then", onFulfilled, onRejected);
            }
            Settle();
            return capability.Promise;
        }
        catch (Exception e) when (Promises.IsJavaScript(e))
        {
            return capability.RejectWith(e, r);
        }
    }

    static ErrorObject Aggregate(Realm r, List<JsValue> errors)
    {
        var error = r.NewError(ErrorKind.AggregateError, "All promises were rejected");
        DefineOrThrow(error, "errors", PropertyDescriptor.Data(r.NewArray(errors), PropertyFlags.Hidden));
        return error;
    }

    /// <summary>PerformPromiseRace (§27.2.4.5.1).</summary>
    static JsValue Race(Realm r, IteratorBuiltins.Record record, JsValue c, PromiseCapability capability, JsFunction promiseResolve)
    {
        while (StepValue(record, out var next))
        {
            var nextPromise = promiseResolve.Call1(c, next);
            Invoke(nextPromise, "then", capability.ResolveFunction, capability.RejectFunction);
        }
        return capability.Promise;
    }
}
