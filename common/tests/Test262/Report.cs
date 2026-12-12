using System.Globalization;
using System.Text;

namespace Test262;

sealed record FileResult(TestFile Test, (Scenario Scenario, Outcome Outcome)[] Outcomes);

sealed record Run(string Engine, string Commit, FileResult[] Files, TimeSpan Elapsed, int Threads);

/// <summary>Pass rates counted per scenario, as test262's own reports and SP0's Node baseline count them.</summary>
static class Report
{
    public static string Summary(Run run)
    {
        var text = new StringBuilder();
        var (pass, total) = Count(run.Files);
        text.AppendLine($"test262 {run.Engine}: {pass}/{total} scenarios pass ({Percent(pass, total)}%), {run.Files.Length} files, {run.Elapsed.TotalSeconds:F1} s on {run.Threads} threads");
        foreach (var row in By(run.Files, f => [Directory(f.Test.Path, 1)]))
            text.AppendLine($"  {row.Key,-12} {row.Pass,6}/{row.Total,-6} {Percent(row.Pass, row.Total),5}%");
        return text.ToString();
    }

    public static string Markdown(Run run)
    {
        var text = new StringBuilder();
        var (pass, total) = Count(run.Files);
        text.AppendLine($"# test262: {run.Engine}");
        text.AppendLine();
        text.AppendLine($"test262 at `{run.Commit ?? "unknown"}`. Scenarios: {total} (files: {run.Files.Length}); pass {pass} ({Percent(pass, total)}%). {run.Elapsed.TotalSeconds:F1} s on {run.Threads} threads.");
        Table(text, "By top directory", By(run.Files, f => [Directory(f.Test.Path, 1)]));
        Table(text, "By second-level directory", By(run.Files, f => [Directory(f.Test.Path, 2)]));
        Table(text, "By feature", By(run.Files, f => f.Test.Features.Count == 0 ? ["(none)"] : f.Test.Features));
        text.AppendLine();
        text.AppendLine("## Failures");
        text.AppendLine();
        foreach (FileResult file in run.Files)
            foreach (var (scenario, outcome) in file.Outcomes.Where(o => !o.Outcome.Passed))
                text.AppendLine($"- `{file.Test.Path}` ({scenario.ToString().ToLowerInvariant()}): {outcome.Detail.ReplaceLineEndings(" ")}");
        return text.ToString();
    }

    /// <summary>Every bucket the report has (top and second-level directories, features), keyed by kind and name.</summary>
    public static IEnumerable<(string Key, int Pass, int Total)> Buckets(Run run) =>
        By(run.Files, f => [Directory(f.Test.Path, 1)]).Select(r => ("dir\t" + r.Key, r.Pass, r.Total))
            .Concat(By(run.Files, f => [Directory(f.Test.Path, 2)]).Select(r => ("dir\t" + r.Key, r.Pass, r.Total)))
            .Concat(By(run.Files, f => f.Test.Features.Count == 0 ? ["(none)"] : f.Test.Features).Select(r => ("feature\t" + r.Key, r.Pass, r.Total)))
            .DistinctBy(b => b.Item1);

    static void Table(StringBuilder text, string title, IEnumerable<Row> rows)
    {
        text.AppendLine();
        text.AppendLine($"## {title}");
        text.AppendLine();
        text.AppendLine("| Bucket | Pass | Total | % |");
        text.AppendLine("|---|---:|---:|---:|");
        foreach (Row row in rows)
            text.AppendLine($"| {row.Key} | {row.Pass} | {row.Total} | {Percent(row.Pass, row.Total)} |");
    }

    record struct Row(string Key, int Pass, int Total);

    /// <summary>Rows by bucket, the largest first; a file in several buckets (its features) counts in each.</summary>
    static IEnumerable<Row> By(FileResult[] files, Func<FileResult, IEnumerable<string>> buckets) =>
        files.SelectMany(f => buckets(f).Select(b => (Bucket: b, File: f)))
            .GroupBy(p => p.Bucket)
            .Select(g => new Row(g.Key, g.Sum(p => p.File.Outcomes.Count(o => o.Outcome.Passed)), g.Sum(p => p.File.Outcomes.Length)))
            .OrderByDescending(r => r.Total).ThenBy(r => r.Key, StringComparer.Ordinal);

    static (int Pass, int Total) Count(FileResult[] files) =>
        (files.Sum(f => f.Outcomes.Count(o => o.Outcome.Passed)), files.Sum(f => f.Outcomes.Length));

    static string Directory(string path, int depth)
    {
        string[] parts = path.Split('/');
        return string.Join('/', parts.Take(Math.Min(depth, parts.Length - 1)));
    }

    static string Percent(int pass, int total) =>
        total == 0 ? "-" : (100.0 * pass / total).ToString("F1", CultureInfo.InvariantCulture);
}
