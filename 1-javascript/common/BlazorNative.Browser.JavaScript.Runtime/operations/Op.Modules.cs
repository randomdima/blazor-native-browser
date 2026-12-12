namespace BlazorNative.Browser.JavaScript;

/// <summary>What module code and <c>import()</c> call.</summary>
public static partial class Op
{
    /// <summary>An import binding's value: the exporting module's binding, in its temporal dead zone until initialized.</summary>
    public static JsValue ReadImport(ImportCell cell)
    {
        var v = cell.Env[cell.Slot];
        return v.IsUninitialized ? throw JsException.ReferenceError($"Cannot access '{cell.Name}' before initialization") : v;
    }

    public static JsValue ImportMeta(ModuleCode referrer) => new(referrer.Record.ImportMeta());

    public static JsValue DynamicImport(JsValue specifier, JsValue options, ModuleCode referrer, Realm realm) =>
        ModuleRecord.DynamicImport(realm, referrer.BaseUrl, specifier, options);
}
