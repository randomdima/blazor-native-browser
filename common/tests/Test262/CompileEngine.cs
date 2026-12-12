using System.Collections.Concurrent;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace Test262;

/// <summary>
/// Compiles and runs each scenario in-process through the browser's engine (Browser-Plan JS1): a fresh realm per scenario,
/// test262's <c>assert.js</c>, <c>sta.js</c> and the test's includes run first, then the test. A test expecting an error
/// passes when that error's constructor has the expected name, at the expected phase; an asynchronous test passes when it
/// printed <c>Test262:AsyncTestComplete</c> once the promise jobs ran out (test262 INTERPRETING.md). Parsing is eager, so early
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
        var host = new Host();
        var realm = NewRealm(host);
        ScriptCompiler.Deadline = Environment.TickCount64 + TimeoutMs;
        try
        {
            return Run(test, scenario, realm, host);
        }
        finally
        {
            ScriptCompiler.Deadline = 0;
        }
    }

    Outcome Run(TestFile test, Scenario scenario, Realm realm, Host host)
    {
        bool isAsync = test.HasFlag("async");
        try
        {
            if (!test.HasFlag("raw"))
            {
                IEnumerable<string> asyncHarness = isAsync ? ["doneprintHandle.js"] : [];
                foreach (string include in (IEnumerable<string>)["assert.js", "sta.js", .. asyncHarness, .. test.Includes])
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
            host.Drain();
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
        if (test.NegativePhase is not null)
            return Outcome.Fail($"completed; expected {test.NegativeType} at {test.NegativePhase}");
        if (!isAsync)
            return Outcome.Pass;
        if (host.Output.FirstOrDefault(line => line.StartsWith(AsyncFailure, StringComparison.Ordinal)) is { } failure)
            return Outcome.Fail(failure[AsyncFailure.Length..]);
        return host.Output.Contains(AsyncComplete) ? Outcome.Pass : Outcome.Fail("asynchronous test never called $DONE");
    }

    const string AsyncComplete = "Test262:AsyncTestComplete";
    const string AsyncFailure = "Test262:AsyncTestFailure:";

    /// <summary>What a test's realms share as one agent: the job queue and what <c>print</c> was given.</summary>
    sealed class Host
    {
        public readonly MicrotaskQueue Jobs = new();
        public readonly List<string> Output = [];

        /// <summary>Runs the promise jobs to the end, within the test's deadline (a job that is a native loop does not
        /// check it itself). An error a job lets escape is reported to nobody, as HostReportErrors would.</summary>
        public void Drain()
        {
            while (true)
            {
                if (Environment.TickCount64 > ScriptCompiler.Deadline)
                    throw new TimeoutException("promise jobs ran past the deadline");
                try
                {
                    if (!Jobs.RunOne())
                        return;
                }
                catch (JsException)
                {
                }
            }
        }
    }

    static Realm NewRealm(Host host)
    {
        var realm = new Realm { Jobs = host.Jobs };
        ScriptCompiler.Install(realm, Options);
        var dollar262 = realm.NewObject();
        realm.Method(dollar262, "evalScript", 1, (_, a) =>
        {
            var source = Conversions.ToString(a.Length > 0 ? a[0] : JsValue.Undefined);
            return ScriptCompiler.Evaluate(realm, source, Options);
        });
        realm.Method(dollar262, "createRealm", 0, (_, _) =>
        {
            var other = NewRealm(host);
            return other.GlobalObject.Get("$262");
        });
        realm.Method(dollar262, "gc", 0, (_, _) =>
        {
            GC.Collect();
            return JsValue.Undefined;
        });
        realm.Method(dollar262, "detachArrayBuffer", 1, (_, _) => throw JsException.TypeError("ArrayBuffer is not supported yet (JS8)"));
        dollar262.FastSet("global", realm.GlobalObject);
        realm.GlobalObject.FastSet("$262", dollar262);
        realm.Method(realm.GlobalObject, "print", 1, (_, a) =>
        {
            host.Output.Add(Conversions.ToString(a.Length > 0 ? a[0] : JsValue.Undefined));
            return JsValue.Undefined;
        });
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
