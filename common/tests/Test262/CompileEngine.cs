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
    readonly string harnessDirectory, testDirectory;
    readonly ConcurrentDictionary<string, string> harness = new();

    /// <summary>
    /// <c>BNB_TEST262_CODE_CACHE</c> forces the code cache (Browser-Plan JS9) on every script and module: <c>before</c>
    /// saves each one's image right after its compilation and runs the scenario from it (most functions then compiled
    /// by the cached script's fallback), <c>after</c> runs the scenario, saves the images and runs it again in a new
    /// realm from them; the second run's outcome counts.
    /// </summary>
    static readonly string CacheMode = Environment.GetEnvironmentVariable("BNB_TEST262_CODE_CACHE");
    static readonly MemoryCodeCache CodeCache = CacheMode is "before" or "after" ? new MemoryCodeCache() : null;
    /// <summary><c>BNB_TEST262_LAZY=1</c> compiles with the lazy pre-parse, as pages are (Tech-Debt J24): its own paths are
    /// tested, at the cost of early errors inside skipped functions, found only at their first call (J1); such a run has
    /// baselines of its own.</summary>
    public static readonly bool LazyParse = Environment.GetEnvironmentVariable("BNB_TEST262_LAZY") == "1";
    static readonly CompileOptions Options = new() { Lazy = LazyParse, InterruptChecks = true, CodeCache = CodeCache };

    static CompileEngine()
    {
        if (CodeCache is not null)
            ScriptCompiler.CodeCacheMinChars = 0;
    }

    static CompileOptions TestOptions(string baseUrl = null, string sourceName = null) =>
        new() { Lazy = LazyParse, InterruptChecks = true, BaseUrl = baseUrl, SourceName = sourceName ?? "script", CodeCache = CodeCache };

    public CompileEngine(string suite)
    {
        harnessDirectory = Path.Combine(suite, "harness");
        testDirectory = Path.Combine(suite, "test");
    }

    string Harness(string name) => harness.GetOrAdd(name, n => File.ReadAllText(Path.Combine(harnessDirectory, n)));

    public Outcome Run(TestFile test, Scenario scenario)
    {
        if (CacheMode == "after")
        {
            var (first, firstRealm) = RunOnce(test, scenario);
            ScriptCompiler.PersistCodeCache(firstRealm);
            if (!first.Passed)
                return first;
        }
        return RunOnce(test, scenario).Outcome;
    }

    (Outcome Outcome, Realm Realm) RunOnce(TestFile test, Scenario scenario)
    {
        var host = new Host();
        var realm = NewRealm(host);
        ScriptCompiler.Deadline = Environment.TickCount64 + TimeoutMs;
        try
        {
            return (Run(test, scenario, realm, host), realm);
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
                if (CacheMode == "before")
                    ScriptCompiler.PersistCodeCache(realm);
            }
        }
        catch (Exception e)
        {
            return Outcome.Fail("harness: " + Describe(e, realm));
        }

        string path = Path.GetFullPath(Path.Combine(testDirectory, test.Path));
        if (scenario == Scenario.Module)
            return RunModule(test, path, realm, host, isAsync);
        CompiledScript script;
        try
        {
            string source = test.SourceFor(scenario);
            script = ScriptCompiler.Compile(realm, source, TestOptions(baseUrl: path));
            if (CacheMode == "before")
            {
                ScriptCompiler.PersistCodeCache(realm);
                script = ScriptCompiler.Compile(realm, source, TestOptions(baseUrl: path));
            }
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
        return Completed(test, host, isAsync);
    }

    /// <summary>A module test: the file is the graph's root, its imports loaded from disk beside it. Its own syntax errors
    /// are the parse phase's, loading and linking errors the resolution phase's, evaluation's the runtime phase's.</summary>
    Outcome RunModule(TestFile test, string path, Realm realm, Host host, bool isAsync)
    {
        ModuleRecord module;
        try
        {
            module = ScriptCompiler.CompileModule(realm, path, test.Source, TestOptions(sourceName: path));
            if (CacheMode == "before")
            {
                ScriptCompiler.PersistCodeCache(realm);
                module = ScriptCompiler.CompileModule(realm, path, test.Source, TestOptions(sourceName: path));
            }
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
        realm.Modules[(path, ModuleType.JavaScript)] = module;
        try
        {
            var loading = module.LoadRequestedModules();
            host.Drain();
            if (loading.State == PromiseState.Rejected)
                return Expected(test, "resolution", loading.Result, realm);
            try
            {
                module.Link();
            }
            catch (JsException e)
            {
                return Expected(test, "resolution", e.GetValue(realm), realm);
            }
            if (test.NegativePhase == "resolution")
                return Outcome.Fail($"linked; expected {test.NegativeType} at resolution");
            var evaluation = module.Evaluate();
            host.Drain();
            if (evaluation.State == PromiseState.Rejected)
                return Expected(test, "runtime", evaluation.Result, realm);
        }
        catch (Exception e)
        {
            return Outcome.Fail(Describe(e, realm));
        }
        return Completed(test, host, isAsync);
    }

    /// <summary>An error at <paramref name="phase"/>: a pass if the test expects that error there.</summary>
    static Outcome Expected(TestFile test, string phase, JsValue error, Realm realm)
    {
        string name = ConstructorName(error, realm);
        return test.NegativePhase == phase && name == test.NegativeType
            ? Outcome.Pass
            : Outcome.Fail($"{phase}: threw {name}{(test.NegativePhase is null ? "" : $", expected {test.NegativeType} at {test.NegativePhase}")}: {Safe(() => Conversions.ToDisplayString(error))}");
    }

    static Outcome Completed(TestFile test, Host host, bool isAsync)
    {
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
        var realm = new Realm { Jobs = host.Jobs, ModuleLoader = FileModuleLoader.Instance };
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
        realm.Method(dollar262, "detachArrayBuffer", 1, (_, a) =>
        {
            if (a.Length == 0 || a[0].O is not ArrayBufferObject buffer)
                throw JsException.TypeError("detachArrayBuffer: not an ArrayBuffer");
            buffer.Detach();
            return JsValue.Null;
        });
        dollar262.FastSet("global", realm.GlobalObject);
        // $262.IsHTMLDDA: an [[IsHTMLDDA]] object, null when called with no argument or "" (test262 INTERPRETING.md).
        var dda = realm.Function("IsHTMLDDA", 0, (_, a) => a.Length == 0 || a[0].O is "" ? JsValue.Null : JsValue.Undefined);
        dda.MarkHtmlDda();
        dollar262.FastSet("IsHTMLDDA", dda);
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

/// <summary>Modules from disk, specifiers resolved against the importing file (test262's fixtures sit beside their tests).</summary>
sealed class FileModuleLoader : IModuleLoader
{
    public static readonly FileModuleLoader Instance = new();

    public string Resolve(string specifier, string referrerUrl)
    {
        if (referrerUrl is null || !(specifier.StartsWith("./", StringComparison.Ordinal) || specifier.StartsWith("../", StringComparison.Ordinal) || specifier.StartsWith('/')))
            throw JsException.TypeError($"Cannot resolve module specifier '{specifier}'");
        return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(referrerUrl), specifier));
    }

    public void Fetch(string url, ModuleType type, Action<string> loaded, Action<JsValue> failed)
    {
        if (File.Exists(url))
            loaded(File.ReadAllText(url));
        else
            failed(new JsValue(Realm.Current.NewError(ErrorKind.TypeError, $"Cannot find module '{url}'")));
    }
}
