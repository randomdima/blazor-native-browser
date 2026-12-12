// test262 runner (Browser-Plan.md §6): every test under the suite's test/ folder, or under the given prefixes, in each of
// its scenarios, through one engine (Engines.cs), in parallel; pass rates per directory and per feature into OUT/ENGINE.md
// and a summary on stdout.
//
//   Test262 --suite DIR [--engine parse] [--out DIR] [--commit SHA] [PREFIX...]
//
// PREFIX: a path under test/, such as language/expressions. Fixture files (*_FIXTURE.js) are modules other tests import,
// not tests.

using System.Diagnostics;
using Test262;

string suite = null, engineName = "parse", output = "build/test262", commit = null;
var prefixes = new List<string>();
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--suite": suite = args[++i]; break;
        case "--engine": engineName = args[++i]; break;
        case "--out": output = args[++i]; break;
        case "--commit": commit = args[++i]; break;
        default: prefixes.Add(args[i].Trim('/')); break;
    }
}
if (suite is null || !Engines.ByName.TryGetValue(engineName, out var createEngine))
{
    Console.Error.WriteLine($"usage: Test262 --suite DIR [--engine {string.Join('|', Engines.ByName.Keys)}] [--out DIR] [--commit SHA] [PREFIX...]");
    return 2;
}

string tests = Path.Combine(suite, "test");
string[] paths = Directory.EnumerateFiles(tests, "*.js", SearchOption.AllDirectories)
    .Select(f => Path.GetRelativePath(tests, f).Replace('\\', '/'))
    .Where(f => !f.EndsWith("_FIXTURE.js", StringComparison.Ordinal))
    .Where(f => prefixes.Count == 0 || prefixes.Any(p => f == p || f.StartsWith(p + "/", StringComparison.Ordinal)))
    .Order(StringComparer.Ordinal)
    .ToArray();

IEngine engine = createEngine(suite);
var results = new FileResult[paths.Length];
var clock = Stopwatch.StartNew();
Parallel.For(0, paths.Length, i =>
{
    TestFile test = TestFile.Read(paths[i], File.ReadAllText(Path.Combine(tests, paths[i])));
    results[i] = new FileResult(test, test.Scenarios().Select(s => (s, engine.Run(test, s))).ToArray());
});
clock.Stop();

var run = new Run(engineName, commit, results, clock.Elapsed, Environment.ProcessorCount);
Directory.CreateDirectory(output);
string reportPath = Path.Combine(output, engineName + ".md");
File.WriteAllText(reportPath, Report.Markdown(run));
Console.Write(Report.Summary(run));
Console.WriteLine($"report: {Path.GetFullPath(reportPath)}");
return 0;
