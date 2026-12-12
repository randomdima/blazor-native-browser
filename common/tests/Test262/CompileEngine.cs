using System.Collections.Concurrent;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace Test262;

/// <summary>
/// Compiles and runs each scenario in-process through the browser's engine (Browser-Plan JS1): a fresh realm per scenario,
/// test262's <c>assert.js</c>, <c>sta.js</c> and the test's includes run first, then the test. A test expecting an error
/// passes when that error's constructor has the expected name, at the expected phase. Parsing is eager, so early
/// errors are found at load as test262 requires; code that runs past <see cref="TimeoutMs"/> is stopped.
/// </summary>
sealed class CompileEngine : IEngine
{
    const int TimeoutMs = 10_000;
    readonly string harnessDirectory;
    readonly ConcurrentDictionary<string, string> harness = new();
    static readonly CompileOptions Options = new() { Lazy = false, InterruptChecks = true };

    public CompileEngine(string suite) => harnessDirectory = Path.Combine(suite, "harness");

    string Harness(string name) => harness.GetOrAdd(name, n => File.ReadAllText(Path.Combine(harnessDirectory, n)));

    public Outcome Run(TestFile test, Scenario scenario)
    {
        if (scenario == Scenario.Module)
            return Outcome.Fail("modules are not supported yet (JS4)");
        if (test.HasFlag("async"))
            return Outcome.Fail("asynchronous tests are not supported yet (JS3)");
        var realm = NewRealm();
        ScriptCompiler.Deadline = Environment.TickCount64 + TimeoutMs;
        try
        {
            if (!test.HasFlag("raw"))
            {
                foreach (string include in (IEnumerable<string>)["assert.js", "sta.js", .. test.Includes])
                    ScriptCompiler.Evaluate(realm, Harness(include), Options);
            }
        }
        catch (Exception e)
        {
            return Outcome.Fail("harness: " + Describe(e, realm));
        }

        CompiledScript script;
        try
        {
            script = ScriptCompiler.Compile(realm, test.SourceFor(scenario), Options);
        }
        catch (JsException e) when (e.Kind == ErrorKind.SyntaxError && e.IsPending)
        {
            return test.NegativePhase == "parse" ? Outcome.Pass : Outcome.Fail("parse: " + e.Message);
        }
        catch (Exception e)
        {
            return Outcome.Fail("compile: " + Describe(e, realm));
        }
        if (test.NegativePhase == "parse")
            return Outcome.Fail($"parsed; expected {test.NegativeType} at parse");
        try
        {
            script.Run();
        }
        catch (JsException e)
        {
            if (test.NegativePhase == "runtime")
            {
                string name = ConstructorName(e.GetValue(realm), realm);
                return name == test.NegativeType ? Outcome.Pass : Outcome.Fail($"threw {name}, expected {test.NegativeType}: {Describe(e, realm)}");
            }
            return Outcome.Fail("threw " + Describe(e, realm));
        }
        catch (Exception e)
        {
            return Outcome.Fail(Describe(e, realm));
        }
        finally
        {
            ScriptCompiler.Deadline = 0;
        }
        return test.NegativePhase is null ? Outcome.Pass : Outcome.Fail($"completed; expected {test.NegativeType} at {test.NegativePhase}");
    }

    static Realm NewRealm()
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm, Options);
        var host = realm.NewObject();
        realm.Method(host, "evalScript", 1, (_, a) =>
        {
            var source = Conversions.ToString(a.Length > 0 ? a[0] : JsValue.Undefined);
            return ScriptCompiler.Evaluate(realm, source, Options);
        });
        realm.Method(host, "createRealm", 0, (_, _) =>
        {
            var other = NewRealm();
            return other.GlobalObject.Get("$262");
        });
        realm.Method(host, "gc", 0, (_, _) =>
        {
            GC.Collect();
            return JsValue.Undefined;
        });
        realm.Method(host, "detachArrayBuffer", 1, (_, _) => throw JsException.TypeError("ArrayBuffer is not supported yet (JS8)"));
        host.FastSet("global", realm.GlobalObject);
        realm.GlobalObject.FastSet("$262", host);
        realm.Method(realm.GlobalObject, "print", 1, (_, _) => JsValue.Undefined);
        return realm;
    }

    static string ConstructorName(JsValue v, Realm realm)
    {
        if (v.O is not JsObject o)
            return Operators.TypeOf(v);
        var previous = Realm.CurrentOrNull;
        Realm.Current = realm;
        try
        {
            var c = o.Get("constructor");
            return c.O is JsObject co && co.Get("name").O is string name ? name : "(no constructor)";
        }
        catch (JsException)
        {
            return "(constructor threw)";
        }
        finally
        {
            Realm.Current = previous;
        }
    }

    static string Describe(Exception e, Realm realm) => e switch
    {
        JsException js => js.IsPending ? js.Message : Safe(() => Conversions.ToDisplayString(js.GetValue(realm)) + " " + js.Message),
        TimeoutException => "timeout",
        NotSupportedException ns => "not supported: " + ns.Message,
        _ => $"crash: {e.GetType().Name}: {e.Message} {e.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}",
    };

    static string Safe(Func<string> f)
    {
        try
        {
            return f();
        }
        catch (Exception e)
        {
            return "(" + e.GetType().Name + ")";
        }
    }
}
