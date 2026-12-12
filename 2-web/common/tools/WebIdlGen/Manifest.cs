namespace WebIdlGen;

/// <summary>An interface the manifest binds.</summary>
sealed class Bound
{
    public string Name;
    /// <summary>The C# type of the receiver's native object; <c>target</c> for any event target, <c>global</c> for the window.</summary>
    public string Native;
    public HashSet<string> Specs = [];
    /// <summary>Null: every member of <see cref="Specs"/>; otherwise these, with <c>reflect</c> and <c>handlers</c> for all of those kinds.</summary>
    public HashSet<string> Members;
    public HashSet<string> Skip = [];
    public int Id, Depth;

    public bool IsTarget => Native == "target";
    public bool IsGlobal => Native == "global";
}

/// <summary>
/// The hand-written manifest (Browser-Plan §3.7): which interfaces are bound, over which .NET types, from which specs,
/// with which members; the mixins' receiver types; reflection the specs state in prose.
/// </summary>
sealed class Manifest
{
    public readonly List<Bound> Interfaces = [];
    public readonly Dictionary<string, string> Mixins = new();
    public readonly Dictionary<string, string> Reflect = new();

    public static Manifest Load(string path)
    {
        var m = new Manifest();
        foreach (string raw in File.ReadAllLines(path))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#')
                continue;
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (parts[0])
            {
                case "reflect":
                    m.Reflect[parts[1]] = parts[2];
                    continue;
                case "mixin":
                    m.Mixins[parts[1]] = parts.Skip(2).First(p => p.StartsWith("native=", StringComparison.Ordinal))[7..];
                    continue;
                case "interface":
                    break;
                default:
                    throw new FormatException("manifest: " + line);
            }
            var b = new Bound { Name = parts[1] };
            foreach (string p in parts.Skip(2))
            {
                int eq = p.IndexOf('=');
                string key = eq < 0 ? p : p[..eq], value = eq < 0 ? "" : p[(eq + 1)..];
                List<string> list = [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries)];
                switch (key)
                {
                    case "native": b.Native = value; break;
                    case "specs": b.Specs.UnionWith(list); break;
                    case "members": b.Members = [.. list]; break;
                    case "skip": b.Skip.UnionWith(list); break;
                    default: throw new FormatException("manifest: " + p);
                }
            }
            m.Interfaces.Add(b);
        }
        return m;
    }
}
