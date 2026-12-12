namespace Test262;

/// <summary>One test file of test262 and its frontmatter (test262's INTERPRETING.md, "Metadata").</summary>
/// <param name="Path">Relative to the suite's <c>test/</c> folder, with forward slashes.</param>
/// <param name="NegativePhase"><c>parse</c>, <c>resolution</c> or <c>runtime</c>; null for a test that must complete.</param>
/// <param name="NegativeType">The error's constructor name, such as <c>SyntaxError</c>.</param>
sealed record TestFile(
    string Path,
    string Source,
    IReadOnlyList<string> Flags,
    IReadOnlyList<string> Features,
    IReadOnlyList<string> Includes,
    string NegativePhase,
    string NegativeType)
{
    public bool HasFlag(string flag) => Flags.Contains(flag);

    /// <summary>The ways the test is run (INTERPRETING.md, "Strict Mode"): a module once; <c>raw</c>, <c>noStrict</c>
    /// and <c>onlyStrict</c> once, in their mode; any other script twice, sloppy and strict.</summary>
    public IEnumerable<Scenario> Scenarios()
    {
        if (HasFlag("module"))
            yield return Scenario.Module;
        else if (HasFlag("raw") || HasFlag("noStrict"))
            yield return Scenario.Sloppy;
        else if (HasFlag("onlyStrict"))
            yield return Scenario.Strict;
        else
        {
            yield return Scenario.Sloppy;
            yield return Scenario.Strict;
        }
    }

    /// <summary>The text the scenario runs: a strict script gets the directive prepended, as test262 asks.</summary>
    public string SourceFor(Scenario scenario) => scenario == Scenario.Strict ? "\"use strict\";\n" + Source : Source;

    public static TestFile Read(string path, string source) => Frontmatter.Parse(path, source);
}

enum Scenario { Sloppy, Strict, Module }

/// <summary>
/// The YAML subset test262's frontmatter uses, between <c>/*---</c> and <c>---*/</c>: top-level keys with a scalar, a flow
/// list (<c>[a, b]</c>), an indented block list (<c>- a</c>) or an indented map (<c>negative</c>'s <c>phase</c> and
/// <c>type</c>). Block scalars (<c>|</c>, <c>&gt;</c>: descriptions, info) are skipped.
/// </summary>
static class Frontmatter
{
    public static TestFile Parse(string path, string source)
    {
        var lists = new Dictionary<string, List<string>>();
        var negative = new Dictionary<string, string>();
        int start = source.IndexOf("/*---", StringComparison.Ordinal);
        int end = start < 0 ? -1 : source.IndexOf("---*/", start, StringComparison.Ordinal);
        if (end > start)
        {
            string key = null;
            string flow = null;
            foreach (string raw in source[(start + 5)..end].Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (flow is not null)
                {
                    flow += " " + line.Trim();
                    if (flow.Contains(']'))
                    {
                        lists[key] = FlowList(flow);
                        flow = null;
                    }
                    continue;
                }
                if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#'))
                    continue;
                bool indented = line[0] is ' ' or '\t';
                string text = line.Trim();
                if (!indented)
                {
                    int colon = text.IndexOf(':');
                    if (colon < 0)
                    {
                        key = null;
                        continue;
                    }
                    key = text[..colon].Trim();
                    string value = text[(colon + 1)..].Trim();
                    if (value.StartsWith('[') && !value.Contains(']'))
                        flow = value;
                    else if (value.StartsWith('['))
                        lists[key] = FlowList(value);
                    else if (value is "" or "|" or ">" or "|-" or ">-" or "|+" or ">+")
                        lists.TryAdd(key, []);
                    else if (key != "negative")
                        lists[key] = [Unquote(value)];
                }
                else if (key == "negative" && text.IndexOf(':') is int colon and > 0)
                    negative[text[..colon].Trim()] = Unquote(text[(colon + 1)..].Trim());
                else if (key is not null && text.StartsWith("- ", StringComparison.Ordinal) && lists.TryGetValue(key, out var list))
                    list.Add(Unquote(text[2..].Trim()));
            }
        }
        IReadOnlyList<string> Get(string name) => lists.TryGetValue(name, out var list) ? list : [];
        return new TestFile(path, source, Get("flags"), Get("features"), Get("includes"),
            negative.GetValueOrDefault("phase"), negative.GetValueOrDefault("type"));
    }

    static List<string> FlowList(string value) =>
        value.Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Unquote).ToList();

    static string Unquote(string value) =>
        value.Length >= 2 && (value[0] == '"' && value[^1] == '"' || value[0] == '\'' && value[^1] == '\'') ? value[1..^1] : value;
}
