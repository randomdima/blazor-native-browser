// test262 runner (Browser-Plan.md §6): every test under the suite's test/ folder, or under the given prefixes, in each of
// its scenarios, through one engine (Engines.cs), in parallel; pass rates per directory and per feature into OUT/ENGINE.md
// and a summary on stdout.
//
//   Test262 --suite DIR [--engine parse|compile] [--out DIR] [--commit SHA] [--subset FILE] [--baseline FILE [--accept]] [PREFIX...]
//
// PREFIX: a path under test/, such as language/expressions. Fixture files (*_FIXTURE.js) are modules other tests import,
// not tests. A subset file lists test paths under test/, one per line; its `# scenarios: strict` line runs only their
// strict scenario (SP0's JS1 subset). The report is then named ENGINE-SUBSET.md. With --baseline the run fails (exit 1)
// when a directory's or feature's pass rate drops below the file's (Baseline.cs); --accept writes the file instead.

using System.Diagnostics;
using Test262;

string suite = null, engineName = "parse", output = "build/test262", commit = null, subsetPath = null, baselinePath = null;
bool accept = false;
var prefixes = new List<string>();
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--suite": suite = args[++i]; break;
        case "--engine": engineName = args[++i]; break;
        case "--out": output = args[++i]; break;
        case "--commit": commit = args[++i]; break;
        case "--subset": subsetPath = args[++i]; break;
        case "--baseline": baselinePath = args[++i]; break;
        case "--accept": accept = true; break;
        default: prefixes.Add(args[i].Trim('/')); break;
    }
}
if (suite is null || !Engines.ByName.TryGetValue(engineName, out var createEngine))
{
    Console.Error.WriteLine($"usage: Test262 --suite DIR [--engine {string.Join('|', Engines.ByName.Keys)}] [--out DIR] [--commit SHA] [PREFIX...]");
    return 2;
}

string tests = Path.Combine(suite, "test");
var subset = subsetPath is null ? null : Subset.Read(subsetPath);
string[] paths = (subset?.Expand(tests) ?? Directory.EnumerateFiles(tests, "*.js", SearchOption.AllDirectories)
    .Select(f => Path.GetRelativePath(tests, f).Replace('\\', '/')))
    .Where(f => !f.EndsWith("_FIXTURE.js", StringComparison.Ordinal))
    .Where(f => prefixes.Count == 0 || prefixes.Any(p => f == p || f.StartsWith(p + "/", StringComparison.Ordinal)))
    .Order(StringComparer.Ordinal)
    .ToArray();

IEngine engine = createEngine(suite);
var results = new FileResult[paths.Length];
var excluded = subset?.ExcludedFeatures ?? new HashSet<string>();
var clock = Stopwatch.StartNew();
Parallel.For(0, paths.Length, i =>
{
    TestFile test = TestFile.Read(paths[i], File.ReadAllText(Path.Combine(tests, paths[i])));
    if (test.Features.Any(excluded.Contains))
        return;
    var scenarios = test.Scenarios().Where(s => subset is null || !subset.StrictOnly || s == Scenario.Strict);
    results[i] = new FileResult(test, scenarios.Select(s => (s, engine.Run(test, s))).ToArray());
});
clock.Stop();

results = results.Where(r => r is not null).ToArray();
var run = new Run(engineName, commit, results, clock.Elapsed, Environment.ProcessorCount);
Directory.CreateDirectory(output);
string runName = (subset is null ? engineName : engineName + "-" + Path.GetFileNameWithoutExtension(subsetPath)) + (CompileEngine.LazyParse ? "-lazy" : "");
string reportPath = Path.Combine(output, runName + ".md");
File.WriteAllText(reportPath, Report.Markdown(run));
Console.Write(Report.Summary(run));
Console.WriteLine($"report: {Path.GetFullPath(reportPath)}");
if (Environment.GetEnvironmentVariable("BNB_TEST262_CODE_CACHE") is not null)
    Console.WriteLine("  scenarios pass with the " + BlazorNative.Browser.JavaScript.Compiler.ScriptCompiler.CodeCacheStatistics);
if (baselinePath is null)
    return 0;
if (accept || !File.Exists(baselinePath))
{
    Baseline.Write(baselinePath, run);
    Console.WriteLine($"baseline written: {Path.GetFullPath(baselinePath)}");
    return 0;
}
var drops = Baseline.Compare(baselinePath, run);
if (drops.Count == 0)
{
    Console.WriteLine($"baseline: no pass rate dropped ({Path.GetFullPath(baselinePath)})");
    return 0;
}
Console.WriteLine($"baseline: {drops.Count(d => !d.StartsWith(' '))} pass rate(s) dropped against {Path.GetFullPath(baselinePath)}:");
foreach (string drop in drops)
    Console.WriteLine("  " + drop);
return 1;
