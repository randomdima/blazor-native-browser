// JavaScript benchmark runner (Browser-Plan.md §6): each benchmark of common/tests/bench whose minStage is at most the
// stage asked for, run in fresh processes through the engine and through Node; medians of firstMs and avgMs, the
// ratio to Node, and the compiler's own cost per compiled function, into OUT (Markdown) and a summary on stdout.
//
//   JsBench [--bench DIR] [--stage JS1] [--runs 5] [--node PATH|none] [--out FILE] [--only a,b] [--eager]
//   JsBench one FILE [--eager] [--env NAME=VALUE]…  run one file in this process (what the runner starts)
//   JsBench compile FILE... [--runs N]    the compiler's own cost per function, every function compiled, nothing run
//   JsBench preparse FILE [--runs N]      the lazy pre-parse's throughput on a large script
//
// Exit 1 when a benchmark fails (its own validation throws, or it prints no BENCH line).

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using JsBench;

// --env NAME=VALUE (repeatable) sets an environment variable first: the engine's measuring switches (BNB_JS_TIER0=0, …)
// where processes start with none, os.net's.
for (int e = 0; e + 1 < args.Length; e++)
    if (args[e] == "--env" && args[e + 1].Split('=', 2) is [var name, var value])
        Environment.SetEnvironmentVariable(name, value);
if (args.Length >= 2 && args[0] == "one")
    return Host.RunOne(args[1], lazy: !args.Contains("--eager"));
if (args.Length >= 2 && args[0] == "compile")
    return Host.CompileCost(args.Skip(1).Where(a => !a.StartsWith("--", StringComparison.Ordinal) && File.Exists(a)), Option("--runs") is { } cr ? int.Parse(cr, CultureInfo.InvariantCulture) : 5);
if (args.Length >= 2 && args[0] == "preparse")
    return Host.PreParse(args[1], Option("--runs") is { } r ? int.Parse(r, CultureInfo.InvariantCulture) : 5);

string benchDir = Option("--bench") ?? "common/tests/bench";
string stage = Option("--stage") ?? "JS1";
int runs = int.Parse(Option("--runs") ?? "5", CultureInfo.InvariantCulture);
string node = Option("--node") ?? "node";
string output = Option("--out") ?? "build/bench/js1.md";
var only = Option("--only")?.Split(',').ToHashSet();
bool eager = args.Contains("--eager");

// Each group is a folder with its bench.json (this runner's own folder is beside them).
var benchmarks = Directory.GetDirectories(benchDir).Where(g => File.Exists(Path.Combine(g, "bench.json"))).Order(StringComparer.Ordinal)
    .SelectMany(g => JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(Path.Combine(g, "bench.json")), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
        .Select(e => e with { File = Path.Combine(g, e.File) }))
    .Where(e => StageNumber(e.MinStage) <= StageNumber(stage) && (only is null || only.Contains(e.Name)))
    .ToList();

string self = typeof(Host).Assembly.Location;
string dotnet = Environment.ProcessPath;
bool haveNode = node != "none" && CanRun(node);
var rows = new List<Row>();
foreach (var b in benchmarks)
{
    var engine = Measure(dotnet, ["exec", self, "one", b.File, .. eager ? (string[])["--eager"] : []], runs);
    var reference = haveNode ? Measure(node, [b.File], runs) : null;
    var row = new Row(b, engine, reference);
    rows.Add(row);
    Console.WriteLine(row.Summary());
}

string report = Markdown(rows, stage, runs, haveNode ? NodeVersion(node) : null, eager) + CompileCostSection(dotnet, self, benchmarks.Select(b => b.File));
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
File.WriteAllText(output, report);
var totals = Totals(rows);
Console.WriteLine($"compiler, cold processes: {totals.Functions} functions compiled, {totals.CompilerMs:F1} ms, {totals.UsPerFunction:F1} µs a function");
Console.WriteLine($"report: {Path.GetFullPath(output)}");
return rows.All(r => r.Engine.Ok) ? 0 : 1;

string Option(string name)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

static int StageNumber(string s) => int.Parse(s.AsSpan(2), CultureInfo.InvariantCulture);

static bool CanRun(string program)
{
    try
    {
        using var p = Process.Start(new ProcessStartInfo(program, "--version") { RedirectStandardOutput = true, RedirectStandardError = true });
        p.WaitForExit();
        return p.ExitCode == 0;
    }
    catch (System.ComponentModel.Win32Exception)
    {
        return false;
    }
}

static string NodeVersion(string node)
{
    using var p = Process.Start(new ProcessStartInfo(node, "--version") { RedirectStandardOutput = true });
    string v = p.StandardOutput.ReadToEnd().Trim();
    p.WaitForExit();
    return v;
}

/// <summary>Runs a program <paramref name="runs"/> times, each a fresh process; the medians of what its lines report.</summary>
static Result Measure(string program, string[] arguments, int runs)
{
    var first = new List<double>();
    var avg = new List<double>();
    var compile = new List<JsonElement>();
    string failure = null;
    for (int i = 0; i < runs; i++)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in arguments)
            start.ArgumentList.Add(a);
        using var p = Process.Start(start);
        string stdout = p.StandardOutput.ReadToEnd();
        string stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        var bench = stdout.Split('\n').FirstOrDefault(l => l.StartsWith("BENCH ", StringComparison.Ordinal));
        if (p.ExitCode != 0 || bench is null)
        {
            failure = (stderr + stdout).Trim().Split('\n').LastOrDefault() ?? $"exit {p.ExitCode}";
            break;
        }
        var json = JsonDocument.Parse(bench[6..]).RootElement;
        first.Add(json.GetProperty("firstMs").GetDouble());
        avg.Add(json.GetProperty("avgMs").GetDouble());
        if (stdout.Split('\n').FirstOrDefault(l => l.StartsWith("COMPILE ", StringComparison.Ordinal)) is { } c)
            compile.Add(JsonDocument.Parse(c[8..]).RootElement.Clone());
    }
    return new Result(failure is null, failure, Median(first), Median(avg), Spread(avg), compile.Count > 0 ? compile[compile.Count / 2] : default);
}

static double Median(List<double> xs) => xs.Count == 0 ? double.NaN : xs.Order().ElementAt(xs.Count / 2);

static double Spread(List<double> xs) => xs.Count < 2 ? 0 : 100 * (xs.Max() - xs.Min()) / Median(xs);

static (int Functions, double CompilerMs, double UsPerFunction) Totals(List<Row> rows)
{
    int functions = 0;
    double ms = 0;
    foreach (var r in rows.Where(r => r.Engine.Compile.ValueKind == JsonValueKind.Object))
    {
        functions += r.Engine.Compile.GetProperty("functionsCompiled").GetInt32();
        ms += r.Engine.Compile.GetProperty("compilerMs").GetDouble();
    }
    return (functions, ms, functions == 0 ? 0 : 1000 * ms / functions);
}

static string Markdown(List<Row> rows, string stage, int runs, string nodeVersion, bool eager)
{
    var text = new StringBuilder();
    text.AppendLine($"# Benchmarks: {stage}");
    text.AppendLine();
    text.AppendLine($"Median of {runs} fresh processes each, ms. Engine: {(eager ? "eager parse" : "lazy pre-parse")}, .NET {Environment.Version}; Node: {nodeVersion ?? "not run"}. Ratio: engine ÷ Node (above 10 flagged). Compiler: the compiler's own work (pre-parse, parse, analysis, IL emission; not the JIT) per compiled function.");
    text.AppendLine();
    text.AppendLine("| Benchmark | Group | Node first | Node avg | Engine first | Engine avg | Spread % | Ratio avg | Ratio first | Functions compiled | Compiler µs/fn, cold | JIT ms |");
    text.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
    foreach (var r in rows)
    {
        var c = r.Engine.Compile;
        bool hasCompile = c.ValueKind == JsonValueKind.Object;
        int fns = hasCompile ? c.GetProperty("functionsCompiled").GetInt32() : 0;
        double us = hasCompile && fns > 0 ? 1000 * c.GetProperty("compilerMs").GetDouble() / fns : double.NaN;
        string ratio = r.Node is null || !r.Engine.Ok ? "-" : F(r.Engine.Avg / r.Node.Avg) + (r.Engine.Avg / r.Node.Avg > 10 ? " **(>10)**" : "");
        string ratioFirst = r.Node is null || !r.Engine.Ok ? "-" : F(r.Engine.First / r.Node.First);
        string engine = r.Engine.Ok ? $"{F(r.Engine.First)} | {F(r.Engine.Avg)} | {r.Engine.SpreadPercent:F0}" : $"failed: {r.Engine.Failure} | - | -";
        text.AppendLine($"| {r.Entry.Name} | {r.Entry.Group} | {(r.Node is null ? "-" : F(r.Node.First))} | {(r.Node is null ? "-" : F(r.Node.Avg))} | {engine} | {ratio} | {ratioFirst} | {(hasCompile ? fns.ToString(CultureInfo.InvariantCulture) : "-")} | {(double.IsNaN(us) ? "-" : us.ToString("F1", CultureInfo.InvariantCulture))} | {(hasCompile ? c.GetProperty("jitMs").GetDouble().ToString("F0", CultureInfo.InvariantCulture) : "-")} |");
    }
    var t = Totals(rows);
    text.AppendLine();
    text.AppendLine($"Compiler in the runs, cold processes: {t.Functions} functions compiled in {t.CompilerMs:F1} ms, {t.UsPerFunction:F1} µs a function, most of it the compiler's own code being JIT-compiled at the first script; the warm cost is below.");
    return text.ToString();
}

/// <summary>The gate's number: the compiler's warm cost per function over the same files, from a child process.</summary>
static string CompileCostSection(string dotnet, string self, IEnumerable<string> files)
{
    var start = new ProcessStartInfo(dotnet) { RedirectStandardOutput = true };
    foreach (string a in (string[])["exec", self, "compile", .. files])
        start.ArgumentList.Add(a);
    using var p = Process.Start(start);
    string output = p.StandardOutput.ReadToEnd();
    p.WaitForExit();
    var lines = output.Split('\n');
    var text = new StringBuilder();
    text.AppendLine();
    text.AppendLine("## The compiler's own cost, warm");
    text.AppendLine();
    text.AppendLine("Every function of each file compiled (pre-parse, parse, analysis, IL emission), nothing run, so no JIT: cold is the first pass in the process (the compiler's own code being JIT-compiled), warm the median of 5 later passes. The columns above count only the functions a run compiled, in a cold process.");
    text.AppendLine();
    foreach (string line in lines.Where(l => l.StartsWith('|')))
        text.AppendLine(line);
    if (lines.FirstOrDefault(l => l.StartsWith("COMPILECOST ", StringComparison.Ordinal)) is { } total)
    {
        var json = JsonDocument.Parse(total[12..]).RootElement;
        text.AppendLine();
        text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Warm, all files: {json.GetProperty("functions").GetInt32()} functions in {json.GetProperty("warmMs").GetDouble():F1} ms, **{json.GetProperty("usPerFunction").GetDouble():F1} µs a function** (budget 100 µs, Browser-Plan §5)."));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"compiler, warm: {json.GetProperty("usPerFunction").GetDouble():F1} µs a function"));
    }
    return text.ToString();
}

static string F(double x) => double.IsNaN(x) ? "-" : x.ToString(x < 10 ? "F2" : "F1", CultureInfo.InvariantCulture);

record Entry(string Name, string Group, string Licence, string File, int Bytes, int Functions, string MinStage, List<string> Features);

record Result(bool Ok, string Failure, double First, double Avg, double SpreadPercent, JsonElement Compile);

record Row(Entry Entry, Result Engine, Result Node)
{
    public string Summary() => Engine.Ok
        ? $"{Entry.Name,-14} engine first {Engine.First,8:F1} avg {Engine.Avg,8:F2}" + (Node is null ? "" : $"   node first {Node.First,7:F1} avg {Node.Avg,7:F2}   ratio {Engine.Avg / Node.Avg,5:F1}")
        : $"{Entry.Name,-14} FAILED: {Engine.Failure}";
}
