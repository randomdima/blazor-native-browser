#!/usr/bin/env -S dotnet run --file
// The Unicode tables of the regular expression engine (Browser-Plan.md §3.6), generated from the Unicode Character
// Database at build time: case canonicalization (non-u Canonicalize, simple case folding), the property escapes'
// sets (General_Category, Script, Script_Extensions, ECMA-262's binary properties), v-mode's properties of strings, and
// the Word_Break and Sentence_Break properties Intl.Segmenter's UAX #29 rules read.
// The data is the Unicode License v3's (https://www.unicode.org/license.txt), fetched by
// BlazorNative.Browser.JavaScript.RegExp.csproj into build/deps/ucd-VERSION/.
//
//   ucd-tables.cs UCD-DIR OUT-FILE
//
// The output (BinaryWriter, read by UnicodeTables.cs): a header, the case maps, the code point sets as delta-coded
// ranges, the names that reach each set, the string properties, and the enumerated break properties (value names,
// then delta-coded ranges with a value index each; unlisted code points are the first value, Other).
using System.Globalization;
using System.Text;

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: ucd-tables.cs UCD-DIR OUT-FILE");
    return 2;
}
string ucd = args[0];
const int MaxCodePoint = 0x10FFFF;

string version = File.ReadLines(Path.Combine(ucd, "DerivedCoreProperties.txt")).First().TrimStart('#', ' ').Replace("DerivedCoreProperties-", "").Replace(".txt", "");

// ECMA-262 §22.2.2.9's table of binary properties: each name and its alias, no others (not every alias of
// PropertyAliases.txt is valid in a pattern).
(string Name, string Alias)[] binary =
[
    ("ASCII", null), ("ASCII_Hex_Digit", "AHex"), ("Alphabetic", "Alpha"), ("Any", null), ("Assigned", null),
    ("Bidi_Control", "Bidi_C"), ("Bidi_Mirrored", "Bidi_M"), ("Case_Ignorable", "CI"), ("Cased", null),
    ("Changes_When_Casefolded", "CWCF"), ("Changes_When_Casemapped", "CWCM"), ("Changes_When_Lowercased", "CWL"),
    ("Changes_When_NFKC_Casefolded", "CWKCF"), ("Changes_When_Titlecased", "CWT"), ("Changes_When_Uppercased", "CWU"),
    ("Dash", null), ("Default_Ignorable_Code_Point", "DI"), ("Deprecated", "Dep"), ("Diacritic", "Dia"), ("Emoji", null),
    ("Emoji_Component", "EComp"), ("Emoji_Modifier", "EMod"), ("Emoji_Modifier_Base", "EBase"),
    ("Emoji_Presentation", "EPres"), ("Extended_Pictographic", "ExtPict"), ("Extender", "Ext"),
    ("Grapheme_Base", "Gr_Base"), ("Grapheme_Extend", "Gr_Ext"), ("Hex_Digit", "Hex"), ("IDS_Binary_Operator", "IDSB"),
    ("IDS_Trinary_Operator", "IDST"), ("ID_Continue", "IDC"), ("ID_Start", "IDS"), ("Ideographic", "Ideo"),
    ("Join_Control", "Join_C"), ("Logical_Order_Exception", "LOE"), ("Lowercase", "Lower"), ("Math", null),
    ("Noncharacter_Code_Point", "NChar"), ("Pattern_Syntax", "Pat_Syn"), ("Pattern_White_Space", "Pat_WS"),
    ("Quotation_Mark", "QMark"), ("Radical", null), ("Regional_Indicator", "RI"), ("Sentence_Terminal", "STerm"),
    ("Soft_Dotted", "SD"), ("Terminal_Punctuation", "Term"), ("Unified_Ideograph", "UIdeo"), ("Uppercase", "Upper"),
    ("Variation_Selector", "VS"), ("White_Space", "space"), ("XID_Continue", "XIDC"), ("XID_Start", "XIDS"),
];

var sets = new Dictionary<string, List<(int Lo, int Hi)>>(StringComparer.Ordinal);
void AddRange(string key, int lo, int hi) => (sets.TryGetValue(key, out var l) ? l : sets[key] = []).Add((lo, hi));

// Reads a "RANGE ; VALUE [; …] # comment" file, VALUE as the key's suffix.
void ReadRanges(string file, Func<string, string> key)
{
    foreach (string raw in File.ReadLines(Path.Combine(ucd, file)))
    {
        string line = raw.Split('#')[0].Trim();
        if (line.Length == 0)
            continue;
        string[] fields = line.Split(';', StringSplitOptions.TrimEntries);
        var (lo, hi) = ParseRange(fields[0]);
        if (key(fields[1]) is string k)
            AddRange(k, lo, hi);
    }
}

var binaryNames = binary.Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
string Binary(string name) => binaryNames.Contains(name) ? "bin:" + name : null;
ReadRanges("PropList.txt", Binary);
ReadRanges("DerivedCoreProperties.txt", Binary);
ReadRanges("extracted/DerivedBinaryProperties.txt", Binary);
ReadRanges("DerivedNormalizationProps.txt", Binary);
ReadRanges("emoji/emoji-data.txt", Binary);
ReadRanges("extracted/DerivedGeneralCategory.txt", gc => "gc:" + gc);
ReadRanges("Scripts.txt", sc => "sc:" + sc);
AddRange("bin:Any", 0, MaxCodePoint);
AddRange("bin:ASCII", 0, 0x7F);

// Each script by its short name, with every name of it (the short one first, then the long one Scripts.txt uses).
var scriptAliases = new Dictionary<string, string[]>(StringComparer.Ordinal);
var gcAliases = new Dictionary<string, string[]>(StringComparer.Ordinal);
foreach (string raw in File.ReadLines(Path.Combine(ucd, "PropertyValueAliases.txt")))
{
    string line = raw.Split('#')[0].Trim();
    string[] f = line.Split(';', StringSplitOptions.TrimEntries);
    if (f.Length < 3)
        continue;
    if (f[0] == "sc")
        scriptAliases[f[1]] = f[1..];
    else if (f[0] == "gc")
        gcAliases[f[1]] = f[1..];
}

// The grouped General_Category values (PropertyValueAliases.txt gives them as comments).
var groups = new Dictionary<string, string[]>
{
    ["C"] = ["Cc", "Cf", "Cn", "Co", "Cs"], ["L"] = ["Ll", "Lm", "Lo", "Lt", "Lu"], ["LC"] = ["Ll", "Lt", "Lu"],
    ["M"] = ["Mc", "Me", "Mn"], ["N"] = ["Nd", "Nl", "No"], ["P"] = ["Pc", "Pd", "Pe", "Pf", "Pi", "Po", "Ps"],
    ["S"] = ["Sc", "Sk", "Sm", "So"], ["Z"] = ["Zl", "Zp", "Zs"],
};
foreach (var (group, members) in groups)
    foreach (string m in members)
        foreach (var r in sets["gc:" + m])
            AddRange("gc:" + group, r.Lo, r.Hi);
// Assigned: everything not Cn (DerivedGeneralCategory lists Cn explicitly).
foreach (var r in Complement(Normalize(sets["gc:Cn"])))
    AddRange("bin:Assigned", r.Lo, r.Hi);

// Scripts.txt names scripts by their long names; the sets are keyed by the short one.
foreach (string key in sets.Keys.Where(k => k.StartsWith("sc:")).ToList())
{
    string longName = key[3..];
    string shortName = scriptAliases.First(p => p.Value[1] == longName).Key;
    if (shortName != longName)
    {
        sets["sc:" + shortName] = sets[key];
        sets.Remove(key);
    }
}

// Script_Extensions: the listed code points' sets of scripts; every other code point has its Script.
var scriptOf = new int[MaxCodePoint + 1];
var scriptNames = sets.Keys.Where(k => k.StartsWith("sc:")).Select(k => k[3..]).Order(StringComparer.Ordinal).ToList();
foreach (string name in scriptAliases.Keys)
    if (!scriptNames.Contains(name))
        scriptNames.Add(name);
Array.Fill(scriptOf, -1);
for (int i = 0; i < scriptNames.Count; i++)
    if (sets.TryGetValue("sc:" + scriptNames[i], out var ranges))
        foreach (var (lo, hi) in ranges)
            Array.Fill(scriptOf, i, lo, hi - lo + 1);
var extensions = new Dictionary<int, string[]>();
foreach (string raw in File.ReadLines(Path.Combine(ucd, "ScriptExtensions.txt")))
{
    string line = raw.Split('#')[0].Trim();
    if (line.Length == 0)
        continue;
    string[] f = line.Split(';', StringSplitOptions.TrimEntries);
    var (lo, hi) = ParseRange(f[0]);
    for (int c = lo; c <= hi; c++)
        extensions[c] = f[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
for (int c = 0; c <= MaxCodePoint; c++)
{
    if (extensions.TryGetValue(c, out var list))
        foreach (string s in list)
            AddRange("scx:" + s, c, c);
    else if (scriptOf[c] >= 0)
        AddRange("scx:" + scriptNames[scriptOf[c]], c, c);
    else
    {
        // Unknown is Scripts.txt's @missing value: no line lists it.
        AddRange("sc:Zzzz", c, c);
        AddRange("scx:Zzzz", c, c);
    }
}

// Every name a pattern may use, to its set's key: \p{NAME} (General_Category values and binary properties),
// \p{General_Category=…}/\p{gc=…}, \p{Script=…}/\p{sc=…}, \p{Script_Extensions=…}/\p{scx=…}.
var names = new SortedDictionary<string, string>(StringComparer.Ordinal);
foreach (var (value, aliases) in gcAliases)
    foreach (string alias in aliases)
        names["gc:" + alias] = "gc:" + value;
foreach (var (name, alias) in binary)
{
    names["bin:" + name] = "bin:" + name;
    if (alias is not null)
        names["bin:" + alias] = "bin:" + name;
}
foreach (var (value, aliases) in scriptAliases)
    foreach (string alias in aliases)
    {
        names["sc:" + alias] = "sc:" + value;
        names["scx:" + alias] = "scx:" + value;
    }
foreach (string key in names.Values.Distinct().ToList())
    if (!sets.ContainsKey(key))
        sets[key] = [];

// Properties of strings (ECMA-262 §22.2.2.9's table; UTS #51 ED-27 for RGI_Emoji).
var stringProps = new SortedDictionary<string, List<int[]>>(StringComparer.Ordinal);
foreach (string file in new[] { "emoji-sequences.txt", "emoji-zwj-sequences.txt" })
    foreach (string raw in File.ReadLines(Path.Combine(ucd, "emoji", file)))
    {
        string line = raw.Split('#')[0].Trim();
        if (line.Length == 0)
            continue;
        string[] f = line.Split(';', StringSplitOptions.TrimEntries);
        var list = stringProps.TryGetValue(f[1], out var l) ? l : stringProps[f[1]] = [];
        if (f[0].Contains(".."))
        {
            var (lo, hi) = ParseRange(f[0]);
            for (int c = lo; c <= hi; c++)
                list.Add([c]);
        }
        else
            list.Add(f[0].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Hex).ToArray());
    }
stringProps["RGI_Emoji"] = stringProps.Values.SelectMany(v => v).ToList();

// Case: non-u Canonicalize (ECMA-262 §22.2.2.7.3: toUppercase by full mapping, kept only when one code unit and not
// non-ASCII to ASCII) and simple case folding (CaseFolding.txt, statuses C and S).
var simpleUpper = new Dictionary<int, int>();
foreach (string raw in File.ReadLines(Path.Combine(ucd, "UnicodeData.txt")))
{
    string[] f = raw.Split(';');
    if (f[12].Length > 0)
        simpleUpper[Hex(f[0])] = Hex(f[12]);
}
var fullUpper = new Dictionary<int, int[]>();
foreach (string raw in File.ReadLines(Path.Combine(ucd, "SpecialCasing.txt")))
{
    string line = raw.Split('#')[0].Trim();
    if (line.Length == 0)
        continue;
    string[] f = line.Split(';', StringSplitOptions.TrimEntries);
    if (f.Length > 5 && f[4].Length > 0)
        continue;
    fullUpper[Hex(f[0])] = f[3].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Hex).ToArray();
}
var canonicalize = new List<(int, int)>();
for (int ch = 0; ch <= 0xFFFF; ch++)
{
    int[] upper = fullUpper.TryGetValue(ch, out var u) ? u : simpleUpper.TryGetValue(ch, out int s) ? [s] : [ch];
    if (upper.Length != 1 || upper[0] > 0xFFFF)
        continue;
    int cu = upper[0];
    if (ch >= 128 && cu < 128 || cu == ch)
        continue;
    canonicalize.Add((ch, cu));
}
var folding = new List<(int, int)>();
foreach (string raw in File.ReadLines(Path.Combine(ucd, "CaseFolding.txt")))
{
    string line = raw.Split('#')[0].Trim();
    if (line.Length == 0)
        continue;
    string[] f = line.Split(';', StringSplitOptions.TrimEntries);
    if (f[1] is "C" or "S")
        folding.Add((Hex(f[0]), Hex(f[2])));
}

// The break properties, values in the order of UnicodeBreaks' enums (Other first, the @missing value).
(string Name, string File, string[] Values)[] breakProperties =
[
    ("Word_Break", "auxiliary/WordBreakProperty.txt", ["Other", "CR", "LF", "Newline", "Extend", "ZWJ", "Regional_Indicator", "Format",
        "Katakana", "Hebrew_Letter", "ALetter", "Single_Quote", "Double_Quote", "MidNumLet", "MidLetter", "MidNum", "Numeric",
        "ExtendNumLet", "WSegSpace"]),
    ("Sentence_Break", "auxiliary/SentenceBreakProperty.txt", ["Other", "CR", "LF", "Extend", "Sep", "Format", "Sp", "Lower", "Upper",
        "OLetter", "Numeric", "ATerm", "SContinue", "STerm", "Close"]),
];

using (var w = new BinaryWriter(File.Create(args[1]), Encoding.UTF8))
{
    w.Write("JSUCD2");
    w.Write(version);
    WritePairs(w, canonicalize);
    WritePairs(w, folding);
    var keys = sets.Keys.Order(StringComparer.Ordinal).ToList();
    var index = keys.Select((k, i) => (k, i)).ToDictionary(p => p.k, p => p.i, StringComparer.Ordinal);
    w.Write7BitEncodedInt(keys.Count);
    foreach (string key in keys)
    {
        var ranges = Normalize(sets[key]);
        w.Write(key);
        w.Write7BitEncodedInt(ranges.Count);
        int previous = 0;
        foreach (var (lo, hi) in ranges)
        {
            w.Write7BitEncodedInt(lo - previous);
            w.Write7BitEncodedInt(hi - lo);
            previous = hi;
        }
    }
    w.Write7BitEncodedInt(names.Count);
    foreach (var (name, key) in names)
    {
        w.Write(name);
        w.Write7BitEncodedInt(index[key]);
    }
    w.Write7BitEncodedInt(stringProps.Count);
    foreach (var (name, list) in stringProps)
    {
        w.Write(name);
        w.Write7BitEncodedInt(list.Count);
        foreach (int[] seq in list)
        {
            w.Write7BitEncodedInt(seq.Length);
            foreach (int c in seq)
                w.Write7BitEncodedInt(c);
        }
    }
    w.Write7BitEncodedInt(breakProperties.Length);
    foreach (var (name, file, values) in breakProperties)
    {
        var listed = new List<(int Lo, int Hi, int Value)>();
        foreach (string raw in File.ReadLines(Path.Combine(ucd, file)))
        {
            string line = raw.Split('#')[0].Trim();
            if (line.Length == 0)
                continue;
            string[] f = line.Split(';', StringSplitOptions.TrimEntries);
            var (lo, hi) = ParseRange(f[0]);
            int value = Array.IndexOf(values, f[1]);
            if (value < 0)
                throw new InvalidDataException($"{file}: unknown {name} value {f[1]}");
            listed.Add((lo, hi, value));
        }
        listed.Sort((a, b) => a.Lo.CompareTo(b.Lo));
        w.Write(name);
        w.Write7BitEncodedInt(values.Length);
        foreach (string value in values)
            w.Write(value);
        w.Write7BitEncodedInt(listed.Count);
        int previous = 0;
        foreach (var (lo, hi, value) in listed)
        {
            w.Write7BitEncodedInt(lo - previous);
            w.Write7BitEncodedInt(hi - lo);
            w.Write7BitEncodedInt(value);
            previous = hi;
        }
    }
}
Console.WriteLine($"ucd-tables: Unicode {version}, {sets.Count} sets, {names.Count} names, {stringProps.Count} string properties, {canonicalize.Count} canonicalizations, {folding.Count} foldings -> {args[1]} ({new FileInfo(args[1]).Length / 1024} KiB)");
return 0;

static int Hex(string s) => int.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

static (int, int) ParseRange(string s)
{
    int dots = s.IndexOf("..", StringComparison.Ordinal);
    return dots < 0 ? (Hex(s), Hex(s)) : (Hex(s[..dots]), Hex(s[(dots + 2)..]));
}

static List<(int Lo, int Hi)> Normalize(List<(int Lo, int Hi)> ranges)
{
    var result = new List<(int Lo, int Hi)>();
    foreach (var (lo, hi) in ranges.OrderBy(r => r.Lo))
    {
        if (result.Count > 0 && lo <= result[^1].Hi + 1)
            result[^1] = (result[^1].Lo, Math.Max(result[^1].Hi, hi));
        else
            result.Add((lo, hi));
    }
    return result;
}

static List<(int Lo, int Hi)> Complement(List<(int Lo, int Hi)> ranges)
{
    var result = new List<(int, int)>();
    int next = 0;
    foreach (var (lo, hi) in ranges)
    {
        if (lo > next)
            result.Add((next, lo - 1));
        next = hi + 1;
    }
    if (next <= MaxCodePoint)
        result.Add((next, MaxCodePoint));
    return result;
}

static void WritePairs(BinaryWriter w, List<(int, int)> pairs)
{
    w.Write7BitEncodedInt(pairs.Count);
    foreach (var (a, b) in pairs)
    {
        w.Write7BitEncodedInt(a);
        w.Write7BitEncodedInt(b);
    }
}
