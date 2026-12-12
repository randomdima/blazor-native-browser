namespace Test262;

/// <summary>A named list of tests (a stage's gate subset, Browser-Plan §7): paths under test/, and whether only the strict
/// scenario runs.</summary>
sealed record Subset(IReadOnlyList<string> Paths, bool StrictOnly)
{
    public static Subset Read(string path)
    {
        var paths = new List<string>();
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
            paths.Add(line.StartsWith("test/", StringComparison.Ordinal) ? line[5..] : line);
        }
        return new Subset(paths, strictOnly);
    }
}
