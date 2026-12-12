using System.Globalization;
using System.Text;

namespace Test262;

/// <summary>
/// The last accepted pass rates of a run (Tech-Debt C1, CLAUDE.md "Gates"): per directory and per feature, with the
/// failing scenarios of that run. A later run fails when any bucket's rate drops, naming the bucket and the scenarios
/// that passed before and fail now. Written with <c>--accept</c>; the file is kept in the repository.
/// </summary>
static class Baseline
{
    public static void Write(string path, Run run)
    {
        var text = new StringBuilder();
        text.AppendLine("# test262 baseline: the last accepted run (common/tests/Test262/Baseline.cs). Rates may not drop.");
        text.AppendLine($"# engine {run.Engine}, test262 {run.Commit ?? "unknown"}");
        foreach (var (key, pass, total) in Report.Buckets(run).OrderBy(b => b.Key, StringComparer.Ordinal))
            text.AppendLine($"{key}\t{pass}\t{total}");
        foreach (var (test, scenario) in Failures(run))
            text.AppendLine($"fail\t{test}\t{scenario}");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        File.WriteAllText(path, text.ToString());
    }

    /// <summary>The drops against the baseline at <paramref name="path"/>, one line each; empty when none dropped.</summary>
    public static List<string> Compare(string path, Run run)
    {
        var accepted = new Dictionary<string, (int Pass, int Total)>(StringComparer.Ordinal);
        var failedBefore = new HashSet<(string, string)>();
        foreach (string line in File.ReadLines(path))
        {
            if (line.StartsWith('#') || line.Length == 0)
                continue;
            string[] parts = line.Split('\t');
            if (parts[0] == "fail")
                failedBefore.Add((parts[1], parts[2]));
            else
                accepted[parts[0] + "\t" + parts[1]] = (int.Parse(parts[2], CultureInfo.InvariantCulture), int.Parse(parts[3], CultureInfo.InvariantCulture));
        }
        var drops = new List<string>();
        var now = Report.Buckets(run).ToDictionary(b => b.Key, b => (b.Pass, b.Total), StringComparer.Ordinal);
        foreach (var (key, (pass, total)) in accepted.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            var (p, t) = now.GetValueOrDefault(key);
            double before = total == 0 ? 1 : (double)pass / total;
            double after = t == 0 ? 1 : (double)p / t;
            if (after < before - 1e-9)
                drops.Add($"{key.Replace('\t', ' ')}: {pass}/{total} -> {p}/{t}");
        }
        if (drops.Count > 0)
            foreach (var (test, scenario) in Failures(run).Where(f => !failedBefore.Contains(f)))
                drops.Add($"  now failing: {test} ({scenario})");
        return drops;
    }

    static IEnumerable<(string Test, string Scenario)> Failures(Run run) =>
        run.Files.SelectMany(f => f.Outcomes.Where(o => !o.Outcome.Passed).Select(o => (f.Test.Path, o.Scenario.ToString().ToLowerInvariant())));
}
