namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// An array or object literal made only of constants (numbers, strings, booleans, <c>null</c>, <c>undefined</c>, holes,
/// and such literals nested), kept as data and copied at each evaluation (<see cref="Op.FromTemplate"/>) instead of
/// emitted element by element (Tech-Debt J42): a page's large data literals (a 580 KB object of a page's state, a 164 KB
/// array of numbers) were methods of 635–790 KB of IL, compiled by the JIT in 0.2–0.4 s on the page's thread.
/// </summary>
public sealed class LiteralTemplate
{
    /// <summary>An object's keys in source order; null for an array.</summary>
    public readonly string[] Keys;
    /// <summary>The elements' or properties' values in order; a nested literal's entry is ignored.</summary>
    public readonly JsValue[] Values;
    /// <summary>The nested literals by position (null entries for constants); null when there are none.</summary>
    public readonly LiteralTemplate[] Nested;
    internal readonly AllocationSite Site;
    /// <summary>An object's shape once all its keys are added, each one a slot in order: later copies take it at once.</summary>
    internal Shape Final;

    public LiteralTemplate(Realm realm, string[] keys, JsValue[] values, LiteralTemplate[] nested)
    {
        Keys = keys;
        Values = values;
        Nested = nested;
        if (keys is not null)
            Site = new AllocationSite(realm, keys.Length);
    }
}

public static partial class Op
{
    /// <summary>A fresh copy of a literal of constants: what its source would make, property by property.</summary>
    public static JsValue FromTemplate(LiteralTemplate template, Realm realm)
    {
        var values = template.Values;
        var nested = template.Nested;
        if (template.Keys is null)
        {
            var items = new JsValue[values.Length];
            values.CopyTo(items, 0);
            if (nested is not null)
                for (int i = 0; i < nested.Length; i++)
                    if (nested[i] is { } n)
                        items[i] = FromTemplate(n, realm);
            return new JsValue(realm.NewArray(items));
        }
        var o = PresetObjects.Create(template.Site.Root);
        var keys = template.Keys;
        if (template.Final is { } final)
        {
            if (keys.Length > 0)
                o.EnsureSlot(keys.Length - 1, final.InlineCapacity);
            for (int i = 0; i < values.Length; i++)
                SlotOf(o, final, i) = nested?[i] is { } n ? FromTemplate(n, realm) : values[i];
            o.Shape = final;
            return new JsValue(o);
        }
        for (int i = 0; i < keys.Length; i++)
            o.CreateDataProperty(keys[i], nested?[i] is { } n ? FromTemplate(n, realm) : values[i]);
        // Duplicate keys, or keys that are array indexes, are not a slot each: such a literal keeps the general path.
        if (o.Shape is { Kind: ShapeKind.Shared } shape && shape.Count == keys.Length)
            template.Final = shape;
        return new JsValue(o);
    }
}
