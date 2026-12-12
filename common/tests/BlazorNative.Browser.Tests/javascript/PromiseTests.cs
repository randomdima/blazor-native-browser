using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Tests.JavaScript;

/// <summary>The promise job queue as an embedder drives it, and the promise API compiled <c>await</c> uses.</summary>
public class PromiseTests
{
    static (Realm Realm, MicrotaskQueue Jobs) NewRealm()
    {
        var jobs = new MicrotaskQueue();
        var realm = new Realm { Jobs = jobs };
        ScriptCompiler.Install(realm);
        return (realm, jobs);
    }

    static string Evaluate(Realm realm, string source) =>
        Conversions.ToDisplayString(ScriptCompiler.Evaluate(realm, source, new CompileOptions()));

    [Fact]
    public void ReactionsRunOnlyWhenTheQueueIsDrainedInOrder()
    {
        var (realm, jobs) = NewRealm();
        Evaluate(realm, "var log = []; Promise.resolve(1).then(v => { log.push(v); Promise.resolve(3).then(w => log.push(w)); }); Promise.resolve(2).then(v => log.push(v)); log.push(0);");
        Assert.Equal("0", Evaluate(realm, "log.join()"));
        jobs.RunJobs();
        Assert.Equal("0,1,2,3", Evaluate(realm, "log.join()"));
        Assert.Equal(0, jobs.Count);
    }

    [Fact]
    public void NativeHandlersSeeTheSettledValue()
    {
        var (realm, jobs) = NewRealm();
        var capability = Promises.NewPromiseCapability(realm);
        var promise = (PromiseObject)capability.Promise;
        JsValue seen = default;
        Promises.PerformPromiseThen(promise, v => seen = v, _ => Assert.Fail("rejected"));
        capability.Resolve(Promises.PromiseResolve(realm, new JsValue(42.0)));
        jobs.RunJobs();
        Assert.Equal(42.0, seen.D);
        Assert.Equal(PromiseState.Fulfilled, promise.State);
        Assert.Same(promise, Promises.PromiseResolve(realm, promise));
    }

    [Fact]
    public void RealmsSharingAQueueInterleaveTheirJobs()
    {
        var (first, jobs) = NewRealm();
        var second = new Realm { Jobs = jobs };
        ScriptCompiler.Install(second);
        Evaluate(first, "var log = []; Promise.resolve().then(() => log.push('a'));");
        second.GlobalObject.Set("log", first.GlobalObject.Get("log"));
        Evaluate(second, "Promise.resolve().then(() => log.push('b'));");
        Evaluate(first, "Promise.resolve().then(() => log.push('c'));");
        jobs.RunJobs();
        Assert.Equal("a,b,c", Evaluate(first, "log.join()"));
    }

    [Fact]
    public void TheRejectionTrackerHearsRejectAndHandle()
    {
        var (realm, jobs) = NewRealm();
        var operations = new List<PromiseRejectionOperation>();
        realm.PromiseRejectionTracker = (_, operation) => operations.Add(operation);
        Evaluate(realm, "var p = Promise.reject(1); p.catch(() => {});");
        jobs.RunJobs();
        Assert.Equal([PromiseRejectionOperation.Reject, PromiseRejectionOperation.Handle], operations);
    }
}
