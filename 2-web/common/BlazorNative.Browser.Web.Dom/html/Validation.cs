using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>What a control keeps beside the engine's <see cref="FormControl"/> (HTML §4.10.5): its dirty flags, its custom validity message, its selection direction.</summary>
internal sealed class ControlState
{
    private static readonly ConditionalWeakTable<Element, ControlState> States = new ConditionalWeakTable<Element, ControlState>();

    /// <summary>The value was set by script or the user since the default was last read (§4.10.5.4's dirty value flag).</summary>
    public bool DirtyValue;

    /// <summary>The checkedness was set by script or the user (§4.10.5.4's dirty checkedness flag).</summary>
    public bool DirtyChecked;

    /// <summary>
    /// The checkedness script set on an input that is not a checkbox or radio button: HTML keeps it across a change of
    /// type, the engine's control only between checkable types (Vue sets <c>checked</c> before <c>type</c>).
    /// </summary>
    public bool? Checkedness;

    /// <summary>The value was last changed by a user edit: what <c>tooLong</c> and <c>tooShort</c> wait for (§4.10.18.3).</summary>
    public bool UserEdited;

    public string CustomError = "";
    public string Direction = "none";
    public ValidityStateNative Validity;

    public static ControlState Of(Element e) => States.GetValue(e, static _ => new ControlState());

    public static ControlState Find(Element e) => States.TryGetValue(e, out ControlState s) ? s : null;
}

/// <summary>A control's <c>validity</c> (§4.10.20.3): its validity states, read when asked.</summary>
public sealed class ValidityStateNative(Element element) : DomNative
{
    public Element Element { get; } = element;
}

/// <summary>The validity states a control suffers from (§4.10.20.2).</summary>
[Flags]
public enum Invalid
{
    None = 0,
    ValueMissing = 1,
    TypeMismatch = 2,
    PatternMismatch = 4,
    TooLong = 8,
    TooShort = 16,
    RangeUnderflow = 32,
    RangeOverflow = 64,
    StepMismatch = 128,
    BadInput = 256,
    CustomError = 512,
}

public static class ValidityStateImpl
{
    private static bool Has(DomRealm dom, ValidityStateNative self, Invalid flag) => (Validation.Check(dom, self.Element) & flag) != 0;

    public static bool get_valueMissing(DomRealm dom, ValidityStateNative self) => Has(dom, self, Invalid.ValueMissing);
    public static bool get_typeMismatch(DomRealm dom, ValidityStateNative self) => Has(dom, self, Invalid.TypeMismatch);
    public static bool get_patternMismatch(DomRealm dom, ValidityStateNative self) => Has(dom, self, Invalid.PatternMismatch);
    public static bool get_tooLong(DomRealm dom, ValidityStateNative self) => Has(dom, self, Invalid.TooLong);
    public static bool get_tooShort(DomRealm dom, ValidityStateNative self) => Has(dom, self, Invalid.TooShort);
    public static bool get_rangeUnderflow(DomRealm dom, ValidityStateNative self) => Has(dom, self, Invalid.RangeUnderflow);
    public static bool get_rangeOverflow(DomRealm dom, ValidityStateNative self) => Has(dom, self, Invalid.RangeOverflow);
    public static bool get_stepMismatch(DomRealm dom, ValidityStateNative self) => Has(dom, self, Invalid.StepMismatch);
    public static bool get_badInput(DomRealm dom, ValidityStateNative self) => Has(dom, self, Invalid.BadInput);
    public static bool get_customError(DomRealm dom, ValidityStateNative self) => Has(dom, self, Invalid.CustomError);
    public static bool get_valid(DomRealm dom, ValidityStateNative self) => Validation.Check(dom, self.Element) == Invalid.None;
}

/// <summary>
/// Constraint validation (HTML §4.10.20) as far as it is cheap: <c>required</c>, the email and URL types, <c>pattern</c>
/// (the realm's RegExp in <c>v</c> mode), <c>minlength</c>/<c>maxlength</c> after a user
/// edit, a number's <c>min</c>, <c>max</c> and <c>step</c>, and custom errors; <c>invalid</c> events, and interactive
/// validation without its bubble (the first invalid control is focused and its message logged).
/// </summary>
public static partial class Validation
{
    private static readonly SearchValues<string> TextTypes = SearchValues.Create(["text", "search", "url", "tel", "email", "password"], StringComparison.Ordinal);

    internal static ValidityStateNative State(DomRealm dom, Element e)
    {
        ControlState s = ControlState.Of(e);
        return s.Validity ??= Host.Make(dom, new ValidityStateNative(e), InterfaceIds.ValidityState);
    }

    internal static void SetCustom(Element e, string error) => ControlState.Of(e).CustomError = error ?? "";

    /// <summary>willValidate (§4.10.20.1): a submittable element not barred: disabled, readonly, a button that does not submit, hidden, in a datalist.</summary>
    public static bool WillValidate(Element e)
    {
        string local = Forms.Local(e);
        if (local is not ("input" or "select" or "textarea" or "button") || Forms.IsDisabled(e))
            return false;
        for (ParentNode p = e.Parent; p is Element a; p = a.Parent)
        {
            if (Forms.Is(a, "datalist"))
                return false;
        }
        switch (local)
        {
            case "button":
                return HTMLButtonElementImpl.get_type(null, e) == "submit";
            case "textarea":
                return e.GetAttribute("readonly") == null;
            case "input":
                string type = FormControlsImpl.InputType(e);
                if (type is "hidden" or "reset" or "button")
                    return false;
                return !(ReadOnlyApplies(type) && e.GetAttribute("readonly") != null);
        }
        return true;
    }

    private static bool ReadOnlyApplies(string type) => type is "text" or "search" or "url" or "tel" or "email" or "password" or "date" or "month" or "week" or "time" or "datetime-local" or "number";

    /// <summary>The states <paramref name="e"/> suffers from now.</summary>
    public static Invalid Check(DomRealm dom, Element e)
    {
        Invalid flags = Invalid.None;
        if (ControlState.Find(e) is { CustomError.Length: > 0 })
            flags |= Invalid.CustomError;
        switch (Forms.Local(e))
        {
            case "input":
                flags |= CheckInput(dom, e);
                break;
            case "textarea":
                string text = HTMLTextAreaElementImpl.get_value(null, e);
                if (Mutable(e) && e.GetAttribute("required") != null && text.Length == 0)
                    flags |= Invalid.ValueMissing;
                flags |= Lengths(e, text);
                break;
            case "select":
                if (e.GetAttribute("required") != null && !Forms.IsDisabled(e) && SelectMissing(e))
                    flags |= Invalid.ValueMissing;
                break;
        }
        return flags;
    }

    private static bool Mutable(Element e) => !Forms.IsDisabled(e) && e.GetAttribute("readonly") == null;

    private static Invalid CheckInput(DomRealm dom, Element e)
    {
        string type = FormControlsImpl.InputType(e);
        string value = HTMLInputElementImpl.get_value(null, e);
        bool required = e.GetAttribute("required") != null;
        Invalid flags = Invalid.None;
        switch (type)
        {
            case "checkbox":
                return required && !Forms.IsDisabled(e) && FormControl.Of(e)?.Checked != true ? Invalid.ValueMissing : Invalid.None;
            case "radio":
                return !Forms.IsDisabled(e) && RadioGroupMissing(e) ? Invalid.ValueMissing : Invalid.None;
            case "file":
                return required && !Forms.IsDisabled(e) ? Invalid.ValueMissing : Invalid.None;
            case "hidden" or "submit" or "image" or "reset" or "button" or "range" or "color":
                return Invalid.None;
        }
        if (required && Mutable(e) && value.Length == 0)
            flags |= Invalid.ValueMissing;
        if (value.Length == 0)
            return flags;
        if (type == "email" && !(e.GetAttribute("multiple") != null ? value.Split(',').All(v => IsEmail(v.Trim(Ascii.WhiteSpace))) : IsEmail(value)))
            flags |= Invalid.TypeMismatch;
        if (type == "url" && !Uri.TryCreate(value, UriKind.Absolute, out _))
            flags |= Invalid.TypeMismatch;
        if (TextTypes.Contains(type) && e.GetAttribute("pattern") is { } pattern && !MatchesPattern(dom, pattern, value, type == "email" && e.GetAttribute("multiple") != null))
            flags |= Invalid.PatternMismatch;
        if (TextTypes.Contains(type))
            flags |= Lengths(e, value);
        if (type == "number" && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
        {
            if (Number(e.GetAttribute("min")) is double min && number < min)
                flags |= Invalid.RangeUnderflow;
            if (Number(e.GetAttribute("max")) is double max && number > max)
                flags |= Invalid.RangeOverflow;
            if (Step(e) is double step)
            {
                double steps = (number - StepBase(e)) / step;
                if (Math.Abs(steps - Math.Round(steps)) > 1e-9)
                    flags |= Invalid.StepMismatch;
            }
        }
        return flags;
    }

    /// <summary>The allowed value step of a number (§4.10.5.2): the attribute, 1 by default, none for <c>any</c>.</summary>
    internal static double? Step(Element e)
    {
        string step = e.GetAttribute("step");
        if (step != null && Ascii.Lower(step) == "any")
            return null;
        return Number(step) is double s && s > 0 ? s : 1;
    }

    internal static double StepBase(Element e) => Number(e.GetAttribute("min")) ?? Number(e.GetAttribute("value")) ?? 0;

    /// <summary>A valid floating-point number (§2.3.4.3), else null.</summary>
    internal static double? Number(string s)
    {
        if (string.IsNullOrEmpty(s) || s[0] is '+' or '.' || !(char.IsAsciiDigit(s[0]) || s[0] == '-') || s.EndsWith('.'))
            return null;
        return double.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : null;
    }

    private static Invalid Lengths(Element e, string value)
    {
        if (ControlState.Find(e) is not { UserEdited: true } || value.Length == 0)
            return Invalid.None;
        int length = value.EnumerateRunes().Count();
        Invalid flags = Invalid.None;
        if (Parsing.Integer(e.GetAttribute("maxlength")) is int max && max >= 0 && length > max)
            flags |= Invalid.TooLong;
        if (Parsing.Integer(e.GetAttribute("minlength")) is int min && min >= 0 && length < min)
            flags |= Invalid.TooShort;
        return flags;
    }

    /// <summary>A valid e-mail address (§4.10.5.1.5): the specification's own pattern.</summary>
    private static bool IsEmail(string value) => EmailPattern().IsMatch(value);

    /// <summary>
    /// The pattern constraint (§4.10.5.3.6): the value, or each of a multiple e-mail field's values, matches
    /// <c>^(?:pattern)$</c> compiled by the realm's RegExp with the <c>v</c> flag; a pattern that does not compile constrains nothing.
    /// </summary>
    private static bool MatchesPattern(DomRealm dom, string pattern, string value, bool multiple)
    {
        if (dom?.Realm.RegExpConstructor is not { } ctor)
            return true;
        if (!dom.Patterns.TryGetValue(pattern, out JsObject regex))
        {
            try
            {
                regex = ctor.Construct([new JsValue("^(?:" + pattern + ")$"), new JsValue("v")], ctor);
            }
            catch (JsException)
            {
                regex = null;
            }
            dom.Patterns[pattern] = regex;
        }
        if (regex == null || regex.Get("test").O is not JsFunction test)
            return true;
        bool Matches(string v)
        {
            regex.Set("lastIndex", new JsValue(0.0), new JsValue(regex));
            return Conversions.ToBoolean(test.Call1(new JsValue(regex), new JsValue(v)));
        }
        return multiple ? value.Split(',').All(v => Matches(v.Trim(Ascii.WhiteSpace))) : Matches(value);
    }

    /// <summary>A required radio button's group has none checked (§4.10.5.1.18): its group is the same name within the same form owner and tree.</summary>
    private static bool RadioGroupMissing(Element e)
    {
        string name = e.GetAttribute(KnownAtoms.Name);
        if (string.IsNullOrEmpty(name))
            return e.GetAttribute("required") != null && FormControl.Of(e)?.Checked != true;
        bool required = false;
        Element owner = Forms.Owner(e);
        var root = (ParentNode)Tree.Root(e);
        for (Element r = SelectorQuery.Next(root, root); r != null; r = SelectorQuery.Next(r, root))
        {
            if (r.Tag != KnownAtoms.Input || FormControlsImpl.InputType(r) != "radio" || r.GetAttribute(KnownAtoms.Name) != name || Forms.Owner(r) != owner)
                continue;
            if (FormControl.Of(r)?.Checked == true)
                return false;
            required |= r.GetAttribute("required") != null;
        }
        return required;
    }

    /// <summary>A required select's value is missing (§4.10.7): nothing chosen, or its placeholder label option.</summary>
    private static bool SelectMissing(Element select)
    {
        if (FormControl.Of(select)?.SelectedOption is not { } chosen)
            return true;
        if (select.GetAttribute("multiple") != null || (Parsing.Integer(select.GetAttribute(KnownAtoms.Size)) ?? 1) > 1)
            return false;
        return FormControl.Of(select).Options().FirstOrDefault() == chosen && chosen.Parent == select && FormControl.ValueOf(chosen).Length == 0;
    }

    /// <summary>validationMessage (§4.10.20.3): empty when it will not validate or is valid; the custom message first.</summary>
    public static string Message(DomRealm dom, Element e)
    {
        if (!WillValidate(e))
            return "";
        Invalid flags = Check(dom, e);
        if ((flags & Invalid.CustomError) != 0)
            return ControlState.Find(e).CustomError;
        return flags switch
        {
            _ when (flags & Invalid.ValueMissing) != 0 => FormControlsImpl.InputType(e) is "checkbox" ? "Please check this box if you want to proceed." : Forms.Local(e) == "select" ? "Please select an item in the list." : "Please fill out this field.",
            _ when (flags & Invalid.TypeMismatch) != 0 => FormControlsImpl.InputType(e) == "email" ? "Please enter an email address." : "Please enter a URL.",
            _ when (flags & Invalid.PatternMismatch) != 0 => "Please match the requested format.",
            _ when (flags & Invalid.TooLong) != 0 => $"Please shorten this text to {e.GetAttribute("maxlength")} characters or less.",
            _ when (flags & Invalid.TooShort) != 0 => $"Please lengthen this text to {e.GetAttribute("minlength")} characters or more.",
            _ when (flags & Invalid.RangeUnderflow) != 0 => $"Value must be greater than or equal to {e.GetAttribute("min")}.",
            _ when (flags & Invalid.RangeOverflow) != 0 => $"Value must be less than or equal to {e.GetAttribute("max")}.",
            _ when (flags & Invalid.StepMismatch) != 0 => "Please enter a valid value.",
            _ => "",
        };
    }

    /// <summary>checkValidity (§4.10.20.3): a candidate that suffers from a state fires a cancelable <c>invalid</c> and is false.</summary>
    public static bool CheckOne(DomRealm dom, Element e, bool report)
    {
        if (!WillValidate(e) || Check(dom, e) == Invalid.None)
            return true;
        bool shown = UiEvents.Fire(dom, e, "invalid", cancelable: true);
        if (report && shown)
            Report(dom, e);
        return false;
    }

    /// <summary>A form's checkValidity and reportValidity, and "interactively validate the constraints" (§4.10.20.2).</summary>
    public static bool CheckForm(DomRealm dom, Element form, bool report)
    {
        var invalid = new List<Element>();
        foreach (Element e in Forms.ListedOf(form))
        {
            if (Forms.IsSubmittable(e) && WillValidate(e) && Check(dom, e) != Invalid.None)
                invalid.Add(e);
        }
        Element first = null;
        foreach (Element e in invalid)
        {
            if (UiEvents.Fire(dom, e, "invalid", cancelable: true) && first == null)
                first = e;
        }
        if (report && first != null)
            Report(dom, first);
        return invalid.Count == 0;
    }

    /// <summary>The problem shown to the person: the control focused, its message on the console (no bubble is drawn yet).</summary>
    private static void Report(DomRealm dom, Element e)
    {
        if (e.IsConnected)
            HTMLOrSVGOrMathMLElementImpl.focus(dom, e, new Dict_FocusOptions());
        dom.Host?.Warn($"{Forms.Local(e)}{(e.GetAttribute(KnownAtoms.Name) is { } n ? $" '{n}'" : "")}: {Message(dom, e)}");
    }

    [GeneratedRegex(@"^[a-zA-Z0-9.!#$%&'*+/=?^_`{|}~-]+@[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?(?:\.[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)*$")]
    private static partial Regex EmailPattern();
}
