using System.Runtime.CompilerServices;
using System.Text;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>One entry of a form's entry list (HTML §4.10.21.4): a name and a string, or a file (none is chosen yet: an empty one).</summary>
public sealed record FormEntry(string Name, string Value, string FileName = null, string FileType = null)
{
    public bool IsFile => FileName != null;

    /// <summary>A file entry's File (FormData's own), whose bytes a multipart body carries; null for a string or a file input's empty file.</summary>
    public FileNative File { get; init; }
}

/// <summary>
/// Form submission (HTML §4.10.21): validation and the <c>submit</c> event, the entry list, its encodings
/// (<c>application/x-www-form-urlencoded</c>, <c>multipart/form-data</c>, <c>text/plain</c>, always UTF-8), the
/// navigation it plans; a form's reset; and the activation behaviour of links and buttons, and implicit submission.
/// </summary>
/// <remarks>
/// A <c>target</c> chooses a frame of the tab, or the tab itself where it would open a new one; <c>formdata</c> waits for FormData (WP4); a
/// select gives the one option the engine keeps chosen (its <c>multiple</c> is not modelled); the <c>dialog</c> method
/// does nothing.
/// </remarks>
public static class FormSubmission
{
    public const string UrlEncoded = "application/x-www-form-urlencoded", Multipart = "multipart/form-data", Plain = "text/plain";

    /// <summary>A form's own submission state: whether it is building its entry list or firing its events, and its planned navigation.</summary>
    private sealed class FormState
    {
        public bool Constructing, Firing;
        public object Planned;
    }

    private static readonly ConditionalWeakTable<Element, FormState> States = new ConditionalWeakTable<Element, FormState>();

    internal static void Forget(Element form) => States.Remove(form);

    /// <summary>An <c>enctype</c> attribute's state (§4.10.18.6), null for missing or invalid (the default).</summary>
    public static string Enctype(string value) => value == null ? null : Ascii.Lower(value) is UrlEncoded or Multipart or Plain ? Ascii.Lower(value) : null;

    public static string Method(string value) => value == null ? null : Ascii.Lower(value) is "get" or "post" or "dialog" ? Ascii.Lower(value) : null;

    /// <summary>An action, resolved against the base URL; the document's URL for a missing or empty one; null when it is no URL.</summary>
    public static Uri Url(DomRealm dom, Element element, string action)
        => string.IsNullOrEmpty(action) ? dom.StateOf(element.Document).Url : BlazorNative.Browser.Web.Url.WebUrl.Parse(action, BlazorNative.Browser.Web.Url.WebUrl.Parse(dom.BaseUrl(element.Document).AbsoluteUri))?.ToUri();

    public static bool IsSubmitButton(Element e) => Forms.Local(e) switch
    {
        "button" => HTMLButtonElementImpl.get_type(null, e) == "submit",
        "input" => FormControlsImpl.InputType(e) is "submit" or "image",
        _ => false,
    };

    private static bool IsButton(Element e) => Forms.Local(e) == "button" || Forms.Local(e) == "input" && FormControlsImpl.InputType(e) is "submit" or "image" or "reset" or "button";

    /// <summary>
    /// "Submit" (§4.10.21.3): <paramref name="submitter"/> is a submit button or the form itself; from the
    /// <c>submit()</c> method neither validation nor the <c>submit</c> event happen.
    /// </summary>
    public static void Submit(DomRealm dom, Element form, Element submitter, bool fromSubmitMethod)
    {
        if (!form.IsConnected || dom.Host?.Document != form.Document)
            return;
        FormState state = States.GetValue(form, static _ => new FormState());
        if (state.Constructing)
            return;
        if (!fromSubmitMethod)
        {
            if (state.Firing)
                return;
            state.Firing = true;
            try
            {
                bool noValidate = submitter != form && submitter.GetAttribute("formnovalidate") != null || form.GetAttribute("novalidate") != null;
                if (!noValidate && !Validation.CheckForm(dom, form, report: true))
                    return;
                SubmitEventNative e = EventImpl.Make(dom, new SubmitEventNative(), InterfaceIds.SubmitEvent, "submit", bubbles: true, cancelable: true);
                e.Submitter = submitter == form ? null : Host.WrapperOf(dom, submitter);
                if (!EventTargetImpl.Dispatch(dom, Host.WrapperOf(dom, form), e))
                    return;
            }
            finally
            {
                state.Firing = false;
            }
            if (!form.IsConnected)
                return;
        }
        List<FormEntry> entries;
        state.Constructing = true;
        try
        {
            entries = Entries(form, submitter);
        }
        finally
        {
            state.Constructing = false;
        }
        bool overrides = submitter != form;
        Uri action = Url(dom, form, overrides && submitter.GetAttribute("formaction") is { } formAction ? formAction : form.GetAttribute("action"));
        if (action == null)
            return;
        string enctype = (overrides ? Enctype(submitter.GetAttribute("formenctype")) : null) ?? Enctype(form.GetAttribute("enctype")) ?? UrlEncoded;
        string method = (overrides ? Method(submitter.GetAttribute("formmethod")) : null) ?? Method(form.GetAttribute("method")) ?? "get";
        if (method == "dialog")
            return;
        Uri target = action;
        (byte[], string)? body = null;
        switch (action.Scheme)
        {
            case "http" or "https" or "file" or "data":
                if (method == "get")
                    target = WithQuery(action, UrlEncode(entries));
                else if (action.Scheme is "http" or "https")
                    body = Encode(entries, enctype);
                break;
            case "mailto":
                return;
        }
        DomRealm chosen = Frames.Choose(dom, (overrides ? submitter.GetAttribute("formtarget") : null) ?? form.GetAttribute("target") ?? Frames.BaseTarget(form.Document));
        // Plan to navigate (§4.10.21.3): a later submission before the task runs replaces this one.
        object planned = state.Planned = new object();
        dom.Host.QueueTask(() =>
        {
            if (state.Planned == planned)
            {
                state.Planned = null;
                Navigation.Navigate(chosen, target, method: body == null ? "GET" : "POST", body: body, source: dom);
            }
        });
    }

    /// <summary>"Mutate action URL": the URL's query replaced by the entry list, its fragment kept.</summary>
    private static Uri WithQuery(Uri action, string query)
    {
        string s = action.AbsoluteUri;
        int hash = s.IndexOf('#');
        string fragment = hash >= 0 ? s[hash..] : "";
        string head = hash >= 0 ? s[..hash] : s;
        int question = head.IndexOf('?');
        return new Uri((question >= 0 ? head[..question] : head) + "?" + query + fragment);
    }

    /// <summary>"Constructing the entry list" (§4.10.21.4) for the form's submittable elements in tree order.</summary>
    public static List<FormEntry> Entries(Element form, Element submitter)
    {
        var entries = new List<FormEntry>();
        foreach (Element field in Forms.ListedOf(form))
        {
            if (!Forms.IsSubmittable(field) || Forms.IsDisabled(field) || InDatalist(field))
                continue;
            if (IsButton(field) && field != submitter)
                continue;
            string local = Forms.Local(field);
            string type = local == "input" ? FormControlsImpl.InputType(field) : null;
            if (type is "checkbox" or "radio" && FormControl.Of(field)?.Checked != true)
                continue;
            if (type == "image")
            {
                string prefix = field.GetAttribute(KnownAtoms.Name) is { Length: > 0 } n ? n + "." : "";
                entries.Add(new FormEntry(prefix + "x", "0"));
                entries.Add(new FormEntry(prefix + "y", "0"));
                continue;
            }
            if (field.GetAttribute(KnownAtoms.Name) is not { Length: > 0 } name)
                continue;
            if (local == "select")
            {
                if (FormControl.Of(field)?.SelectedOption is { } option && !Forms.IsDisabled(option))
                    entries.Add(new FormEntry(name, FormControl.ValueOf(option)));
            }
            else if (type is "checkbox" or "radio")
                entries.Add(new FormEntry(name, field.GetAttribute(KnownAtoms.Value) ?? "on"));
            else if (type == "file")
                entries.Add(new FormEntry(name, "", FileName: "", FileType: "application/octet-stream"));
            else if (type == "hidden" && string.Equals(name, "_charset_", StringComparison.OrdinalIgnoreCase))
                entries.Add(new FormEntry(name, "UTF-8"));
            else if (local == "textarea")
                entries.Add(new FormEntry(name, HTMLTextAreaElementImpl.get_value(null, field)));
            else
                entries.Add(new FormEntry(name, local == "button" ? field.GetAttribute(KnownAtoms.Value) ?? "" : HTMLInputElementImpl.get_value(null, field)));
            if ((local == "textarea" || type is "text" or "search" or "hidden" or "tel" or "url" or "email" or "password" or "submit" or "reset" or "button")
                && field.GetAttribute("dirname") is { Length: > 0 } dirname)
                entries.Add(new FormEntry(dirname, "ltr"));
        }
        return entries;
    }

    private static bool InDatalist(Element e)
    {
        for (ParentNode p = e.Parent; p is Element a; p = a.Parent)
        {
            if (Forms.Is(a, "datalist"))
                return true;
        }
        return false;
    }

    /// <summary>The body for a POST and its media type (a boundary for multipart).</summary>
    public static (byte[] Content, string MediaType) Encode(List<FormEntry> entries, string enctype) => enctype switch
    {
        Multipart => MultipartBody(entries),
        Plain => (Encoding.UTF8.GetBytes(string.Concat(entries.Select(e => Lines(e.Name) + "=" + Lines(e.IsFile ? e.FileName : e.Value) + "\r\n"))), Plain + ";charset=UTF-8"),
        _ => (Encoding.UTF8.GetBytes(UrlEncode(entries)), UrlEncoded),
    };

    /// <summary>The <c>application/x-www-form-urlencoded</c> serializer (URL Standard §5.2) over the entries, newlines made CRLF.</summary>
    public static string UrlEncode(List<FormEntry> entries)
    {
        var sb = new StringBuilder();
        foreach (FormEntry e in entries)
        {
            if (sb.Length > 0)
                sb.Append('&');
            PercentEncode(sb, Lines(e.Name));
            sb.Append('=');
            PercentEncode(sb, Lines(e.IsFile ? e.FileName : e.Value));
        }
        return sb.ToString();
    }

    /// <summary>The application/x-www-form-urlencoded percent-encode set over UTF-8, a space as <c>+</c>.</summary>
    private static void PercentEncode(StringBuilder sb, string s)
    {
        Span<byte> bytes = stackalloc byte[4];
        foreach (Rune r in s.EnumerateRunes())
        {
            if (r.Value == ' ')
                sb.Append('+');
            else if (r.IsAscii && (char.IsAsciiLetterOrDigit((char)r.Value) || r.Value is '*' or '-' or '.' or '_'))
                sb.Append((char)r.Value);
            else
            {
                int n = r.EncodeToUtf8(bytes);
                for (int i = 0; i < n; i++)
                    sb.Append('%').Append(bytes[i].ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            }
        }
    }

    /// <summary>Every lone CR and lone LF made CRLF (§4.10.21.8's newline normalization).</summary>
    public static string Lines(string s)
    {
        if (s.IndexOfAny(['\r', '\n']) < 0)
            return s;
        var sb = new StringBuilder(s.Length + 8);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\r')
            {
                sb.Append("\r\n");
                if (i + 1 < s.Length && s[i + 1] == '\n')
                    i++;
            }
            else if (s[i] == '\n')
                sb.Append("\r\n");
            else
                sb.Append(s[i]);
        }
        return sb.ToString();
    }

    /// <summary><c>multipart/form-data</c> (RFC 7578, HTML §4.10.21.8): a part per entry, names and file names escaped as HTML says.</summary>
    private static (byte[], string) MultipartBody(List<FormEntry> entries)
    {
        string boundary = "----BlazorNativeFormBoundary" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));
        var body = new MemoryStream();
        void Write(string s) => body.Write(Encoding.UTF8.GetBytes(s));
        static string Escape(string s) => s.Replace("\"", "%22").Replace("\r", "%0D").Replace("\n", "%0A");
        foreach (FormEntry e in entries)
        {
            Write($"--{boundary}\r\nContent-Disposition: form-data; name=\"{Escape(Lines(e.Name))}\"");
            if (e.IsFile)
            {
                Write($"; filename=\"{Escape(e.FileName)}\"\r\nContent-Type: {(string.IsNullOrEmpty(e.FileType) ? "application/octet-stream" : e.FileType)}\r\n\r\n");
                body.Write(e.File?.Bytes ?? []);
                Write("\r\n");
            }
            else
                Write($"\r\n\r\n{Lines(e.Value)}\r\n");
        }
        Write($"--{boundary}--\r\n");
        return (body.ToArray(), $"{Multipart}; boundary={boundary}");
    }

    /// <summary>"Reset" (§4.10.21.5): a cancelable <c>reset</c> event, then each resettable element of the form to its default.</summary>
    public static void Reset(DomRealm dom, Element form)
    {
        if (!UiEvents.Fire(dom, form, "reset", bubbles: true, cancelable: true))
            return;
        foreach (Element e in Forms.ListedOf(form))
        {
            if (Forms.IsResettable(e))
                ResetControl(e);
        }
    }

    /// <summary>A control's reset algorithm: its value and checkedness from its attributes (or a text area's text, a select's selected options), its dirty flags cleared.</summary>
    internal static void ResetControl(Element e)
    {
        ControlState state = ControlState.Of(e);
        (state.DirtyValue, state.DirtyChecked, state.UserEdited) = (false, false, false);
        FormControl control = FormControl.Of(e);
        switch (Forms.Local(e))
        {
            case "input" when control != null:
                if (control.Kind is ControlKind.Checkbox or ControlKind.Radio)
                    control.Checked = e.GetAttribute(KnownAtoms.Checked) != null;
                else if (control.IsText)
                    control.Value = FormControlsImpl.Sanitize(FormControlsImpl.InputType(e), e.GetAttribute(KnownAtoms.Value) ?? "");
                break;
            case "textarea" when control != null:
                control.Value = HTMLTextAreaElementImpl.get_defaultValue(null, e);
                break;
            case "select" when control != null:
                Element chosen = null;
                foreach (Element option in control.Options())
                {
                    if (option.GetAttribute(KnownAtoms.Selected) != null)
                        chosen = option;
                }
                chosen ??= control.Options().FirstOrDefault(o => !FormControl.OptionDisabled(o));
                if (chosen != null)
                    control.Choose(chosen);
                break;
        }
    }

    // ---- activation behaviour (HTML §4.6.4, §4.10.6, §4.10.5.1.17–20, DOM §2.9's activation target)

    /// <summary>Whether an element has activation behaviour that the bindings carry out: a link, a button, an input that acts on a click, a label.</summary>
    public static bool HasActivation(Element e) => e.Namespace == ElementNamespace.Html && (e.IsLink || Forms.Local(e) is "button" or "label"
        || e.Tag == KnownAtoms.Input && FormControlsImpl.InputType(e) is "submit" or "image" or "reset" or "button" or "checkbox" or "radio");

    /// <summary>The activation target of a click at <paramref name="target"/> (DOM §2.9): it, else for a bubbling event its nearest ancestor with activation behaviour.</summary>
    public static Element ActivationTarget(Element target, bool bubbles)
    {
        for (Element e = target; e != null; e = bubbles ? e.Parent as Element : null)
        {
            if (HasActivation(e))
                return e;
        }
        return null;
    }

    /// <summary>The engine carries out these itself, for its own trusted clicks: a checkbox's, a radio button's and a label's.</summary>
    public static bool IsEngineActivated(Element e) => Forms.Local(e) == "label" || e.Tag == KnownAtoms.Input && FormControlsImpl.InputType(e) is "checkbox" or "radio";

    /// <summary>
    /// The activation behaviour of <paramref name="e"/> after a click that was not canceled: a link followed, a form
    /// submitted or reset, a label's control clicked (unless the click came from within it).
    /// </summary>
    public static void Activate(DomRealm dom, Element e, Element clicked)
    {
        if (e.IsLink)
        {
            FollowHyperlink(dom, e);
            return;
        }
        switch (Forms.Local(e))
        {
            case "label":
                if (HTMLLabelElementImpl.get_control(dom, e) is { } control && !Tree.IsInclusiveAncestor(control, clicked))
                    HTMLElementImpl.click(dom, control);
                return;
            case "button" or "input":
                if (Forms.IsDisabled(e) || Forms.Owner(e) is not { } form || !e.IsConnected)
                    return;
                string type = Forms.Local(e) == "button" ? HTMLButtonElementImpl.get_type(null, e) : FormControlsImpl.InputType(e);
                if (type is "submit" or "image")
                    Submit(dom, form, e, fromSubmitMethod: false);
                else if (type == "reset")
                    Reset(dom, form);
                return;
        }
    }

    /// <summary>"Follow the hyperlink" (§4.6.4): its URL resolved, navigated to in the navigable its target chooses (this page's when it would be a new one).</summary>
    public static void FollowHyperlink(DomRealm dom, Element link)
    {
        if (!link.IsConnected || HTMLHyperlinkElementUtilsImpl.Url(dom, link) is not { } url)
            return;
        DomRealm chosen = Frames.Choose(dom, link.GetAttribute("target") ?? Frames.BaseTarget(link.Document));
        Navigation.Navigate(chosen, url, source: dom);
    }

    /// <summary>
    /// Implicit submission (§4.10.21.2): Enter in a field clicks its form's default button, or with none submits the form
    /// when no other field blocks it.
    /// </summary>
    public static void ImplicitSubmit(DomRealm dom, Element field)
    {
        if (Forms.Owner(field) is not { } form)
            return;
        List<Element> listed = Forms.ListedOf(form);
        if (listed.FirstOrDefault(IsSubmitButton) is { } button)
        {
            if (!Forms.IsDisabled(button))
                HTMLElementImpl.click(dom, button);
            return;
        }
        if (listed.Count(e => e.Tag == KnownAtoms.Input && BlocksImplicitSubmission(FormControlsImpl.InputType(e))) > 1)
            return;
        Submit(dom, form, form, fromSubmitMethod: false);
    }

    public static bool BlocksImplicitSubmission(string type) => type is "text" or "search" or "url" or "tel" or "email" or "password" or "date" or "month" or "week" or "time" or "datetime-local" or "number";
}
