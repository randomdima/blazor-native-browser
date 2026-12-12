using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace BlazorNative.Browser.Tests.JavaScript;

/// <summary>Modules through the host seam: a loader over in-memory sources, the graph loaded, linked and evaluated.</summary>
public class ModuleTests
{
    sealed class MemoryLoader(Dictionary<string, string> files) : IModuleLoader
    {
        public int Fetches;

        public string Resolve(string specifier, string referrerUrl) => specifier.TrimStart('.', '/');

        public void Fetch(string url, ModuleType type, Action<string> loaded, Action<JsValue> failed)
        {
            Fetches++;
            if (files.TryGetValue(url, out var text))
                loaded(text);
            else
                failed(new JsValue(Realm.Current.NewError(ErrorKind.TypeError, "no module " + url)));
        }
    }

    static (Realm Realm, MemoryLoader Loader) NewRealm(Dictionary<string, string> files)
    {
        var loader = new MemoryLoader(files);
        var realm = new Realm { ModuleLoader = loader };
        ScriptCompiler.Install(realm);
        return (realm, loader);
    }

    static PromiseObject Import(Realm realm, string specifier)
    {
        var promise = (PromiseObject)ScriptCompiler.ImportModule(realm, specifier).O;
        ((MicrotaskQueue)realm.Jobs).RunJobs();
        return promise;
    }

    [Fact]
    public void LiveBindingsCyclesAndNamespaces()
    {
        var (realm, loader) = NewRealm(new()
        {
            ["main.js"] = """
                import { count, increment } from './counter.js';
                import * as ns from './counter.js';
                import data from './data.json' with { type: 'json' };
                import { fromB } from './a.js';
                increment();
                export const result = [count, ns.count, data.n, fromB, Object.keys(ns).join()].join();
                """,
            ["counter.js"] = "export let count = 0; export function increment() { count++; }",
            ["data.json"] = """{ "n": 7 }""",
            ["a.js"] = "import { b } from './b.js'; export function a() { return 'a'; } export const fromB = b();",
            ["b.js"] = "import { a } from './a.js'; export function b() { return 'b' + a(); }",
        });
        var promise = Import(realm, "main.js");
        Assert.Equal(PromiseState.Fulfilled, promise.State);
        Assert.Equal("1,1,7,ba,count,increment", Conversions.ToDisplayString(((JsObject)promise.Result.O).Get("result")));
        Assert.Equal(5, loader.Fetches);
    }

    [Fact]
    public void TopLevelAwaitAndDynamicImport()
    {
        var (realm, _) = NewRealm(new()
        {
            ["main.js"] = """
                const late = await import('./late.js');
                export const value = late.value + (await Promise.resolve(1));
                """,
            ["late.js"] = "export const value = await new Promise(r => Promise.resolve().then(() => r(41)));",
        });
        var promise = Import(realm, "main.js");
        Assert.Equal(PromiseState.Fulfilled, promise.State);
        Assert.Equal("42", Conversions.ToDisplayString(((JsObject)promise.Result.O).Get("value")));
    }

    [Fact]
    public void UnresolvableImportsFailAtLinking()
    {
        var (realm, _) = NewRealm(new()
        {
            ["main.js"] = "import { missing } from './other.js';",
            ["other.js"] = "export const present = 1;",
        });
        var promise = Import(realm, "main.js");
        Assert.Equal(PromiseState.Rejected, promise.State);
        Assert.Equal("SyntaxError", ((JsObject)promise.Result.O).Get("name").AsString);
    }
}
