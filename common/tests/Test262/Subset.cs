namespace Test262;

/// <summary>A named list of tests (a stage's gate subset, Browser-Plan §7): paths under test/, and whether only the strict
/// scenario runs. A line ending in <c>/</c> names a directory: every test under it.</summary>
sealed record Subset(IReadOnlyList<string> Paths, IReadOnlyList<string> Directories, bool StrictOnly)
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
        return new Subset(paths, directories, strictOnly);
    }

    /// <summary>The listed tests and every test under the listed directories of <paramref name="tests"/>.</summary>
    public IEnumerable<string> Expand(string tests) =>
        Paths.Concat(Directories.SelectMany(d => Directory.EnumerateFiles(Path.Combine(tests, d), "*.js", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(tests, f).Replace('\\', '/'))));
}
