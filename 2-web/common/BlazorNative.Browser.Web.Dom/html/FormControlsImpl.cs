using System.Globalization;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// Form controls' values and checkedness (HTML §4.10) over the engine's <see cref="FormControl"/>, which keeps the value
/// shown and edited; the dirty flags, custom validity and selection direction are the bindings' (<see cref="ControlState"/>).
/// </summary>
public static class FormControlsImpl
{
    /// <summary>The cloning steps of <c>input</c> and <c>textarea</c> (§4.10.5, §4.10.11): value, checkedness and dirty flags carried over.</summary>
    internal static void CloneState(Element from, Element to)
    {
        if (from.Tag is not (KnownAtoms.Input or KnownAtoms.Textarea) || FormControl.Of(from) is not { } source || FormControl.Of(to) is not { } copy)
            return;
        if (copy.IsText && source.IsText)
            copy.Value = source.Value;
        if (copy.Kind is ControlKind.Checkbox or ControlKind.Radio && source.Kind == copy.Kind)
            copy.Checked = source.Checked;
        if (ControlState.Find(from) is { } state)
            (ControlState.Of(to).DirtyValue, ControlState.Of(to).DirtyChecked) = (state.DirtyValue, state.DirtyChecked);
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

    /// <summary>
    /// A content attribute changed through the bindings: a control whose value or checkedness is not dirty takes the
    /// new default (§4.10.5.4, §4.10.11); a type change sanitizes the value. An image's, a canvas's and an option's go to theirs.
    /// </summary>
    internal static void AttributeChanged(Element e, string name)
    {
        if (e.Tag == KnownAtoms.Img)
        {
            HTMLImageElementImpl.AttributeChanged(e, name);
            return;
        }
        if (e.Tag == KnownAtoms.Canvas)
        {
            HTMLCanvasElementImpl.AttributeChanged(e, name);
            return;
        }
        if (e.Tag == KnownAtoms.Option)
        {
            HTMLOptionElementImpl.AttributeChanged(e, name);
            return;
        }
        if (e.Tag == KnownAtoms.Iframe)
        {
            Frames.AttributeChanged(e, name);
            return;
        }
        if (e.Tag == KnownAtoms.Script)
        {
            HTMLScriptElementImpl.AttributeChanged(e, name);
            return;
        }
        if (e.Tag != KnownAtoms.Input || name is not ("value" or "checked" or "type" or "min" or "max" or "step"))
            return;
        ControlState state = ControlState.Find(e);
        FormControl control = FormControl.Of(e);
        switch (name)
        {
            case "type" when state is { Checkedness: { } checkedness } && control is { Kind: ControlKind.Checkbox or ControlKind.Radio }:
                control.Checked = checkedness;
                state.Checkedness = null;
                break;
            case "value" when state is not { DirtyValue: true } && control is { IsText: true }:
                control.Value = Sanitize(InputType(e), e.GetAttribute(KnownAtoms.Value) ?? "");
                break;
            case "checked" when state is not { DirtyChecked: true } && control is { Kind: ControlKind.Checkbox or ControlKind.Radio }:
                control.Checked = e.GetAttribute(KnownAtoms.Checked) != null;
                break;
            case "type" or "min" or "max" or "step" when control is { IsText: true }:
                string sanitized = Sanitize(InputType(e), control.Value, e);
                if (sanitized != control.Value)
                    control.Value = sanitized;
                break;
        }
    }

    /// <summary>The value sanitization algorithm of an input's type (§4.10.5.1).</summary>
    public static string Sanitize(string type, string value, Element e = null)
    {
        switch (type)
        {
            case "text" or "search" or "tel" or "password":
                return StripNewlines(value);
            case "url" or "email":
                return StripNewlines(value).Trim(Ascii.WhiteSpace);
            case "number":
                return Validation.Number(value) is not null ? value : "";
            case "range":
                double min = Validation.Number(e?.GetAttribute("min")) ?? 0, max = Validation.Number(e?.GetAttribute("max")) ?? 100;
                if (max < min)
                    max = min;
                double v = Validation.Number(value) ?? (min + max) / 2;
                return Math.Clamp(v, min, max).ToString(CultureInfo.InvariantCulture);
            case "color":
                return value.Length == 7 && value[0] == '#' && value.Skip(1).All(char.IsAsciiHexDigit) ? Ascii.Lower(value) : "#000000";
            case "date":
                return DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? value : "";
            case "month":
                return DateTime.TryParseExact(value, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? value : "";
            case "time":
                return TimeOnly.TryParseExact(value, ["HH:mm", "HH:mm:ss", "HH:mm:ss.FFF"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? value : "";
            case "datetime-local":
                return DateTime.TryParseExact(value.Replace(' ', 'T'), ["yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFF"], CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? value.Replace(' ', 'T') : "";
            case "week":
                return value.Length == 8 && value[4] == '-' && value[5] == 'W' && int.TryParse(value[..4], out _) && int.TryParse(value[6..], out int w) && w is >= 1 and <= 53 ? value : "";
        }
        return value;
    }

    private static string StripNewlines(string s) => s.IndexOfAny(['\r', '\n']) < 0 ? s : s.Replace("\r", "").Replace("\n", "");

    /// <summary>The value mode of an input type (§4.10.5): value, default, default/on or filename.</summary>
    internal static string ValueMode(string type) => type switch
    {
        "hidden" or "submit" or "image" or "reset" or "button" => "default",
        "checkbox" or "radio" => "default/on",
        "file" => "filename",
        _ => "value",
    };

    /// <summary>Whether the selection APIs apply (§4.10.5.2.10): the text types and a text area.</summary>
    internal static bool SelectionApplies(Element e) => e.Tag == KnownAtoms.Textarea || InputType(e) is "text" or "search" or "url" or "tel" or "password";

    internal static FormControl Text(DomRealm dom, Element e)
    {
        if (!SelectionApplies(e))
            throw DomError.InvalidState(dom, $"The input element's type ('{InputType(e)}') does not support selection.");
        return FormControl.Of(e);
    }

    internal static uint? SelectionStart(Element e) => SelectionApplies(e) && FormControl.Of(e) is { } c ? (uint)c.SelectionStart : null;
    internal static uint? SelectionEnd(Element e) => SelectionApplies(e) && FormControl.Of(e) is { } c ? (uint)c.SelectionEnd : null;

    /// <summary>setSelectionRange (§4.10.5.2.10): positions clamped to the value, the end at least the start, the direction kept.</summary>
    internal static void SetSelection(DomRealm dom, Element e, uint start, uint end, string direction)
    {
        FormControl c = Text(dom, e);
        int length = c.Value.Length;
        int s = (int)Math.Min(start, (uint)length), f = (int)Math.Min(end, (uint)length);
        if (s > f)
            s = f;
        string dir = direction is "forward" or "backward" ? direction : "none";
        ControlState.Of(e).Direction = dir;
        if (dir == "backward")
            c.SelectRange(f, s);
        else
            c.SelectRange(s, f);
    }

    /// <summary>setRangeText (§4.10.5.2.10): the range replaced, the selection set by <paramref name="mode"/>.</summary>
    internal static void SetRangeText(DomRealm dom, Element e, string replacement, uint? startArg, uint? endArg, string mode)
    {
        FormControl c = Text(dom, e);
        int length = c.Value.Length;
        int start = startArg is uint s0 ? (int)Math.Min(s0, (uint)length) : c.SelectionStart;
        int end = endArg is uint e0 ? (int)Math.Min(e0, (uint)length) : c.SelectionEnd;
        if (start > end)
            throw DomError.IndexSize(dom, "The start is after the end.");
        int selStart = c.SelectionStart, selEnd = c.SelectionEnd;
        string value = c.Value[..start] + replacement + c.Value[end..];
        c.Value = value;
        ControlState.Of(e).DirtyValue = true;
        int newEnd = start + replacement.Length;
        switch (mode)
        {
            case "select":
                (selStart, selEnd) = (start, newEnd);
                break;
            case "start":
                selStart = selEnd = start;
                break;
            case "end":
                selStart = selEnd = newEnd;
                break;
            default:
                int delta = replacement.Length - (end - start);
                if (selStart > end)
                    selStart += delta;
                else if (selStart > start)
                    selStart = start;
                if (selEnd > end)
                    selEnd += delta;
                else if (selEnd > start)
                    selEnd = newEnd;
                break;
        }
        c.SelectRange(selStart, selEnd);
    }

    /// <summary>The selection's direction: backward while the engine's focus is before its anchor (a selection the user extended to the left), else as last set.</summary>
    internal static string Direction(Element e)
    {
        string set = ControlState.Find(e)?.Direction ?? "none";
        if (FormControl.Of(e) is not { } c)
            return set;
        return c.Anchor > c.Focus ? "backward" : set == "backward" ? "forward" : set;
    }
}

public static class HTMLInputElementImpl
{
    public static bool get_checked(DomRealm dom, Element self) => FormControl.Of(self) is { } c ? c.Checked : self.GetAttribute(KnownAtoms.Checked) != null;

    public static void set_checked(DomRealm dom, Element self, bool value)
    {
        ControlState state = ControlState.Of(self);
        state.DirtyChecked = true;
        if (FormControl.Of(self) is not { } c)
            return;
        c.Checked = value;
        state.Checkedness = c.Kind is ControlKind.Checkbox or ControlKind.Radio ? null : value;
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
    public static void set_type(DomRealm dom, Element self, string value) => Reflection.SetString(self, KnownAtoms.Type, "type", value);

    /// <summary>value (§4.10.5.4) by the type's value mode.</summary>
    public static string get_value(DomRealm dom, Element self)
    {
        string type = FormControlsImpl.InputType(self);
        return FormControlsImpl.ValueMode(type) switch
        {
            "default" => self.GetAttribute(KnownAtoms.Value) ?? "",
            "default/on" => self.GetAttribute(KnownAtoms.Value) ?? "on",
            "filename" => "",
            _ => FormControl.Of(self) is { IsText: true } c ? c.Value : FormControlsImpl.Sanitize(type, self.GetAttribute(KnownAtoms.Value) ?? "", self),
        };
    }

    public static void set_value(DomRealm dom, Element self, string value)
    {
        string type = FormControlsImpl.InputType(self);
        switch (FormControlsImpl.ValueMode(type))
        {
            case "value":
                if (FormControl.Of(self) is not { IsText: true } c)
                    return;
                string old = c.Value;
                ControlState state = ControlState.Of(self);
                (state.DirtyValue, state.UserEdited) = (true, false);
                string sanitized = FormControlsImpl.Sanitize(type, value, self);
                if (sanitized != old)
                {
                    c.Value = sanitized;
                    c.Select(sanitized.Length);
                    state.Direction = "none";
                }
                break;
            case "filename":
                if (value.Length > 0)
                    throw DomError.InvalidState(dom, "This input element accepts a filename, which may only be programmatically set to the empty string.");
                break;
            default:
                Reflection.SetString(self, KnownAtoms.Value, "value", value);
                break;
        }
    }

    public static void select(DomRealm dom, Element self)
    {
        if (FormControlsImpl.SelectionApplies(self) && FormControl.Of(self) is { } c)
            c.SelectRange(0, c.Value.Length);
    }

    public static string get_autocomplete(DomRealm dom, Element self) => Ascii.Lower(self.GetAttribute("autocomplete") ?? "");
    public static void set_autocomplete(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, "autocomplete", value);
    public static Element get_form(DomRealm dom, Element self) => Forms.Owner(self);
    public static string get_formAction(DomRealm dom, Element self) => FormSubmission.Url(dom, self, self.GetAttribute("formaction"))?.AbsoluteUri ?? "";
    public static void set_formAction(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, "formaction", value);
    public static string get_formEnctype(DomRealm dom, Element self) => self.GetAttribute("formenctype") == null ? "" : FormSubmission.Enctype(self.GetAttribute("formenctype")) ?? FormSubmission.UrlEncoded;
    public static void set_formEnctype(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, "formenctype", value);
    public static string get_formMethod(DomRealm dom, Element self) => self.GetAttribute("formmethod") == null ? "" : FormSubmission.Method(self.GetAttribute("formmethod")) ?? "get";
    public static void set_formMethod(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, "formmethod", value);
    public static uint get_height(DomRealm dom, Element self) => (uint)Math.Max(0, Parsing.Integer(self.GetAttribute(KnownAtoms.Height)) ?? 0);
    public static void set_height(DomRealm dom, Element self, uint value) => Mutations.SetAttribute(self, KnownAtoms.Height, value.ToString(CultureInfo.InvariantCulture));
    public static uint get_width(DomRealm dom, Element self) => (uint)Math.Max(0, Parsing.Integer(self.GetAttribute(KnownAtoms.Width)) ?? 0);
    public static void set_width(DomRealm dom, Element self, uint value) => Mutations.SetAttribute(self, KnownAtoms.Width, value.ToString(CultureInfo.InvariantCulture));

    /// <summary>valueAsNumber (§4.10.5.4) for number and range; NaN for the other types.</summary>
    public static double get_valueAsNumber(DomRealm dom, Element self)
        => FormControlsImpl.InputType(self) is "number" or "range" && Validation.Number(get_value(dom, self)) is double v ? v : double.NaN;

    public static void set_valueAsNumber(DomRealm dom, Element self, double value)
    {
        if (!double.IsFinite(value))
            throw JsException.TypeError("The value provided is non-finite.");
        if (FormControlsImpl.InputType(self) is not ("number" or "range"))
            throw DomError.InvalidState(dom, "This input element does not support Number values.");
        set_value(dom, self, Conversions.ToString(new JsValue(value)));
    }

    public static void stepUp(DomRealm dom, Element self, int n) => Step(dom, self, n);
    public static void stepDown(DomRealm dom, Element self, int n) => Step(dom, self, -n);

    private static void Step(DomRealm dom, Element self, int n)
    {
        if (FormControlsImpl.InputType(self) is not ("number" or "range") || Validation.Step(self) is not double step)
            throw DomError.InvalidState(dom, "This form element is not steppable.");
        double value = Validation.Number(get_value(dom, self)) ?? 0;
        double next = value + step * n;
        if (Validation.Number(self.GetAttribute("min")) is double min && next < min)
            next = min;
        if (Validation.Number(self.GetAttribute("max")) is double max && next > max)
            next = max;
        set_value(dom, self, Conversions.ToString(new JsValue(next)));
    }

    public static bool get_willValidate(DomRealm dom, Element self) => Validation.WillValidate(self);
    public static ValidityStateNative get_validity(DomRealm dom, Element self) => Validation.State(dom, self);
    public static string get_validationMessage(DomRealm dom, Element self) => Validation.Message(dom, self);
    public static bool checkValidity(DomRealm dom, Element self) => Validation.CheckOne(dom, self, report: false);
    public static bool reportValidity(DomRealm dom, Element self) => Validation.CheckOne(dom, self, report: true);
    public static void setCustomValidity(DomRealm dom, Element self, string error) => Validation.SetCustom(self, error);
    public static NodeListNative get_labels(DomRealm dom, Element self) => Forms.Labels(dom, self);
    public static uint? get_selectionStart(DomRealm dom, Element self) => FormControlsImpl.SelectionStart(self);

    public static void set_selectionStart(DomRealm dom, Element self, uint? value)
    {
        FormControl c = FormControlsImpl.Text(dom, self);
        uint start = value ?? 0;
        FormControlsImpl.SetSelection(dom, self, start, Math.Max(start, (uint)c.SelectionEnd), FormControlsImpl.Direction(self));
    }

    public static uint? get_selectionEnd(DomRealm dom, Element self) => FormControlsImpl.SelectionEnd(self);

    public static void set_selectionEnd(DomRealm dom, Element self, uint? value)
    {
        FormControl c = FormControlsImpl.Text(dom, self);
        FormControlsImpl.SetSelection(dom, self, (uint)c.SelectionStart, value ?? 0, FormControlsImpl.Direction(self));
    }

    public static string get_selectionDirection(DomRealm dom, Element self) => FormControlsImpl.SelectionApplies(self) ? FormControlsImpl.Direction(self) : null;

    public static void set_selectionDirection(DomRealm dom, Element self, string value)
    {
        FormControl c = FormControlsImpl.Text(dom, self);
        FormControlsImpl.SetSelection(dom, self, (uint)c.SelectionStart, (uint)c.SelectionEnd, value);
    }

    public static void setSelectionRange(DomRealm dom, Element self, uint start, uint end, string direction) => FormControlsImpl.SetSelection(dom, self, start, end, direction);
    public static void setRangeText(DomRealm dom, Element self, string replacement) => FormControlsImpl.SetRangeText(dom, self, replacement, null, null, "preserve");
    public static void setRangeText(DomRealm dom, Element self, string replacement, uint start, uint end, string mode) => FormControlsImpl.SetRangeText(dom, self, replacement, start, end, mode);
}

public static class HTMLTextAreaElementImpl
{
    /// <summary>defaultValue (§4.10.11): the child text content, the parser's dropped first newline aside.</summary>
    public static string get_defaultValue(DomRealm dom, Element self)
    {
        var text = new System.Text.StringBuilder();
        for (Node child = self.FirstChild; child != null; child = child.NextSibling)
        {
            if (child is TextNode t)
                text.Append(t.Data);
        }
        return text.ToString();
    }

    public static void set_defaultValue(DomRealm dom, Element self, string value)
    {
        NodeImpl.set_textContent(dom, self, value);
        if (ControlState.Find(self) is not { DirtyValue: true } && FormControl.Of(self) is { } c)
            c.Value = Normalize(value);
    }

    private static string Normalize(string value) => value.Replace("\r\n", "\n").Replace('\r', '\n');

    public static string get_value(DomRealm dom, Element self) => FormControl.Of(self)?.Value ?? "";

    public static void set_value(DomRealm dom, Element self, string value)
    {
        if (FormControl.Of(self) is not { } c)
            return;
        string normalized = Normalize(value);
        ControlState state = ControlState.Of(self);
        (state.DirtyValue, state.UserEdited) = (true, false);
        if (normalized != c.Value)
        {
            c.Value = normalized;
            c.Select(normalized.Length);
            state.Direction = "none";
        }
    }

    public static string get_type(DomRealm dom, Element self) => "textarea";
    public static uint get_textLength(DomRealm dom, Element self) => (uint)get_value(dom, self).Length;

    public static void select(DomRealm dom, Element self)
    {
        if (FormControl.Of(self) is { } c)
            c.SelectRange(0, c.Value.Length);
    }

    public static string get_autocomplete(DomRealm dom, Element self) => Ascii.Lower(self.GetAttribute("autocomplete") ?? "");
    public static void set_autocomplete(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, "autocomplete", value);
    public static Element get_form(DomRealm dom, Element self) => Forms.Owner(self);
    public static bool get_willValidate(DomRealm dom, Element self) => Validation.WillValidate(self);
    public static ValidityStateNative get_validity(DomRealm dom, Element self) => Validation.State(dom, self);
    public static string get_validationMessage(DomRealm dom, Element self) => Validation.Message(dom, self);
    public static bool checkValidity(DomRealm dom, Element self) => Validation.CheckOne(dom, self, report: false);
    public static bool reportValidity(DomRealm dom, Element self) => Validation.CheckOne(dom, self, report: true);
    public static void setCustomValidity(DomRealm dom, Element self, string error) => Validation.SetCustom(self, error);
    public static NodeListNative get_labels(DomRealm dom, Element self) => Forms.Labels(dom, self);
    public static uint get_selectionStart(DomRealm dom, Element self) => FormControlsImpl.SelectionStart(self) ?? 0;
    public static void set_selectionStart(DomRealm dom, Element self, uint value) => HTMLInputElementImpl.set_selectionStart(dom, self, value);
    public static uint get_selectionEnd(DomRealm dom, Element self) => FormControlsImpl.SelectionEnd(self) ?? 0;
    public static void set_selectionEnd(DomRealm dom, Element self, uint value) => HTMLInputElementImpl.set_selectionEnd(dom, self, value);
    public static string get_selectionDirection(DomRealm dom, Element self) => FormControlsImpl.Direction(self);
    public static void set_selectionDirection(DomRealm dom, Element self, string value) => HTMLInputElementImpl.set_selectionDirection(dom, self, value);
    public static void setSelectionRange(DomRealm dom, Element self, uint start, uint end, string direction) => FormControlsImpl.SetSelection(dom, self, start, end, direction);
    public static void setRangeText(DomRealm dom, Element self, string replacement) => FormControlsImpl.SetRangeText(dom, self, replacement, null, null, "preserve");
    public static void setRangeText(DomRealm dom, Element self, string replacement, uint start, uint end, string mode) => FormControlsImpl.SetRangeText(dom, self, replacement, start, end, mode);
}

public static class HTMLButtonElementImpl
{
    public static string get_type(DomRealm dom, Element self) => Ascii.Lower(self.GetAttribute(KnownAtoms.Type) ?? "") is "reset" or "button" ? Ascii.Lower(self.GetAttribute(KnownAtoms.Type)) : "submit";
    public static void set_type(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, KnownAtoms.Type, value);
    public static Element get_form(DomRealm dom, Element self) => Forms.Owner(self);
    public static string get_formAction(DomRealm dom, Element self) => FormSubmission.Url(dom, self, self.GetAttribute("formaction"))?.AbsoluteUri ?? "";
    public static void set_formAction(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, "formaction", value);
    public static string get_formEnctype(DomRealm dom, Element self) => self.GetAttribute("formenctype") == null ? "" : FormSubmission.Enctype(self.GetAttribute("formenctype")) ?? FormSubmission.UrlEncoded;
    public static void set_formEnctype(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, "formenctype", value);
    public static string get_formMethod(DomRealm dom, Element self) => self.GetAttribute("formmethod") == null ? "" : FormSubmission.Method(self.GetAttribute("formmethod")) ?? "get";
    public static void set_formMethod(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, "formmethod", value);
    public static bool get_willValidate(DomRealm dom, Element self) => Validation.WillValidate(self);
    public static ValidityStateNative get_validity(DomRealm dom, Element self) => Validation.State(dom, self);
    public static string get_validationMessage(DomRealm dom, Element self) => Validation.Message(dom, self);
    public static bool checkValidity(DomRealm dom, Element self) => Validation.CheckOne(dom, self, report: false);
    public static bool reportValidity(DomRealm dom, Element self) => Validation.CheckOne(dom, self, report: true);
    public static void setCustomValidity(DomRealm dom, Element self, string error) => Validation.SetCustom(self, error);
    public static NodeListNative get_labels(DomRealm dom, Element self) => Forms.Labels(dom, self);
}

/// <summary>A select's <c>options</c> (§2.6.2.4): its options in tree order, with <c>add</c>, <c>remove</c>, a settable length and the selected index.</summary>
public sealed class OptionsNative(Element select) : HtmlCollectionNative(select, e => e.Tag == KnownAtoms.Option && IsOptionOf(e, select), false)
{
    public Element Select { get; } = select;

    private static bool IsOptionOf(Element option, Element select)
        => option.Parent == select || option.Parent is Element { Tag: KnownAtoms.Optgroup } g && g.Parent == select;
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
    public static void set_length(DomRealm dom, Element self, uint value) => HTMLOptionsCollectionImpl.SetLength(dom, self, value);
    public static OptionsNative get_options(DomRealm dom, Element self) => Host.Make(dom, new OptionsNative(self), InterfaceIds.HTMLOptionsCollection);

    public static HtmlCollectionNative get_selectedOptions(DomRealm dom, Element self)
        => HtmlCollectionNative.Filtered(dom, self, e => e.Tag == KnownAtoms.Option && FormControl.Of(self)?.SelectedOption == e);

    public static Element item(DomRealm dom, Element self, uint index) => FormControl.Of(self)?.Options().ElementAtOrDefault((int)Math.Min(index, int.MaxValue));
    public static Element namedItem(DomRealm dom, Element self, string name) => FormControl.Of(self)?.Options().FirstOrDefault(o => Forms.HasName(o, name));
    public static void add(DomRealm dom, Element self, Union_HTMLOptionElement_or_HTMLOptGroupElement element, Union_HTMLElement_or_Long_Nullable before) => HTMLOptionsCollectionImpl.Add(dom, self, element, before);

    public static void remove(DomRealm dom, Element self)
    {
        Tree.Remove(self);
    }

    public static void remove(DomRealm dom, Element self, int index) => HTMLOptionsCollectionImpl.RemoveAt(self, index);
    public static string get_autocomplete(DomRealm dom, Element self) => Ascii.Lower(self.GetAttribute("autocomplete") ?? "");
    public static void set_autocomplete(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, "autocomplete", value);
    public static Element get_form(DomRealm dom, Element self) => Forms.Owner(self);
    public static bool get_willValidate(DomRealm dom, Element self) => Validation.WillValidate(self);
    public static ValidityStateNative get_validity(DomRealm dom, Element self) => Validation.State(dom, self);
    public static string get_validationMessage(DomRealm dom, Element self) => Validation.Message(dom, self);
    public static bool checkValidity(DomRealm dom, Element self) => Validation.CheckOne(dom, self, report: false);
    public static bool reportValidity(DomRealm dom, Element self) => Validation.CheckOne(dom, self, report: true);
    public static void setCustomValidity(DomRealm dom, Element self, string error) => Validation.SetCustom(self, error);
    public static NodeListNative get_labels(DomRealm dom, Element self) => Forms.Labels(dom, self);
}

public static class HTMLOptionsCollectionImpl
{
    public static uint get_length(DomRealm dom, OptionsNative self) => (uint)self.Length;
    public static void set_length(DomRealm dom, OptionsNative self, uint value) => SetLength(dom, self.Select, value);

    /// <summary>Setting the length (§2.6.2.4): blank options appended, or the last ones removed.</summary>
    internal static void SetLength(DomRealm dom, Element select, uint value)
    {
        if (FormControl.Of(select) is not { } c)
            return;
        List<Element> options = c.Options().ToList();
        if (value > options.Count)
        {
            for (uint i = (uint)options.Count; i < Math.Min(value, 100_000u); i++)
                Tree.Insert(select, select.Document.CreateElement(KnownAtoms.Option), null);
        }
        else
        {
            for (int i = options.Count - 1; i >= value; i--)
                Tree.Remove(options[i]);
        }
    }

    public static int get_selectedIndex(DomRealm dom, OptionsNative self) => HTMLSelectElementImpl.get_selectedIndex(dom, self.Select);
    public static void set_selectedIndex(DomRealm dom, OptionsNative self, int value) => HTMLSelectElementImpl.set_selectedIndex(dom, self.Select, value);
    public static void add(DomRealm dom, OptionsNative self, Union_HTMLOptionElement_or_HTMLOptGroupElement element, Union_HTMLElement_or_Long_Nullable before) => Add(dom, self.Select, element, before);

    /// <summary>add (§2.6.2.4): before an element of the select, or before the option at an index, else at the end.</summary>
    internal static void Add(DomRealm dom, Element select, Union_HTMLOptionElement_or_HTMLOptGroupElement element, Union_HTMLElement_or_Long_Nullable before)
    {
        Element node = element.Which == 0 ? element.V0 : element.V1;
        if (Tree.IsInclusiveAncestor(node, select))
            throw DomError.HierarchyRequest(dom, "The new element is an ancestor of the select.");
        Element reference = before.Which switch
        {
            0 => before.V0,
            1 => FormControl.Of(select)?.Options().ElementAtOrDefault(before.V1),
            _ => null,
        };
        if (reference != null && !Tree.IsInclusiveAncestor(select, reference))
            throw DomError.NotFound(dom, "The reference element is not in the select.");
        if (node == reference)
            return;
        ParentNode parent = reference?.Parent ?? select;
        Tree.PreInsert(dom, node, parent, reference);
    }

    public static void remove(DomRealm dom, OptionsNative self, int index) => RemoveAt(self.Select, index);

    internal static void RemoveAt(Element select, int index)
    {
        if (index >= 0 && FormControl.Of(select)?.Options().ElementAtOrDefault(index) is { } option)
            Tree.Remove(option);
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

    /// <summary>
    /// The selectedness of an option outside a select (§4.10.10) where it is not its <c>selected</c> attribute's: set by
    /// <c>new Option()</c> (not dirty, so the attribute's next change wins) or by the <c>selected</c> IDL attribute (dirty).
    /// Inside a select the engine's choice is the selectedness (Tech-Debt W15).
    /// </summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Element, Selectedness> Detached = new System.Runtime.CompilerServices.ConditionalWeakTable<Element, Selectedness>();

    private sealed record Selectedness(bool Selected, bool Dirty);

    public static bool get_selected(DomRealm dom, Element self)
        => Select(self) is { } s ? FormControl.Of(s)?.SelectedOption == self : Detached.TryGetValue(self, out Selectedness d) ? d.Selected : self.GetAttribute(KnownAtoms.Selected) != null;

    public static void set_selected(DomRealm dom, Element self, bool value)
    {
        if (Select(self) is { } s)
        {
            if (value && FormControl.Of(s) is { } c)
                c.Choose(self);
        }
        else
            Detached.AddOrUpdate(self, new Selectedness(value, Dirty: true));
    }

    /// <summary>The <c>selected</c> attribute changed: an option whose selectedness is not dirty follows it.</summary>
    internal static void AttributeChanged(Element e, string name)
    {
        if (name == "selected" && Detached.TryGetValue(e, out Selectedness d) && !d.Dirty)
            Detached.Remove(e);
    }

    /// <summary><c>new Option(text, value, defaultSelected, selected)</c> (§4.10.10).</summary>
    public static Element Option(DomRealm dom, string text, string value, bool defaultSelected, bool selected)
    {
        Document document = dom.CurrentDocument;
        Element option = CustomElements.Created(dom, document.CreateElement("option", ElementNamespace.Html));
        if (text.Length > 0)
            option.InsertBefore(document.CreateText(text), null);
        if (value != null)
            option.SetAttribute("value", value);
        if (defaultSelected)
            option.SetAttribute("selected", "");
        Detached.AddOrUpdate(option, new Selectedness(selected, Dirty: false));
        return option;
    }

    public static string get_value(DomRealm dom, Element self) => FormControl.ValueOf(self);
    public static void set_value(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, KnownAtoms.Value, value);
    public static string get_text(DomRealm dom, Element self) => string.Join(' ', Tree.DescendantText(self).Split(Ascii.WhiteSpace, StringSplitOptions.RemoveEmptyEntries));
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

    public static Element get_form(DomRealm dom, Element self) => Select(self) is { } s ? Forms.Owner(s) : null;
    public static string get_label(DomRealm dom, Element self) => self.GetAttribute("label") ?? get_text(dom, self);
    public static void set_label(DomRealm dom, Element self, string value) => Mutations.SetAttribute(self, "label", value);
}
