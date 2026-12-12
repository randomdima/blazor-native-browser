namespace Wpt;

/// <summary>How a test file runs: a script test in its window variant, or a page.</summary>
enum TestKind
{
    /// <summary><c>NAME.any.js</c> or <c>NAME.window.js</c>: testharness.js, the <c>META: script</c>s, then the file, in a global.</summary>
    Script,
    /// <summary>An <c>.html</c> test: the page parsed with its scripts.</summary>
    Page,
}

/// <summary>A test file of the suite: its path under the suite's root, its kind, and what its <c>META</c> lines ask.</summary>
sealed record WptTest(string Path, TestKind Kind, IReadOnlyList<string> Scripts, bool LongTimeout)
{
    /// <summary>
    /// The tests under <paramref name="directory"/> (a path under the suite, '/'-separated) that run in a window: support
    /// files, references, manual and worker-only tests are left out, as are script tests whose <c>META: global</c> names no window.
    /// </summary>
    public static IEnumerable<WptTest> Discover(string suite, string directory)
    {
        string root = System.IO.Path.Combine(suite, directory);
        if (!Directory.Exists(root))
            yield break;
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            string path = System.IO.Path.GetRelativePath(suite, file).Replace('\\', '/');
            string name = System.IO.Path.GetFileName(path);
            if (path.Contains("/resources/", StringComparison.Ordinal) || path.Contains("/support/", StringComparison.Ordinal)
                || name.Contains("-manual.", StringComparison.Ordinal) || name.Contains("-ref.", StringComparison.Ordinal))
                continue;
            if (name.EndsWith(".any.js", StringComparison.Ordinal) || name.EndsWith(".window.js", StringComparison.Ordinal))
            {
                WptTest test = Script(file, path);
                if (test != null)
                    yield return test;
            }
            else if (name.EndsWith(".html", StringComparison.Ordinal) || name.EndsWith(".htm", StringComparison.Ordinal))
            {
                string text = File.ReadAllText(file);
                if (text.Contains("testharness.js", StringComparison.Ordinal))
                    yield return new WptTest(path, TestKind.Page, [], text.Contains("name=\"timeout\" content=\"long\"", StringComparison.Ordinal) || text.Contains("name=timeout content=long", StringComparison.Ordinal));
            }
        }
    }

    /// <summary>A script test's <c>// META: key=value</c> lines (the suite's docs, "writing-tests/testharness").</summary>
    static WptTest Script(string file, string path)
    {
        var scripts = new List<string>();
        bool longTimeout = false;
        foreach (string line in File.ReadLines(file))
        {
            if (!line.StartsWith("// META:", StringComparison.Ordinal))
            {
                if (line.Trim().Length == 0)
                    continue;
                break;
            }
            string meta = line["// META:".Length..].Trim();
            int equals = meta.IndexOf('=');
            if (equals < 0)
                continue;
            string key = meta[..equals].Trim(), value = meta[(equals + 1)..].Trim();
            switch (key)
            {
                case "script":
                    scripts.Add(value);
                    break;
                case "timeout":
                    longTimeout = value == "long";
                    break;
                case "global":
                    if (path.EndsWith(".any.js", StringComparison.Ordinal) && !value.Split(',').Any(g => g.Trim() is "window" or "default"))
                        return null;
                    break;
            }
        }
        return new WptTest(path, TestKind.Script, scripts, longTimeout);
    }
}

/// <summary>testharness.js's statuses, by its numbers.</summary>
static class Statuses
{
    public static string Subtest(int status) => status switch
    {
        0 => "PASS",
        1 => "FAIL",
        2 => "TIMEOUT",
        3 => "NOTRUN",
        4 => "PRECONDITION_FAILED",
        _ => "UNKNOWN",
    };

    public static string Harness(int status) => status switch
    {
        0 => "OK",
        1 => "ERROR",
        2 => "TIMEOUT",
        3 => "PRECONDITION_FAILED",
        _ => "UNKNOWN",
    };
}

/// <summary>A subtest's outcome; the harness's own is the subtest <see cref="HarnessName"/>, passing when <c>OK</c>.</summary>
sealed record Subtest(string Name, string Status, string Message)
{
    public const string HarnessName = "(harness)";

    public bool Passed => Status is "PASS" or "OK";
}

/// <summary>A test file's outcome: the harness's status and its subtests', in the order run.</summary>
sealed record TestResult(WptTest Test, IReadOnlyList<Subtest> Subtests, double Milliseconds);
