using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Scripting;

internal enum ScriptKind
{
    /// <summary>A data block, or a script never to run (an unknown type, a legacy <c>for</c>/<c>event</c> pair).</summary>
    None,
    Classic,
    Module,
    ImportMap,
}

/// <summary>A <c>script</c> element's attributes as "prepare the script element" (HTML §4.12.1.1) reads them.</summary>
internal static class ScriptElements
{
    /// <summary>The JavaScript MIME type essence matches (MIME Sniffing §4.6).</summary>
    private static readonly HashSet<string> JavaScriptTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "application/ecmascript", "application/javascript", "application/x-ecmascript", "application/x-javascript",
        "text/ecmascript", "text/javascript", "text/javascript1.0", "text/javascript1.1", "text/javascript1.2",
        "text/javascript1.3", "text/javascript1.4", "text/javascript1.5", "text/jscript", "text/livescript",
        "text/x-ecmascript", "text/x-javascript",
    };

    /// <summary>Steps 8–12: the script's type from <c>type</c>, else <c>language</c>; None for a data block or an unknown type.</summary>
    public static ScriptKind Kind(Element script)
    {
        string type = Attribute(script, "type");
        string language = Attribute(script, "language");
        string block;
        if (type == null ? string.IsNullOrEmpty(language) : type.Length == 0)
            block = "text/javascript";
        else if (type != null)
            block = type.Trim(' ', '\t', '\n', '\f', '\r');
        else
            block = "text/" + language;
        return JavaScriptTypes.Contains(block) ? ScriptKind.Classic
            : block.Equals("module", StringComparison.OrdinalIgnoreCase) ? ScriptKind.Module
            : block.Equals("importmap", StringComparison.OrdinalIgnoreCase) ? ScriptKind.ImportMap
            : ScriptKind.None;
    }

    /// <summary>
    /// Steps 18 and 20, after the script is marked already started: a classic script with <c>nomodule</c> (a fallback for
    /// browsers without modules, which this one is not), or with a legacy <c>for</c>/<c>event</c> pair other than the window's load.
    /// </summary>
    public static bool Skipped(Element script, ScriptKind kind)
    {
        if (kind != ScriptKind.Classic)
            return false;
        if (Has(script, "nomodule"))
            return true;
        if (Attribute(script, "for") is not { } forValue || Attribute(script, "event") is not { } eventValue)
            return false;
        string target = forValue.Trim(' ', '\t', '\n', '\f', '\r');
        string name = eventValue.Trim(' ', '\t', '\n', '\f', '\r');
        return !target.Equals("window", StringComparison.OrdinalIgnoreCase) || !(name.Equals("onload", StringComparison.OrdinalIgnoreCase) || name.Equals("onload()", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>An attribute's value by name; null when absent. Names the document never interned are absent.</summary>
    public static string Attribute(Element element, string name)
    {
        int atom = element.Document.Atoms.Find(name);
        return atom == BlazorNative.AtomTable.None ? null : element.GetAttribute(atom);
    }

    public static bool Has(Element element, string name) => Attribute(element, name) != null;
}
