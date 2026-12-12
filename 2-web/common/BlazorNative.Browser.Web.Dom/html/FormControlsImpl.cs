using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>Form controls' values and checkedness (HTML §4.10) over the engine's <see cref="FormControl"/>.</summary>
public static class FormControlsImpl
{
    /// <summary>The cloning steps of <c>input</c> and <c>textarea</c> (§4.10.5, §4.10.11): value and checkedness carried over.</summary>
    internal static void CloneState(Element from, Element to)
    {
        if (from.Tag is not (KnownAtoms.Input or KnownAtoms.Textarea) || FormControl.Of(from) is not { } source || FormControl.Of(to) is not { } copy)
            return;
        if (copy.IsText && source.IsText)
            copy.Value = source.Value;
        if (copy.Kind is ControlKind.Checkbox or ControlKind.Radio && source.Kind == copy.Kind)
            copy.Checked = source.Checked;
    }

    private static readonly string[] InputTypes =
    [
        "hidden", "text", "search", "tel", "url", "email", "password", "date", "month", "week", "time", "datetime-local", "number",
        "range", "color", "checkbox", "radio", "file", "submit", "image", "reset", "button",
    ];

    public static string InputType(Element e)
    {
        string type = e.GetAttribute(KnownAtoms.Type);
        return type != null && Array.IndexOf(InputTypes, Ascii.Lower(type)) >= 0 ? Ascii.Lower(type) : "text";
    }
}

public static class HTMLInputElementImpl
{
    public static bool get_checked(DomRealm dom, Element self) => FormControl.Of(self) is { } c ? c.Checked : self.GetAttribute(KnownAtoms.Checked) != null;

    public static void set_checked(DomRealm dom, Element self, bool value)
    {
        if (FormControl.Of(self) is { } c)
            c.Checked = value;
    }

    public static bool get_indeterminate(DomRealm dom, Element self) => dom.Indeterminate.Contains(self);

    public static void set_indeterminate(DomRealm dom, Element self, bool value)
    {
        if (value)
            dom.Indeterminate.Add(self);
        else
            dom.Indeterminate.Remove(self);
    }

    public static string get_type(DomRealm dom, Element self) => FormControlsImpl.InputType(self);
    public static void set_type(DomRealm dom, Element self, string value) => self.SetAttribute(KnownAtoms.Type, value);

    /// <summary>value (§4.10.5.4): the control's value, or for the default and default-on modes the attribute.</summary>
    public static string get_value(DomRealm dom, Element self) => FormControl.Of(self) switch
    {
        { IsText: true } c => c.Value,
        { Kind: ControlKind.Checkbox or ControlKind.Radio } => self.GetAttribute(KnownAtoms.Value) ?? "on",
        _ => self.GetAttribute(KnownAtoms.Value) ?? "",
    };

    public static void set_value(DomRealm dom, Element self, string value)
    {
        if (FormControl.Of(self) is { IsText: true } c)
        {
            c.Value = value.Replace("\r", "").Replace("\n", "");
            c.Select(c.Value.Length);
        }
        else
            self.SetAttribute(KnownAtoms.Value, value);
    }

    public static void select(DomRealm dom, Element self)
    {
        if (FormControl.Of(self) is { IsText: true } c)
            c.SelectRange(0, c.Value.Length);
    }
}

public static class HTMLTextAreaElementImpl
{
    public static string get_defaultValue(DomRealm dom, Element self) => Tree.DescendantText(self);
    public static void set_defaultValue(DomRealm dom, Element self, string value) => NodeImpl.set_textContent(dom, self, value);
    public static string get_value(DomRealm dom, Element self) => FormControl.Of(self)?.Value ?? "";

    public static void set_value(DomRealm dom, Element self, string value)
    {
        if (FormControl.Of(self) is { } c)
        {
            c.Value = value.Replace("\r\n", "\n").Replace('\r', '\n');
            c.Select(c.Value.Length);
        }
    }

    public static string get_type(DomRealm dom, Element self) => "textarea";
    public static uint get_textLength(DomRealm dom, Element self) => (uint)get_value(dom, self).Length;

    public static void select(DomRealm dom, Element self)
    {
        if (FormControl.Of(self) is { } c)
            c.SelectRange(0, c.Value.Length);
    }
}

public static class HTMLButtonElementImpl
{
    public static string get_type(DomRealm dom, Element self) => Ascii.Lower(self.GetAttribute(KnownAtoms.Type) ?? "") is "reset" or "button" ? Ascii.Lower(self.GetAttribute(KnownAtoms.Type)) : "submit";
    public static void set_type(DomRealm dom, Element self, string value) => self.SetAttribute(KnownAtoms.Type, value);
}

public static class HTMLLabelElementImpl
{
    /// <summary>The labeled control (§4.10.4): the labelable element its <c>for</c> names, else its first labelable descendant.</summary>
    public static Element get_control(DomRealm dom, Element self)
    {
        if (self.GetAttribute(KnownAtoms.For) is { } id)
            return (self.IsConnected ? self.Document.GetElementById(id) : null) is { IsLabelable: true } named ? named : null;
        for (Element e = SelectorQuery.Next(self, self); e != null; e = SelectorQuery.Next(e, self))
        {
            if (e.IsLabelable)
                return e;
        }
        return null;
    }
}

public static class HTMLSelectElementImpl
{
    public static string get_type(DomRealm dom, Element self) => self.GetAttribute("multiple") != null ? "select-multiple" : "select-one";
    public static string get_value(DomRealm dom, Element self) => FormControl.Of(self)?.SelectedOption is { } o ? FormControl.ValueOf(o) : "";

    public static void set_value(DomRealm dom, Element self, string value)
    {
        if (FormControl.Of(self) is not { } c)
            return;
        foreach (Element option in c.Options())
        {
            if (FormControl.ValueOf(option) == value)
            {
                c.Choose(option);
                return;
            }
        }
    }

    public static int get_selectedIndex(DomRealm dom, Element self) => FormControl.Of(self)?.SelectedIndex ?? -1;

    public static void set_selectedIndex(DomRealm dom, Element self, int value)
    {
        if (FormControl.Of(self) is not { } c)
            return;
        int i = 0;
        foreach (Element option in c.Options())
        {
            if (i++ == value)
            {
                c.Choose(option);
                return;
            }
        }
    }

    public static uint get_length(DomRealm dom, Element self) => FormControl.Of(self) is { } c ? (uint)c.Options().Count() : 0;

    public static void set_length(DomRealm dom, Element self, uint value)
    {
    }
}

public static class HTMLOptionElementImpl
{
    private static Element Select(Element option)
    {
        for (ParentNode p = option.Parent; p is Element e; p = e.Parent)
        {
            if (e.Tag == KnownAtoms.Select)
                return e;
            if (e.Tag != KnownAtoms.Optgroup)
                return null;
        }
        return null;
    }

    public static bool get_selected(DomRealm dom, Element self) => Select(self) is { } s && FormControl.Of(s)?.SelectedOption == self;

    public static void set_selected(DomRealm dom, Element self, bool value)
    {
        if (value && Select(self) is { } s && FormControl.Of(s) is { } c)
            c.Choose(self);
    }

    public static string get_value(DomRealm dom, Element self) => FormControl.ValueOf(self);
    public static void set_value(DomRealm dom, Element self, string value) => self.SetAttribute(KnownAtoms.Value, value);
    public static string get_text(DomRealm dom, Element self) => string.Join(' ', Tree.DescendantText(self).Split((char[])[' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries));
    public static void set_text(DomRealm dom, Element self, string value) => NodeImpl.set_textContent(dom, self, value);

    public static int get_index(DomRealm dom, Element self)
    {
        if (Select(self) is not { } s || FormControl.Of(s) is not { } c)
            return 0;
        int i = 0;
        foreach (Element option in c.Options())
        {
            if (option == self)
                return i;
            i++;
        }
        return 0;
    }
}
