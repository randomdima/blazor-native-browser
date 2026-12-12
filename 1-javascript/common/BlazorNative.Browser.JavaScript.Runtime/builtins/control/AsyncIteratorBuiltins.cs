using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>%AsyncIteratorPrototype% and %AsyncFromSyncIteratorPrototype% (ECMA-262 §27.1.3, §27.1.6): the latter
/// adapts a sync iterator for <c>for await</c> and <c>yield*</c> in async generators.</summary>
public static class AsyncIteratorBuiltins
{
    sealed class AsyncFromSyncIterator(Shape shape, IteratorBuiltins.Record sync) : JsObject(shape)
    {
        public readonly IteratorBuiltins.Record Sync = sync;
    }

    internal static void Install(Realm r)
    {
        var asyncProto = r.AsyncIteratorPrototype = r.NewObject();
        r.Method(asyncProto, JsSymbol.AsyncIterator, 0, static (t, _) => t);

        var proto = r.AsyncFromSyncIteratorPrototype = new JsObject(Shape.Root(asyncProto, 0));
        r.Method(proto, "next", 1, (t, a) =>
        {
            var sync = This(t).Sync;
            var capability = Promises.NewPromiseCapability(r);
            JsValue result;
            try
            {
                result = Operators.Call(sync.NextMethod, sync.Iterator, a.Length > 0 ? [a[0]] : default);
                if (!result.IsObject)
                    throw JsException.TypeError($"Iterator result {Conversions.ToDisplayString(result)} is not an object");
            }
            catch (Exception e) when (Promises.IsJavaScript(e))
            {
                return capability.RejectWith(e, r);
            }
            return Continuation(r, (JsObject)result.O, capability, sync, closeOnRejection: true);
        });
        r.Method(proto, "return", 1, (t, a) =>
        {
            var sync = This(t).Sync;
            var capability = Promises.NewPromiseCapability(r);
            JsValue result;
            try
            {
                var method = Operators.GetMethod(sync.Iterator, "return");
                if (method is null)
                {
                    capability.Resolve(IteratorBuiltins.Result(r, Arg(a, 0), true));
                    return capability.Promise;
                }
                result = method.Call(sync.Iterator, a.Length > 0 ? [a[0]] : default);
            }
            catch (Exception e) when (Promises.IsJavaScript(e))
            {
                return capability.RejectWith(e, r);
            }
            if (result.O is not JsObject o)
            {
                capability.Reject(r.NewError(ErrorKind.TypeError, "iterator.return() did not return an object"));
                return capability.Promise;
            }
            return Continuation(r, o, capability, sync, closeOnRejection: false);
        });
        r.Method(proto, "throw", 1, (t, a) =>
        {
            var sync = This(t).Sync;
            var capability = Promises.NewPromiseCapability(r);
            JsValue result;
            try
            {
                var method = Operators.GetMethod(sync.Iterator, "throw");
                if (method is null)
                {
                    // The protocol was violated: the delegating loop is closed, then told why (§27.1.6.2.3 step 7).
                    IteratorBuiltins.Close(sync);
                    capability.Reject(r.NewError(ErrorKind.TypeError, "The iterator does not provide a 'throw' method"));
                    return capability.Promise;
                }
                result = method.Call(sync.Iterator, a.Length > 0 ? [a[0]] : default);
            }
            catch (Exception e) when (Promises.IsJavaScript(e))
            {
                return capability.RejectWith(e, r);
            }
            if (result.O is not JsObject o)
            {
                capability.Reject(r.NewError(ErrorKind.TypeError, "iterator.throw() did not return an object"));
                return capability.Promise;
            }
            return Continuation(r, o, capability, sync, closeOnRejection: true);
        });
    }

    static AsyncFromSyncIterator This(JsValue t) =>
        t.O as AsyncFromSyncIterator ?? throw JsException.TypeError("not an async-from-sync iterator");

    /// <summary>CreateAsyncFromSyncIterator (§27.1.6.1): an async iterator record over a sync one.</summary>
    public static IteratorBuiltins.Record CreateAsyncFromSyncIterator(Realm realm, IteratorBuiltins.Record syncIterator)
    {
        var iterator = new AsyncFromSyncIterator(Shape.Root(realm.AsyncFromSyncIteratorPrototype, 0), syncIterator);
        return new IteratorBuiltins.Record { Iterator = iterator, NextMethod = iterator.Get("next") };
    }

    /// <summary>AsyncFromSyncIteratorContinuation (§27.1.6.4): the result's value awaited, the iterator closed when it
    /// rejects (unless done, or for <c>return</c>).</summary>
    static JsValue Continuation(Realm r, JsObject result, PromiseCapability capability, IteratorBuiltins.Record sync, bool closeOnRejection)
    {
        bool done;
        PromiseObject valueWrapper;
        try
        {
            done = Conversions.ToBoolean(result.Get("done"));
        }
        catch (Exception e) when (Promises.IsJavaScript(e))
        {
            return capability.RejectWith(e, r);
        }
        try
        {
            var value = result.Get("value");
            try
            {
                valueWrapper = Promises.PromiseResolve(r, value);
            }
            catch (Exception e) when (!done && closeOnRejection && Promises.IsJavaScript(e))
            {
                IteratorBuiltins.CloseAfterThrow(sync);
                throw;
            }
        }
        catch (Exception e) when (Promises.IsJavaScript(e))
        {
            return capability.RejectWith(e, r);
        }
        var onFulfilled = new NativeFunction(r, "", 1, (_, a) => IteratorBuiltins.Result(r, Arg(a, 0), done));
        JsValue onRejected = done || !closeOnRejection
            ? JsValue.Undefined
            : new NativeFunction(r, "", 1, (_, a) =>
            {
                IteratorBuiltins.CloseAfterThrow(sync);
                throw new JsException(Arg(a, 0));
            });
        return Promises.PerformPromiseThen(valueWrapper, onFulfilled, onRejected, capability);
    }
}
