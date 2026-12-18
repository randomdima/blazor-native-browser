using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;
using BlazorNative.Layout;
using BlazorNative.Style;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// A CSS declaration block (CSSOM §6.6): an element's inline style, read from and written to its <c>style</c> attribute
/// through the engine's <see cref="InlineStyle"/> (Browser-Requirements WR26), or a computed style, read-only, through
/// <see cref="ComputedValues"/> (WR27). Shorthands stay as written (Tech-Debt W13).
/// </summary>
public sealed class CssStyleDeclarationNative : LegacyNative
{
    public Element Element { get; }
    public bool Computed { get; }

    public CssStyleDeclarationNative(Element element, bool computed)
    {
        Element = element;
        Computed = computed;
    }

    public override bool HasIndexedProperties => true;

    public List<InlineDeclaration> Declarations() => InlineStyle.Parse(Element.GetAttribute(KnownAtoms.Style), Element.Document.Atoms);

    public void Update(List<InlineDeclaration> list) => Mutations.SetAttribute(Element, KnownAtoms.Style, InlineStyle.Serialize(list));

    public override int Length => Computed ? ComputedNames.Length : Declarations().Count;

    public override bool TryGetIndexed(uint index, out JsValue value)
    {
        string name = Item(index);
        value = name == null ? default : new JsValue((object)name);
        return name != null;
    }

    public string Item(uint index)
    {
        if (Computed)
            return index < ComputedNames.Length ? ComputedNames[index] : null;
        List<InlineDeclaration> list = Declarations();
        return index < list.Count ? list[(int)index].Name : null;
    }

    internal static readonly string[] ComputedNames = ComputedValues.Names();

    public string Get(DomRealm dom, string property)
    {
        if (Computed)
            return property.StartsWith("--", StringComparison.Ordinal) ? CustomValue(property)
                : ResolvedValue(dom, property) ?? ComputedValues.Get(Element, property, dom.Host?.View?.DeviceScale ?? 1);
        foreach (InlineDeclaration d in Declarations())
        {
            if (d.Name == property)
                return d.Value;
        }
        return "";
    }

    /// <summary>
    /// A custom property's computed value as the engine's style holds it, trimmed of white space as browsers serialize it;
    /// empty when the element is not styled or the property is not set. The declaration's index does not list them.
    /// </summary>
    private string CustomValue(string property)
    {
        if (Element.CustomProperties is not { } custom)
            return "";
        int name = Element.Document.Atoms.Find(property);
        return name == AtomTable.None ? "" : custom.Get(name)?.Trim() ?? "";
    }

    /// <summary>
    /// The resolved value (CSSOM §9) of a property whose resolved value is its used value when the element is rendered:
    /// <c>width</c> and <c>height</c> (by <c>box-sizing</c>), <c>margin-*</c> and <c>padding-*</c>, in CSS px from the
    /// last layout; null for any other property, or an element with no box for it (not rendered, or <c>width</c> and
    /// <c>height</c> of a non-replaced inline), whose computed value is then given.
    /// </summary>
    private string ResolvedValue(DomRealm dom, string property)
    {
        if (property.Length < 5 || property[0] is not ('w' or 'h' or 'm' or 'p') || Geometry.LaidOutBox(dom, Element) is not (_, { } view))
            return null;
        view.EnsureLayout();
        if (view.Layout.BoxFor(Element) is not { } box)
            return null;
        bool borderBox = property is "width" or "height" && ComputedValues.Get(Element, "box-sizing", view.DeviceScale) == "border-box";
        int? units = property switch
        {
            "width" when box.Kind != BoxKind.Inline => borderBox ? box.Width : box.ContentWidth,
            "height" when box.Kind != BoxKind.Inline => borderBox ? box.Height : box.ContentHeight,
            "margin-top" => box.MarginTop,
            "margin-right" => box.MarginRight,
            "margin-bottom" => box.MarginBottom,
            "margin-left" => box.MarginLeft,
            "padding-top" => box.PaddingTop,
            "padding-right" => box.PaddingRight,
            "padding-bottom" => box.PaddingBottom,
            "padding-left" => box.PaddingLeft,
            _ => null,
        };
        if (units is not int u)
            return null;
        double px = u / (double)LayoutUnits.PerPixel / view.DeviceScale;
        return Math.Round(px, 4).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + "px";
    }

    public void Set(DomRealm dom, string property, string value, string priority)
    {
        if (Computed)
            throw DomError.Make(dom, "NoModificationAllowedError", "A computed style cannot be changed.");
        if (!property.StartsWith("--", StringComparison.Ordinal))
            property = Ascii.Lower(property);
        if (!InlineStyle.IsProperty(property))
            return;
        List<InlineDeclaration> list = Declarations();
        if (value.Length == 0)
        {
            if (list.RemoveAll(d => d.Name == property) > 0)
                Update(list);
            return;
        }
        bool important = priority.Length > 0;
        if (important && !string.Equals(priority, "important", StringComparison.OrdinalIgnoreCase) || !InlineStyle.IsValid(property, value, Element.Document.Atoms))
            return;
        InlineStyle.Set(list, new InlineDeclaration(property, value.Trim(), important));
        Update(list);
    }
}

public static class CSSStyleDeclarationImpl
{
    public static string get_cssText(DomRealm dom, CssStyleDeclarationNative self) => self.Computed ? "" : InlineStyle.Serialize(self.Declarations());

    public static void set_cssText(DomRealm dom, CssStyleDeclarationNative self, string value)
    {
        if (self.Computed)
            throw DomError.Make(dom, "NoModificationAllowedError", "A computed style cannot be changed.");
        self.Update(InlineStyle.Parse(value, self.Element.Document.Atoms));
    }

    public static uint get_length(DomRealm dom, CssStyleDeclarationNative self) => (uint)self.Length;
    public static string item(DomRealm dom, CssStyleDeclarationNative self, uint index) => self.Item(index) ?? "";
    public static string getPropertyValue(DomRealm dom, CssStyleDeclarationNative self, string property) => self.Get(dom, property.StartsWith("--", StringComparison.Ordinal) ? property : Ascii.Lower(property));

    public static string getPropertyPriority(DomRealm dom, CssStyleDeclarationNative self, string property)
        => !self.Computed && self.Declarations().Find(d => d.Name == Ascii.Lower(property)) is { Important: true } ? "important" : "";

    public static void setProperty(DomRealm dom, CssStyleDeclarationNative self, string property, string value, string priority) => self.Set(dom, property, value, priority);

    public static string removeProperty(DomRealm dom, CssStyleDeclarationNative self, string property)
    {
        string old = self.Get(dom, Ascii.Lower(property));
        self.Set(dom, property, "", "");
        return old;
    }
}

/// <summary>
/// CSSStyleProperties (CSSOM §6.7): an attribute per property the engine knows, in its dashed, camel-cased and (for
/// <c>-webkit-</c>) webkit-cased spellings, defined on the prototype when the realm is made.
/// </summary>
public static class CSSStylePropertiesImpl
{
    public static string get_cssFloat(DomRealm dom, CssStyleDeclarationNative self) => self.Get(dom, "float");
    public static void set_cssFloat(DomRealm dom, CssStyleDeclarationNative self, string value) => self.Set(dom, "float", value, "");

    internal static void Install(DomRealm dom)
    {
        JsObject proto = dom.Interfaces[InterfaceIds.CSSStyleProperties].Prototype;
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string name in CssStyleDeclarationNative.ComputedNames)
            names.Add(name);
        foreach (string name in Shorthands)
            names.Add(name);
        foreach (string property in names)
        {
            string camel = Camel(property);
            foreach (string spelling in property == camel ? [property] : (string[])[property, camel])
            {
                if (proto.HasOwnProperty(spelling))
                    continue;
                string css = property;
                Host.Attribute(dom, proto, spelling,
                    (t, _) => new JsValue((object)Self(t).Get(dom, css)),
                    (t, a) =>
                    {
                        Self(t).Set(dom, css, Idl.ToStringNullEmpty(Idl.Arg(a, 0)), "");
                        return JsValue.Undefined;
                    },
                    PropertyFlags.Enumerable | PropertyFlags.Configurable);
            }
        }
    }

    private static readonly string[] Shorthands =
    [
        "margin", "padding", "border", "border-top", "border-right", "border-bottom", "border-left", "border-width", "border-style",
        "border-color", "border-radius", "background", "font", "flex", "flex-flow", "overflow", "inset", "transition", "animation", "gap",
        "outline", "list-style", "place-items", "place-content", "grid-template", "text-decoration",
    ];

    private static CssStyleDeclarationNative Self(JsValue thisValue)
        => thisValue.O is PlatformObject { Native: CssStyleDeclarationNative d } ? d : throw JsException.TypeError("Illegal invocation: the receiver is not a CSSStyleProperties");

    private static string Camel(string property)
    {
        var text = new System.Text.StringBuilder();
        for (int i = 0; i < property.Length; i++)
        {
            if (property[i] == '-' && i + 1 < property.Length && i > 0)
                text.Append(char.ToUpperInvariant(property[++i]));
            else if (property[i] != '-')
                text.Append(property[i]);
        }
        return text.ToString();
    }
}

public static class ElementCSSInlineStyleImpl
{
    public static CssStyleDeclarationNative get_style(DomRealm dom, Element self) => Host.Make(dom, new CssStyleDeclarationNative(self, computed: false), InterfaceIds.CSSStyleProperties);
}
