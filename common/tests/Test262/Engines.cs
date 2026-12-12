using Acornima;

namespace Test262;

/// <summary>
/// What runs one scenario of a test and judges it. The runner owns the suite, the parallelism and the report; a stage that
/// can do more than parse (JS1 on) adds an engine here that compiles and runs, with the test's harness includes.
/// </summary>
/// <remarks>Called from many threads at once: an engine keeps per-thread state, if any, itself.</remarks>
interface IEngine
{
    Outcome Run(TestFile test, Scenario scenario);
}

/// <param name="Detail">Why it failed; null on a pass.</param>
readonly record struct Outcome(bool Passed, string Detail)
{
    public static readonly Outcome Pass = new(true, null);

    public static Outcome Fail(string detail) => new(false, detail);
}

static class Engines
{
    public static readonly IReadOnlyDictionary<string, Func<string, IEngine>> ByName = new Dictionary<string, Func<string, IEngine>>
    {
        ["parse"] = _ => new ParseEngine(),
        ["compile"] = suite => new CompileEngine(suite),
    };
}

/// <summary>
/// The parse phase only, through Acornima: a test that expects a parse-phase error (<c>negative: phase: parse</c>, early
/// errors included) must fail to parse with a syntax error; any other test must parse.
/// </summary>
sealed class ParseEngine : IEngine
{
    static readonly ParserOptions Options = new()
    {
        EcmaVersion = EcmaVersion.Latest,
        ExperimentalESFeatures = ExperimentalESFeatures.All,
    };

    // Acornima's Parser keeps the state of the parse it runs.
    readonly ThreadLocal<Parser> parsers = new(() => new Parser(Options));

    public Outcome Run(TestFile test, Scenario scenario)
    {
        bool expectError = test.NegativePhase == "parse";
        Parser parser = parsers.Value;
        string source = test.SourceFor(scenario);
        try
        {
            if (scenario == Scenario.Module)
                parser.ParseModule(source, test.Path);
            else
                parser.ParseScript(source, test.Path);
        }
        catch (ParseErrorException error)
        {
            return expectError ? Outcome.Pass : Outcome.Fail($"parse error: {error.Message}");
        }
        catch (Exception crash)
        {
            return Outcome.Fail($"crash: {crash.GetType().Name}: {crash.Message}");
        }
        return expectError ? Outcome.Fail($"parsed; expected {test.NegativeType ?? "an error"} at parse") : Outcome.Pass;
    }
}
