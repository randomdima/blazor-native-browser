using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// The form-associated element model (HTML §4.10.2, §4.10.17): the categories, the form owner, disabledness and a
/// form's listed elements, all read from the tree as asked (nothing is kept as elements move: the parser's form element
/// pointer is not modelled, so a control the parser placed outside its form by error recovery has no owner).
/// </summary>
public static class Forms
{
    /// <summary>An HTML element's local name, or null for any other namespace.</summary>
    public static string Local(Element e) => e.Namespace == ElementNamespace.Html ? e.Document.Atoms.Name(e.Tag) : null;

    public static bool Is(Element e, string local) => e.Namespace == ElementNamespace.Html && e.Document.Atoms.Name(e.Tag) == local;

    /// <summary>Listed (§4.10.2): what a form's <c>elements</c> lists.</summary>
    public static bool IsListed(Element e) => Local(e) is "button" or "fieldset" or "input" or "object" or "output" or "select" or "textarea";

    /// <summary>Submittable: what the entry list is built from.</summary>
    public static bool IsSubmittable(Element e) => Local(e) is "button" or "input" or "select" or "textarea";

    /// <summary>Resettable: what a form's reset resets.</summary>
    public static bool IsResettable(Element e) => Local(e) is "input" or "output" or "select" or "textarea";

    public static bool IsImageButton(Element e) => e.Tag == KnownAtoms.Input && FormControlsImpl.InputType(e) == "image";

    /// <summary>Labelable (§4.10.2).</summary>
    public static bool IsLabelable(Element e) => Local(e) switch
    {
        "button" or "meter" or "output" or "progress" or "select" or "textarea" => true,
        "input" => FormControlsImpl.InputType(e) != "hidden",
        _ => false,
    };

    /// <summary>
    /// The form owner (§4.10.17.3): for a listed element with a <c>form</c> attribute, the form that id names in its tree
    /// (none when it names something else); otherwise the nearest form ancestor.
    /// </summary>
    public static Element Owner(Element e)
    {
        if (IsListed(e) && e.GetAttribute("form") is { } id)
        {
            if (!e.IsConnected)
                return null;
            return e.Document.GetElementById(id) is { } named && IsForm(named) ? named : null;
        }
        for (ParentNode p = e.Parent; p is Element a; p = a.Parent)
        {
            if (IsForm(a))
                return a;
        }
        return null;
    }

    public static bool IsForm(Element e) => e.Tag == KnownAtoms.Form && e.Namespace == ElementNamespace.Html;

    /// <summary>
    /// Actually disabled (§4.10.18.5): its own <c>disabled</c>, or inside a disabled fieldset other than in that
    /// fieldset's first <c>legend</c>; an option in a disabled optgroup.
    /// </summary>
    public static bool IsDisabled(Element e)
    {
        string local = Local(e);
        if (local is "option")
            return e.GetAttribute(KnownAtoms.Disabled) != null || e.Parent is Element { Tag: KnownAtoms.Optgroup } g && g.GetAttribute(KnownAtoms.Disabled) != null;
        if (local is "optgroup")
            return e.GetAttribute(KnownAtoms.Disabled) != null;
        if (local is not ("button" or "input" or "select" or "textarea" or "fieldset"))
            return false;
        if (e.GetAttribute(KnownAtoms.Disabled) != null)
            return true;
        Node child = e;
        for (ParentNode p = e.Parent; p is Element a; child = a, p = a.Parent)
        {
            if (Is(a, "fieldset") && a.GetAttribute(KnownAtoms.Disabled) != null && !(child is Element c && c == FirstLegend(a)))
                return true;
        }
        return false;
    }

    public static Element FirstLegend(Element fieldset)
    {
        for (Element c = fieldset.FirstElementChild; c != null; c = c.NextElementSibling)
        {
            if (Is(c, "legend"))
                return c;
        }
        return null;
    }

    /// <summary>The root a form's elements are found under: the document when it is in one, else the form's own tree.</summary>
    internal static ParentNode RootOf(Element form) => form.IsConnected ? form.Document : (ParentNode)Tree.Root(form);

    /// <summary>A form's listed elements in tree order, image buttons left out with <paramref name="images"/> false (<c>elements</c>).</summary>
    public static List<Element> ListedOf(Element form, bool images = true)
    {
        var list = new List<Element>();
        ParentNode root = RootOf(form);
        for (Element e = SelectorQuery.Next(root, root); e != null; e = SelectorQuery.Next(e, root))
        {
            if (IsListed(e) && (images || !IsImageButton(e)) && Owner(e) == form)
                list.Add(e);
        }
        return list;
    }

    /// <summary>The <c>label</c>s whose labeled control is <paramref name="control"/>, in tree order (§4.10.4).</summary>
    public static List<Element> LabelsOf(DomRealm dom, Element control)
    {
        var labels = new List<Element>();
        if (!IsLabelable(control))
            return labels;
        ParentNode root = control.IsConnected ? control.Document : (ParentNode)Tree.Root(control);
        for (Element e = SelectorQuery.Next(root, root); e != null; e = SelectorQuery.Next(e, root))
        {
            if (e.Tag == KnownAtoms.Label && e.Namespace == ElementNamespace.Html && HTMLLabelElementImpl.get_control(dom, e) == control)
                labels.Add(e);
        }
        return labels;
    }

    internal static NodeListNative Labels(DomRealm dom, Element control)
        => IsLabelable(control) ? Host.Make(dom, new StaticNodeList(LabelsOf(dom, control)), InterfaceIds.NodeList) : null;

    /// <summary>A form's <c>elements</c>, or a fieldset's.</summary>
    internal static FormControlsNative Elements(DomRealm dom, Element owner)
    {
        Func<Element, bool> filter = IsForm(owner)
            ? e => IsListed(e) && !IsImageButton(e) && Owner(e) == owner
            : e => IsListed(e) && Tree.IsInclusiveAncestor(owner, e) && e != owner;
        return Host.Make(dom, new FormControlsNative(owner, filter), InterfaceIds.HTMLFormControlsCollection);
    }

    /// <summary>The names an element is found by in a form's collections: its id and its name.</summary>
    internal static bool HasName(Element e, string name) => name.Length > 0 && (e.GetAttribute(KnownAtoms.Id) == name || e.GetAttribute(KnownAtoms.Name) == name);
}

/// <summary>An <c>HTMLFormControlsCollection</c> (§2.6.2.2): a form's or fieldset's listed elements, a name shared by several giving a <c>RadioNodeList</c>.</summary>
public sealed class FormControlsNative : HtmlCollectionNative
{
    private readonly Element _owner;
    private readonly Dictionary<string, RadioNodeListNative> _lists = new Dictionary<string, RadioNodeListNative>(StringComparer.Ordinal);

    public FormControlsNative(Element owner, Func<Element, bool> filter) : base(Forms.IsForm(owner) ? Forms.RootOf(owner) : owner, filter, false)
        => _owner = owner;

    /// <summary>namedItem (§2.6.2.2): null, the one element of the name, or a live RadioNodeList of them, the same object each time.</summary>
    public object NamedOrList(DomRealm dom, string name)
    {
        if (name.Length == 0)
            return null;
        Element first = null;
        int count = 0;
        for (uint i = 0; Item(i) is { } e; i++)
        {
            if (Forms.HasName(e, name) && count++ == 0)
                first = e;
        }
        if (count <= 1)
            return first;
        if (!_lists.TryGetValue(name, out RadioNodeListNative list))
            _lists[name] = list = Host.Make(dom, new RadioNodeListNative(this, name), InterfaceIds.RadioNodeList);
        return list;
    }

    public override bool TryGetNamed(string name, out JsValue value)
    {
        value = NamedOrList(Wrapper.Info.Dom, name) switch
        {
            Element e => Host.Wrap(Wrapper.Info.Dom, e),
            RadioNodeListNative list => new JsValue(list.Wrapper),
            _ => default,
        };
        return value.O != null;
    }
}

/// <summary>A <c>RadioNodeList</c> (§2.6.2.3): the elements of a collection with one name, live; its value is its checked radio button's.</summary>
public sealed class RadioNodeListNative(FormControlsNative collection, string name) : NodeListNative
{
    private List<Element> Items()
    {
        var items = new List<Element>();
        for (uint i = 0; collection.Item(i) is { } e; i++)
        {
            if (Forms.HasName(e, name))
                items.Add(e);
        }
        return items;
    }

    public override int Length => Items().Count;
    public override Node Item(int index) => Items() is var items && (uint)index < (uint)items.Count ? items[index] : null;

    internal IEnumerable<Element> Radios() => Items().Where(e => e.Tag == KnownAtoms.Input && FormControlsImpl.InputType(e) == "radio");
}

public static class RadioNodeListImpl
{
    public static string get_value(DomRealm dom, RadioNodeListNative self)
        => self.Radios().FirstOrDefault(e => FormControl.Of(e)?.Checked == true) is { } r ? r.GetAttribute(KnownAtoms.Value) ?? "on" : "";

    public static void set_value(DomRealm dom, RadioNodeListNative self, string value)
    {
        if (self.Radios().FirstOrDefault(e => (e.GetAttribute(KnownAtoms.Value) ?? "on") == value) is { } r && FormControl.Of(r) is { } c)
            c.Checked = true;
    }
}

public static class HTMLFormControlsCollectionImpl
{
    public static Union_RadioNodeList_or_Element_Nullable namedItem(DomRealm dom, FormControlsNative self, string name) => self.NamedOrList(dom, name) switch
    {
        RadioNodeListNative list => new Union_RadioNodeList_or_Element_Nullable { Which = 0, V0 = list },
        Element e => new Union_RadioNodeList_or_Element_Nullable { Which = 1, V1 = e },
        _ => new Union_RadioNodeList_or_Element_Nullable { Which = -1 },
    };
}

/// <summary>
/// A form's own indexed and named properties (§4.10.3, [LegacyOverrideBuiltIns]): <c>form[0]</c> its first listed
/// element, <c>form.username</c> the control (or controls, as a RadioNodeList) of that name, or an <c>img</c> of the form.
/// The past names map (an element found once stays found by that name after it is renamed) is not kept.
/// </summary>
internal sealed class FormProperties(Element form) : LegacyNative
{
    public override bool HasIndexedProperties => true;
    public override bool HasNamedProperties => true;
    public override bool OverrideBuiltIns => true;
    public override bool NamedEnumerable => false;
    public override int Length => Forms.ListedOf(form, images: false).Count;

    public override bool TryGetIndexed(uint index, out JsValue value)
    {
        List<Element> listed = Forms.ListedOf(form, images: false);
        value = index < (uint)listed.Count ? Host.Wrap(Wrapper.Info.Dom, listed[(int)index]) : default;
        return value.O != null;
    }

    private FormControlsNative _elements;

    private FormControlsNative Elements(DomRealm dom) => _elements ??= Forms.Elements(dom, form);

    public override bool IsSupportedName(string name) => TryGetNamed(name, out _);

    public override bool TryGetNamed(string name, out JsValue value)
    {
        DomRealm dom = Wrapper.Info.Dom;
        value = default;
        if (name.Length == 0)
            return false;
        switch (Elements(dom).NamedOrList(dom, name))
        {
            case Element e:
                value = Host.Wrap(dom, e);
                return true;
            case RadioNodeListNative list:
                value = new JsValue(list.Wrapper);
                return true;
        }
        ParentNode root = Forms.RootOf(form);
        for (Element e = SelectorQuery.Next(root, root); e != null; e = SelectorQuery.Next(e, root))
        {
            if (e.Tag == KnownAtoms.Img && e.Namespace == ElementNamespace.Html && Forms.HasName(e, name) && Forms.Owner(e) == form)
            {
                value = Host.Wrap(dom, e);
                return true;
            }
        }
        return false;
    }

    public override IEnumerable<string> SupportedNames()
    {
        var names = new List<string>();
        foreach (Element e in Forms.ListedOf(form, images: false))
        {
            foreach (string n in (string[])[e.GetAttribute(KnownAtoms.Id), e.GetAttribute(KnownAtoms.Name)])
            {
                if (!string.IsNullOrEmpty(n) && !names.Contains(n))
                    names.Add(n);
            }
        }
        return names;
    }
}

public static class HTMLFormElementImpl
{
    /// <summary>Gives each form's wrapper its indexed and named properties.</summary>
    internal static void Install(DomRealm dom) => dom.Interfaces[InterfaceIds.HTMLFormElement].LegacyOf = static native => native is Element form ? new FormProperties(form) : null;

    public static FormControlsNative get_elements(DomRealm dom, Element self) => Forms.Elements(dom, self);
    public static uint get_length(DomRealm dom, Element self) => (uint)Forms.ListedOf(self, images: false).Count;

    /// <summary>action (§4.10.18.6): the attribute resolved against the base URL; the document's URL when it is missing or empty.</summary>
    public static string get_action(DomRealm dom, Element self) => FormSubmission.Url(dom, self, self.GetAttribute("action"))?.AbsoluteUri ?? self.GetAttribute("action") ?? "";
    public static void set_action(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, "action", value);
    public static string get_autocomplete(DomRealm dom, Element self) => Ascii.Lower(self.GetAttribute("autocomplete") ?? "") == "off" ? "off" : "on";
    public static void set_autocomplete(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, "autocomplete", value);
    public static string get_enctype(DomRealm dom, Element self) => FormSubmission.Enctype(self.GetAttribute("enctype")) ?? FormSubmission.UrlEncoded;
    public static void set_enctype(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, "enctype", value);
    public static string get_encoding(DomRealm dom, Element self) => get_enctype(dom, self);
    public static void set_encoding(DomRealm dom, Element self, string value) => set_enctype(dom, self, value);
    public static string get_method(DomRealm dom, Element self) => FormSubmission.Method(self.GetAttribute("method")) ?? "get";
    public static void set_method(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, "method", value);
    public static void submit(DomRealm dom, Element self) => FormSubmission.Submit(dom, self, self, fromSubmitMethod: true);

    /// <summary>requestSubmit (§4.10.3): as a submit button would, validation and the submit event included.</summary>
    public static void requestSubmit(DomRealm dom, Element self, Element submitter)
    {
        if (submitter != null)
        {
            if (!FormSubmission.IsSubmitButton(submitter))
                throw JsException.TypeError("The specified element is not a submit button.");
            if (Forms.Owner(submitter) != self)
                throw DomError.NotFound(dom, "The specified element is not owned by this form element.");
        }
        FormSubmission.Submit(dom, self, submitter ?? self, fromSubmitMethod: false);
    }

    public static void reset(DomRealm dom, Element self) => FormSubmission.Reset(dom, self);
    public static bool checkValidity(DomRealm dom, Element self) => Validation.CheckForm(dom, self, report: false);
    public static bool reportValidity(DomRealm dom, Element self) => Validation.CheckForm(dom, self, report: true);
}

public static class HTMLFieldSetElementImpl
{
    public static Element get_form(DomRealm dom, Element self) => Forms.Owner(self);
    public static string get_type(DomRealm dom, Element self) => "fieldset";
    public static FormControlsNative get_elements(DomRealm dom, Element self) => Forms.Elements(dom, self);
    public static bool get_willValidate(DomRealm dom, Element self) => false;
    public static ValidityStateNative get_validity(DomRealm dom, Element self) => Validation.State(dom, self);
    public static string get_validationMessage(DomRealm dom, Element self) => "";
    public static bool checkValidity(DomRealm dom, Element self) => true;
    public static bool reportValidity(DomRealm dom, Element self) => true;
    public static void setCustomValidity(DomRealm dom, Element self, string error) => Validation.SetCustom(self, error);
}

public static class HTMLLegendElementImpl
{
    public static Element get_form(DomRealm dom, Element self) => self.Parent is Element p && Forms.Is(p, "fieldset") ? Forms.Owner(p) : null;
}

public static class HTMLLabelElementImpl
{
    /// <summary>The labeled control (§4.10.4): the labelable element its <c>for</c> names, else its first labelable descendant.</summary>
    public static Element get_control(DomRealm dom, Element self)
    {
        if (self.GetAttribute(KnownAtoms.For) is { } id)
            return (self.IsConnected ? self.Document.GetElementById(id) : null) is { } named && Forms.IsLabelable(named) ? named : null;
        for (Element e = SelectorQuery.Next(self, self); e != null; e = SelectorQuery.Next(e, self))
        {
            if (Forms.IsLabelable(e))
                return e;
        }
        return null;
    }

    public static Element get_form(DomRealm dom, Element self) => get_control(dom, self) is { } c && Forms.IsListed(c) ? Forms.Owner(c) : null;
}
