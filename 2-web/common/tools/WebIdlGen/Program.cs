using System.Text.Json;
using WebIdlGen;

// WebIdlGen WEBREF_ED MANIFEST OUT_DIR [REPORT]: the DOM bindings (Browser-Plan §3.7, WP2) from webref's parsed Web IDL
// (ed/idlparsed) and HTML's element table (ed/elements/html.json), as the manifest asks; REPORT lists what was bound and
// what was skipped, and why.
if (args.Length < 3)
{
    Console.Error.WriteLine("usage: WebIdlGen WEBREF_ED MANIFEST OUT_DIR [REPORT]");
    return 2;
}
IdlModel model = IdlModel.Load(Path.Combine(args[0], "idlparsed"));
Manifest manifest = Manifest.Load(args[1]);
var emitter = new Emitter(model, manifest);
using (JsonDocument elements = JsonDocument.Parse(File.ReadAllText(Path.Combine(args[0], "elements", "html.json"))))
{
    foreach (JsonElement e in elements.RootElement.GetProperty("elements").EnumerateArray())
    {
        if (e.TryGetProperty("interface", out JsonElement i) && i.ValueKind == JsonValueKind.String)
            emitter.ElementInterfaces.Add((e.GetProperty("name").GetString(), i.GetString()));
    }
}
string report = emitter.Run(args[2]);
if (args.Length > 3)
    File.WriteAllText(args[3], "# The DOM bindings: what WebIdlGen bound and skipped\n\n" + report);
Console.WriteLine(report.Split('\n')[0]);
return 0;
