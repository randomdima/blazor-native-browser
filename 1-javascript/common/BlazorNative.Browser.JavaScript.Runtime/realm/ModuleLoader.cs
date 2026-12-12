namespace BlazorNative.Browser.JavaScript;

/// <summary>The kinds of module ES2025 knows: JavaScript, and JSON by the <c>type</c> import attribute.</summary>
public enum ModuleType : byte { JavaScript, Json }

/// <summary>
/// The host's side of module loading (HostLoadImportedModule, ECMA-262 §16.2.1.10): resolving a specifier, and fetching
/// the source of a module not yet in the realm's module map. The browser's network layer implements it (WP); the engine
/// fetches nothing itself.
/// </summary>
public interface IModuleLoader
{
    /// <summary>The absolute URL <paramref name="specifier"/> names, from <paramref name="referrerUrl"/> (the importing
    /// module's URL, or a script's base URL, possibly null); a JavaScript error thrown here fails the import.</summary>
    string Resolve(string specifier, string referrerUrl);

    /// <summary>Fetches <paramref name="url"/>'s source. Exactly one callback is called, now or later; later only on the
    /// realm's agent, through its job queue, so a module never loads on another thread.</summary>
    void Fetch(string url, ModuleType type, Action<string> loaded, Action<JsValue> failed);

    /// <summary>HostGetImportMetaProperties: the properties <c>import.meta</c> of <paramref name="module"/> starts with.</summary>
    void InitializeImportMeta(JsObject meta, ModuleRecord module) => meta.CreateDataProperty("url", module.Url);
}

/// <summary>A ModuleRequest: a specifier with its import attributes, here only <c>type</c>.</summary>
public sealed record ModuleRequest(string Specifier, ModuleType Type);

/// <summary>An ImportEntry: <see cref="ImportName"/> null for a namespace import (<c>import * as x</c>).</summary>
public sealed record ImportEntry(ModuleRequest Request, string ImportName, ImportCell Cell);

/// <summary>An ExportEntry: a local export has <see cref="LocalSlot"/>; an indirect one a request and an import name
/// (null for <c>export * as x from</c>); a star export (<c>export * from</c>) only a request.</summary>
public sealed record ExportEntry(string ExportName, ModuleRequest Request, string ImportName, int LocalSlot);

/// <summary>Where an import binding reads: the exporting module's environment and slot, set when its module links.</summary>
public sealed class ImportCell
{
    public JsValue[] Env;
    public int Slot;
    public readonly string Name;

    public ImportCell(string name) => Name = name;
}

/// <summary>A module environment's slot as the compiler laid it out: how InitializeEnvironment fills it.</summary>
public enum ModuleSlotKind : byte { Var, Lexical, Function, Namespace }

/// <summary>What the compiler gives the runtime for a source text module.</summary>
public sealed class ModuleCode
{
    public FunctionCode Body;
    public int EnvironmentSize;
    public readonly List<(int Slot, ModuleSlotKind Kind, FunctionCode Function, string Name)> Slots = [];
    public readonly List<ModuleRequest> RequestedModules = [];
    public readonly List<ImportEntry> Imports = [];
    /// <summary>Namespace imports: the slot their namespace object goes in.</summary>
    public readonly List<(ModuleRequest Request, int Slot)> NamespaceImports = [];
    public readonly List<ExportEntry> LocalExports = [];
    public readonly List<ExportEntry> IndirectExports = [];
    public readonly List<ExportEntry> StarExports = [];
    public bool HasTopLevelAwait;
    /// <summary>The record made of this code: what <c>import.meta</c> and <c>import()</c> in it refer to.</summary>
    public ModuleRecord Record;
    /// <summary>The URL <c>import()</c> resolves against in a script (or the module's URL).</summary>
    public string BaseUrl;
}
