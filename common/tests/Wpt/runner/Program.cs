using System.Globalization;
using System.Text;
using Wpt;

// Wpt --suite DIR --subset FILE --out DIR [--commit SHA] [--baseline FILE [--accept]] [PATH-PREFIX...]: runs a subset of the
// web-platform-tests (Browser-Plan §6, WP1) through the browser's scripting, writes OUT/SUBSET.md, and compares with the
// baseline: a subtest that passed there and does not now fails the run; --accept records this run as the baseline.
string suite = null, subset = null, output = null, commit = null, baseline = null;
bool accept = false;
var filters = new List<string>();
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--suite": suite = args[++i]; break;
        case "--subset": subset = args[++i]; break;
        case "--out": output = args[++i]; break;
        case "--commit": commit = args[++i]; break;
        case "--baseline": baseline = args[++i]; break;
        case "--accept": accept = true; break;
        default: filters.Add(args[i]); break;
    }
}
if (suite == null || subset == null || output == null)
{
    Console.Error.WriteLine("usage: Wpt --suite DIR --subset FILE --out DIR [--commit SHA] [--baseline FILE [--accept]] [PATH-PREFIX...]");
    return 2;
}

string name = Path.GetFileNameWithoutExtension(subset);
// A subset's line names a directory, all of it, or a path prefix in one (dom/nodes/MutationObserver-); a line starting
// with '!' leaves a path under them out; the line '@layout' gives its page tests a view, laid out at each frame.
string[] lines = [.. File.ReadLines(subset).Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith('#'))];
bool layout = lines.Contains("@layout");
lines = [.. lines.Where(line => !line.StartsWith('@'))];
string[] excluded = [.. lines.Where(line => line.StartsWith('!')).Select(line => line[1..])];
var tests = lines.Where(line => !line.StartsWith('!'))
    .SelectMany(line => Directory.Exists(Path.Combine(suite, line))
        ? WptTest.Discover(suite, line.TrimEnd('/'))
        : WptTest.Discover(suite, Path.GetDirectoryName(line)!).Where(test => test.Path.StartsWith(line, StringComparison.Ordinal)))
    .Where(test => !excluded.Any(x => test.Path.StartsWith(x, StringComparison.Ordinal)))
    .Where(test => filters.Count == 0 || filters.Any(f => test.Path.StartsWith(f, StringComparison.Ordinal)))
    .ToList();
var harness = new Harness(suite, layout);
var results = new TestResult[tests.Count];
var clock = System.Diagnostics.Stopwatch.StartNew();
// Timer tests wait on the clock, not the CPU, but a loaded machine stretches them: a few at a time.
await Parallel.ForEachAsync(Enumerable.Range(0, tests.Count), new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (i, _) => results[i] = await harness.RunAsync(tests[i]));

int files = results.Length, passed = results.Sum(r => r.Subtests.Count(s => s.Passed)), total = results.Sum(r => r.Subtests.Count);
Directory.CreateDirectory(output);
string report = Path.Combine(output, name + ".md");
File.WriteAllText(report, Report(name, commit, results, clock.Elapsed));
Console.WriteLine($"wpt {name}: {passed} of {total} subtests pass ({files} files, the harness's own status counted as one) in {clock.Elapsed.TotalSeconds:F1} s; {report}");

if (baseline == null || filters.Count > 0)
    return 0;
if (!File.Exists(baseline))
{
    WriteBaseline(baseline, commit, results);
    Console.WriteLine($"wpt {name}: the baseline written to {baseline}");
    return 0;
}
var drops = Compare(baseline, results, out int gained);
foreach (string drop in drops)
    Console.WriteLine($"wpt {name}: dropped: {drop}");
// An accepted run still lists what it drops, so the commit that records it can say why.
if (accept)
{
    WriteBaseline(baseline, commit, results);
    Console.WriteLine($"wpt {name}: the baseline written to {baseline} ({drops.Count} drop(s), {gained} gain(s))");
    return 0;
}
if (gained > 0)
    Console.WriteLine($"wpt {name}: {gained} subtest(s) pass that the baseline has failing: record them with -p:WptAccept=true");
return drops.Count > 0 ? 1 : 0;

static string Report(string name, string commit, TestResult[] results, TimeSpan elapsed)
{
    var text = new StringBuilder();
    text.AppendLine($"# web-platform-tests: {name}");
    text.AppendLine();
    text.AppendLine($"WPT {commit ?? "(commit unknown)"}, {results.Length} files in {elapsed.TotalSeconds:F1} s. `.any.js` tests run in a global without `document` (testharness.js's shell environment), page tests and `.window.js` tests (as the page the suite's server makes of them) on the DOM's bindings with no view; the harness's status counts as a subtest.");
    text.AppendLine();
    text.AppendLine("| Directory | Pass | Total |");
    text.AppendLine("|---|---:|---:|");
    foreach (var group in results.GroupBy(r => Path.GetDirectoryName(r.Test.Path)!.Replace('\\', '/')).OrderBy(g => g.Key, StringComparer.Ordinal))
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| {group.Key} | {group.Sum(r => r.Subtests.Count(s => s.Passed))} | {group.Sum(r => r.Subtests.Count)} |"));
    text.AppendLine();
    text.AppendLine("## Files");
    text.AppendLine();
    foreach (TestResult result in results)
    {
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"- `{result.Test.Path}`: {result.Subtests.Count(s => s.Passed)}/{result.Subtests.Count} ({result.Milliseconds:F0} ms)"));
        foreach (Subtest subtest in result.Subtests.Where(s => !s.Passed))
            text.AppendLine($"  - {subtest.Status} {subtest.Name}{(string.IsNullOrEmpty(subtest.Message) ? "" : ": " + subtest.Message.ReplaceLineEndings(" "))}");
    }
    return text.ToString();
}

static void WriteBaseline(string path, string commit, TestResult[] results)
{
    var text = new StringBuilder();
    text.AppendLine("# web-platform-tests baseline: the last accepted run (common/tests/Wpt). A subtest passing here may not fail.");
    text.AppendLine($"# wpt {commit ?? "unknown"}");
    foreach (TestResult result in results.OrderBy(r => r.Test.Path, StringComparer.Ordinal))
    {
        foreach (Subtest subtest in result.Subtests)
            text.AppendLine($"{result.Test.Path}\t{subtest.Name.ReplaceLineEndings(" ").Replace('\t', ' ')}\t{subtest.Status}");
    }
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
    File.WriteAllText(path, text.ToString());
}

static List<string> Compare(string path, TestResult[] results, out int gained)
{
    var now = new Dictionary<(string, string), string>();
    foreach (TestResult result in results)
    {
        foreach (Subtest subtest in result.Subtests)
            now[(result.Test.Path, subtest.Name.ReplaceLineEndings(" ").Replace('\t', ' '))] = subtest.Status;
    }
    var drops = new List<string>();
    gained = 0;
    foreach (string line in File.ReadLines(path))
    {
        if (line.StartsWith('#') || line.Length == 0)
            continue;
        string[] parts = line.Split('\t');
        bool passedBefore = parts[2] is "PASS" or "OK";
        string status = now.GetValueOrDefault((parts[0], parts[1]), "MISSING");
        bool passesNow = status is "PASS" or "OK";
        if (passedBefore && !passesNow)
            drops.Add($"{parts[0]}: {parts[1]}: {parts[2]} -> {status}");
        else if (!passedBefore && passesNow)
            gained++;
    }
    return drops;
}
