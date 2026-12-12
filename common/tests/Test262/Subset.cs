namespace Test262;

/// <summary>A named list of tests (a stage's gate subset, Browser-Plan §7): paths under test/, and whether only the strict
/// scenario runs. A line ending in <c>/</c> names a directory: every test under it. Tests carrying a feature named in
/// <c>excluded-features.txt</c> beside the subset (beyond the ES2025 target, Browser-Plan §2) are left out of every subset.</summary>
sealed record Subset(IReadOnlyList<string> Paths, IReadOnlyList<string> Directories, bool StrictOnly, HashSet<string> ExcludedFeatures)
{
    public static Subset Read(string path)
    {
        var paths = new List<string>();
        var directories = new List<string>();
        bool strictOnly = false;
        foreach (string raw in File.ReadLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith('#'))
            {
                if (line.Replace(" ", "", StringComparison.Ordinal) == "#scenarios:strict")
                    strictOnly = true;
                continue;
            }
            if (line.StartsWith("test/", StringComparison.Ordinal))
                line = line[5..];
            (line.EndsWith('/') ? directories : paths).Add(line.TrimEnd('/'));
        }
        string exclusions = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), "excluded-features.txt");
        var excluded = File.Exists(exclusions)
            ? File.ReadLines(exclusions).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        return new Subset(paths, directories, strictOnly, excluded);
    }

    /// <summary>The listed tests and every test under the listed directories of <paramref name="tests"/>.</summary>
    public IEnumerable<string> Expand(string tests) =>
        Paths.Concat(Directories.SelectMany(d => Directory.EnumerateFiles(Path.Combine(tests, d), "*.js", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(tests, f).Replace('\\', '/'))));
}
