using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// Editing as script sees it around the engine's own (Input Events 2, the Clipboard API's events, the execCommand draft):
/// <c>beforeinput</c> before an edit the engine is about to make in a text control and <c>input</c> after it, with its
/// input type and data; the <c>copy</c>, <c>cut</c> and <c>paste</c> events with their <c>clipboardData</c> over the
/// engine's clipboard (<see cref="BlazorNative.Interaction.Clipboard"/>); and <c>document.execCommand</c>'s clipboard and
/// text commands. Text controls are edited through the engine's <see cref="FormControl"/>; a <c>contenteditable</c>
/// element through the DOM at the script's selection, since the engine does not edit one (Tech-Debt W30).
/// </summary>
public static class Editing
{
    /// <summary>The text control's edit a key makes, as the engine's <c>Interaction</c> carries it out; null for a key that edits nothing.</summary>
    internal static (string InputType, string Data)? EditOf(UiKey key, UiModifiers modifiers, int text, FormControl control)
    {
        bool command = (modifiers & (UiModifiers.Control | UiModifiers.Alt | UiModifiers.Meta)) != 0, word = (modifiers & UiModifiers.Control) != 0;
        if (text >= ' ' && !command)
            return ("insertText", char.ConvertFromUtf32(text));
        return key switch
        {
            UiKey.Enter when control.Kind == ControlKind.TextArea => ("insertLineBreak", null),
            UiKey.Backspace => (word ? "deleteWordBackward" : "deleteContentBackward", null),
            UiKey.Delete => (word ? "deleteWordForward" : "deleteContentForward", null),
            _ => null,
        };
    }

    /// <summary>A text control the user can edit: a text field or text area, not disabled nor read-only.</summary>
    internal static FormControl EditableControl(Element e)
        => e != null && FormControl.Of(e) is { IsText: true } control && !e.IsDisabled && e.GetAttribute("readonly") == null ? control : null;

    /// <summary>The editing host around <paramref name="node"/> (HTML §6.8.2): the outermost element of its contenteditable run; null outside one.</summary>
    internal static Element EditingHost(DomRealm dom, Node node)
    {
        Element host = null;
        for (Element e = node as Element ?? node?.Parent as Element; e != null; e = e.Parent as Element)
        {
            if (!ElementContentEditableImpl.get_isContentEditable(dom, e))
                break;
            host = e;
        }
        return host;
    }

    public static bool FireBeforeInput(DomRealm dom, Element target, string inputType, string data)
    {
        InputEventNative e = EventImpl.Make(dom, new InputEventNative(), InterfaceIds.InputEvent, "beforeinput", bubbles: true, cancelable: true);
        (e.Composed, e.InputType, e.Data, e.View) = (true, inputType, data, dom.Global);
        return EventTargetImpl.Dispatch(dom, Host.WrapperOf(dom, target), e);
    }

    /// <summary>A value changed by an edit: dirty and the user's (§4.10.5.4), then <c>input</c>.</summary>
    internal static void Edited(DomRealm dom, Element control, string inputType, string data)
    {
        ControlState state = ControlState.Of(control);
        (state.DirtyValue, state.UserEdited) = (true, true);
        UiEvents.FireInput(dom, control, inputType, data);
    }

    // ---- the clipboard events (Clipboard API §8)

    /// <summary>
    /// Fires <paramref name="type"/> (<c>copy</c>, <c>cut</c> or <c>paste</c>) at <paramref name="target"/> with a data
    /// transfer: writable for copy and cut, holding the clipboard's <paramref name="pasted"/> text for paste. True when not canceled.
    /// </summary>
    public static bool FireClipboard(DomRealm dom, Element target, string type, string pasted, out DataTransferNative data)
    {
        data = Host.Make(dom, new DataTransferNative(), InterfaceIds.DataTransfer);
        if (pasted != null)
            data.Items.Add(("text/plain", pasted));
        data.Writable = type != "paste";
        ClipboardEventNative e = EventImpl.Make(dom, new ClipboardEventNative(), InterfaceIds.ClipboardEvent, type, bubbles: true, cancelable: true);
        (e.Composed, e.ClipboardData) = (true, data);
        bool proceed = EventTargetImpl.Dispatch(dom, Host.WrapperOf(dom, target), e);
        data.Writable = false;
        return proceed;
    }

    /// <summary>What a canceled copy or cut put in its data transfer goes to the clipboard (§8.1's "write content to the clipboard"); nothing set clears nothing.</summary>
    private static void WriteSet(DataTransferNative data)
    {
        foreach ((string format, string text) in data.Items)
        {
            if (format == "text/plain")
            {
                BlazorNative.Interaction.Clipboard.WriteText(text);
                return;
            }
        }
    }

    /// <summary>The target of a clipboard event (§8.1): the focused element, else the body, else the root.</summary>
    internal static Element ClipboardTarget(DomRealm dom, Document document)
        => dom.Host?.Focused is { } focused && focused.Document == document ? focused : Body(document) ?? document.DocumentElement;

    private static Element Body(Document document)
    {
        for (Element e = document.DocumentElement?.FirstElementChild; e != null; e = e.NextElementSibling)
        {
            if (e.Tag == KnownAtoms.Body)
                return e;
        }
        return null;
    }

    /// <summary>
    /// Ctrl+C or Ctrl+X not canceled as a key: the copy or cut event; canceled, what it set is written and the engine's own
    /// copy is prevented (false); else the engine copies, and a cut in an editable control first fires its <c>beforeinput</c>.
    /// </summary>
    internal static bool CopyKey(DomRealm dom, Element target, bool cut, out (string InputType, string Data)? edit)
    {
        edit = null;
        if (!FireClipboard(dom, target, cut ? "cut" : "copy", null, out DataTransferNative data))
        {
            WriteSet(data);
            return false;
        }
        if (cut && EditableControl(target) is { HasSelection: true })
        {
            if (!FireBeforeInput(dom, target, "deleteByCut", null))
                return false;
            edit = ("deleteByCut", null);
        }
        return true;
    }

    /// <summary>
    /// Ctrl+V not canceled as a key: the clipboard read (at once, or later from a system clipboard), then the paste event
    /// with its text and, not canceled, the text inserted into an editable control with its input events. The engine's own
    /// paste is always prevented, so it is done once.
    /// </summary>
    internal static void PasteKey(DomRealm dom, Element target)
    {
        ValueTask<string> read = BlazorNative.Interaction.Clipboard.ReadTextAsync();
        if (read.IsCompletedSuccessfully)
            Paste(dom, target, read.Result);
        else
            _ = PasteWhenRead(dom, target, read);
    }

    private static async Task PasteWhenRead(DomRealm dom, Element target, ValueTask<string> read)
    {
        string text;
        try
        {
            text = await read;
        }
        catch (Exception)
        {
            return;                                                     // the platform could not read it: nothing is pasted
        }
        dom.Host?.QueueTask(() => Paste(dom, target, text));
    }

    private static void Paste(DomRealm dom, Element target, string text)
    {
        text = (text ?? "").ReplaceLineEndings("\n");
        if (!target.IsConnected || !FireClipboard(dom, target, "paste", text, out _))
            return;
        if (EditableControl(target) is { } control && FireBeforeInput(dom, target, "insertFromPaste", text))
        {
            control.Insert(text);
            Edited(dom, target, "insertFromPaste", text);
        }
    }

    // ---- execCommand (the execCommand draft, §1–§3, as far as editors use it)

    private static string Command(string commandId) => Ascii.Lower(commandId ?? "") switch
    {
        "copy" => "copy",
        "cut" => "cut",
        "paste" => "paste",
        "inserttext" => "insertText",
        "delete" => "delete",
        "forwarddelete" => "forwardDelete",
        "selectall" => "selectAll",
        _ => null,
    };

    public static bool Supported(string commandId) => Command(commandId) != null;

    /// <summary>
    /// Whether the command can run now: copy and cut with the person's transient activation (Chromium's rule for a page's
    /// script), paste never (Chromium refuses it without the clipboard-read permission), the text commands where there is
    /// something editable, selectAll always.
    /// </summary>
    public static bool Enabled(DomRealm dom, Document document, string commandId) => Command(commandId) switch
    {
        "copy" or "cut" => dom.HasTransientActivation,
        "selectAll" => true,
        "insertText" or "delete" or "forwardDelete" => EditTarget(dom, document) != null,
        _ => false,
    };

    /// <summary>Where a text command edits: the focused editable text control, else the editing host of the script's selection.</summary>
    private static Element EditTarget(DomRealm dom, Document document)
    {
        if (dom.Host?.Focused is { } focused && focused.Document == document && EditableControl(focused) != null)
            return focused;
        return SelectionNative.Of(dom, document).Range is { } range && EditingHost(dom, range.StartContainer) is { } host && EditingHost(dom, range.EndContainer) == host ? host : null;
    }

    public static bool Execute(DomRealm dom, Document document, string commandId, string value)
    {
        string command = Command(commandId);
        if (command == null || !dom.StateOf(document).HasBrowsingContext)
            return false;
        switch (command)
        {
            case "copy" or "cut":
            {
                Element target = ClipboardTarget(dom, document);
                if (target == null || !dom.HasTransientActivation)
                    return false;
                bool cut = command == "cut";
                if (!FireClipboard(dom, target, command, null, out DataTransferNative data))
                {
                    WriteSet(data);
                    return true;
                }
                if (EditableControl(target) is { HasSelection: true } control)
                {
                    if (!control.Masked)
                        BlazorNative.Interaction.Clipboard.WriteText(control.SelectedText);
                    if (cut && FireBeforeInput(dom, target, "deleteByCut", null))
                    {
                        control.Insert("");
                        Edited(dom, target, "deleteByCut", null);
                    }
                }
                else if (SelectionNative.Of(dom, document).Range is { Collapsed: false } range)
                {
                    BlazorNative.Interaction.Clipboard.WriteText(RangeImpl.toString(dom, range));
                    if (cut && EditingHost(dom, range.StartContainer) is { } host && FireBeforeInput(dom, host, "deleteByCut", null))
                    {
                        RangeImpl.deleteContents(dom, range);
                        UiEvents.FireInput(dom, host, "deleteByCut");
                    }
                }
                else if (dom.Host?.View is { } view && view.Document == document && !view.Selection.IsEmpty)
                    BlazorNative.Interaction.Clipboard.WriteText(view.Selection.Text());
                return true;
            }
            case "paste":
                return false;
            case "selectAll":
            {
                if (dom.Host?.Focused is { } focused && focused.Document == document && FormControl.Of(focused) is { IsText: true } all)
                    all.SelectRange(0, all.Value.Length);
                else if (Body(document) is { } body)
                    SelectionImpl.selectAllChildren(dom, SelectionNative.Of(dom, document), body);
                return true;
            }
            default:
                return EditText(dom, document, command, value ?? "");
        }
    }

    /// <summary>insertText, delete and forwardDelete in the focused text control or at the selection in an editing host.</summary>
    private static bool EditText(DomRealm dom, Document document, string command, string value)
    {
        if (EditTarget(dom, document) is not { } target)
            return false;
        (string inputType, string data) = command switch
        {
            "insertText" => ("insertText", value),
            "delete" => ("deleteContentBackward", (string)null),
            _ => ("deleteContentForward", null),
        };
        if (!FireBeforeInput(dom, target, inputType, data))
            return true;
        if (EditableControl(target) is { } control)
        {
            string before = control.Value;
            if (command == "insertText")
                control.Insert(value);
            else
                control.Delete(forward: command == "forwardDelete");
            if (control.Value != before)
                Edited(dom, target, inputType, data);
            return true;
        }
        RangeNative range = SelectionNative.Of(dom, document).Range;
        if (command == "insertText")
            InsertAt(dom, range, value);
        else if (!range.Collapsed)
            RangeImpl.deleteContents(dom, range);
        else if (range.StartContainer is TextNode text)
        {
            int at = Math.Min(range.StartOffset, text.Data.Length);
            int from = command == "delete" ? Math.Max(0, at - 1) : at, to = command == "delete" ? at : Math.Min(text.Data.Length, at + 1);
            if (from == to)
                return true;
            CharacterDataImpl.deleteData(dom, text, (uint)from, (uint)(to - from));
            SelectionImpl.collapse(dom, SelectionNative.Of(dom, document), text, (uint)from);
        }
        UiEvents.FireInput(dom, target, inputType, data);
        return true;
    }

    /// <summary>The range's contents replaced by <paramref name="value"/>, into the text node it starts in or a new one, the selection collapsed after it.</summary>
    private static void InsertAt(DomRealm dom, RangeNative range, string value)
    {
        if (!range.Collapsed)
            RangeImpl.deleteContents(dom, range);
        SelectionNative selection = SelectionNative.Of(dom, range.StartContainer.Document);
        if (range.StartContainer is TextNode text)
        {
            int at = Math.Min(range.StartOffset, text.Data.Length);
            CharacterDataImpl.insertData(dom, text, (uint)at, value);
            SelectionImpl.collapse(dom, selection, text, (uint)(at + value.Length));
            return;
        }
        TextNode inserted = range.StartContainer.Document.CreateText(value);
        RangeImpl.insertNode(dom, range, inserted);
        SelectionImpl.collapse(dom, selection, inserted, (uint)value.Length);
    }
}

public static class ClipboardEventImpl
{
    public static ClipboardEventNative Construct(DomRealm dom, string type, Dict_ClipboardEventInit init)
    {
        ClipboardEventNative e = new ClipboardEventNative();
        e.Init(type, init.Bubbles, init.Cancelable);
        e.Composed = init.Composed;
        e.ClipboardData = init.ClipboardData;
        return e;
    }

    public static DataTransferNative get_clipboardData(DomRealm dom, ClipboardEventNative self) => self.ClipboardData;
}

/// <summary>DataTransfer (HTML §6.11.3) as the clipboard events use it: string items by format; no files, no drag image.</summary>
public static class DataTransferImpl
{
    public static DataTransferNative Construct(DomRealm dom) => new DataTransferNative();

    /// <summary>A format as the store keys it (§6.11.3.4): ASCII lower case, <c>text</c> for text/plain and <c>url</c> for text/uri-list.</summary>
    private static string Format(string format) => Ascii.Lower(format) switch
    {
        "text" => "text/plain",
        "url" => "text/uri-list",
        { } other => other,
    };

    public static DataTransferItemListNative get_items(DomRealm dom, DataTransferNative self)
        => self.ItemList ??= Host.Make(dom, new DataTransferItemListNative { Owner = self, Dom = dom }, InterfaceIds.DataTransferItemList);

    public static string get_dropEffect(DomRealm dom, DataTransferNative self) => self.DropEffect;

    public static void set_dropEffect(DomRealm dom, DataTransferNative self, string value)
    {
        if (value is "none" or "copy" or "link" or "move")
            self.DropEffect = value;
    }

    public static string get_effectAllowed(DomRealm dom, DataTransferNative self) => self.EffectAllowed;

    public static void set_effectAllowed(DomRealm dom, DataTransferNative self, string value)
    {
        if (value is "none" or "copy" or "copyLink" or "copyMove" or "link" or "linkMove" or "move" or "all" or "uninitialized")
            self.EffectAllowed = value;
    }

    public static string[] get_types(DomRealm dom, DataTransferNative self)
    {
        var types = new string[self.Items.Count];
        for (int i = 0; i < types.Length; i++)
            types[i] = self.Items[i].Format;
        return types;
    }

    public static string getData(DomRealm dom, DataTransferNative self, string format)
    {
        string key = Format(format);
        foreach ((string f, string data) in self.Items)
        {
            if (f != key)
                continue;
            if (Ascii.Lower(format) != "url")
                return data;
            // url: the first URL of the list (§6.11.3.4), comments and blank lines skipped.
            foreach (string line in data.Split('\n'))
            {
                string url = line.TrimEnd('\r');
                if (url.Length > 0 && url[0] != '#')
                    return url;
            }
            return "";
        }
        return "";
    }

    public static void setData(DomRealm dom, DataTransferNative self, string format, string data)
    {
        if (!self.Writable)
            return;
        string key = Format(format);
        int at = self.Items.FindIndex(item => item.Format == key);
        if (at >= 0)
            self.Items.RemoveAt(at);
        self.Items.Add((key, data));
    }

    public static void clearData(DomRealm dom, DataTransferNative self, string format)
    {
        if (!self.Writable)
            return;
        if (format == null)
            self.Items.Clear();
        else
            self.Items.RemoveAll(item => item.Format == Format(format));
    }
}

public static class CompositionEventImpl
{
    public static CompositionEventNative Construct(DomRealm dom, string type, Dict_CompositionEventInit init)
    {
        CompositionEventNative e = UIEventImpl.Init(new CompositionEventNative(), type, init);
        e.Data = init.Data;
        return e;
    }

    public static string get_data(DomRealm dom, CompositionEventNative self) => self.Data;
}

/// <summary>DataTransferItemList (HTML §6.11.4) over the store's string items; files are not kept (no FileList is bound).</summary>
public static class DataTransferItemListImpl
{
    public static uint get_length(DomRealm dom, DataTransferItemListNative self) => (uint)self.Owner.Items.Count;

    public static DataTransferItemNative add(DomRealm dom, DataTransferItemListNative self, string data, string type)
    {
        if (!self.Owner.Writable)
            return null;
        string format = Ascii.Lower(type);
        if (self.Owner.Items.Exists(item => item.Format == format))
            throw DomError.NotSupported(dom, $"There is already a string item of type '{format}'.");
        self.Owner.Items.Add((format, data));
        return self.Item(format);
    }

    public static DataTransferItemNative add(DomRealm dom, DataTransferItemListNative self, FileNative data) => null;

    public static void remove(DomRealm dom, DataTransferItemListNative self, uint index)
    {
        if (!self.Owner.Writable)
            throw DomError.InvalidState(dom, "The data transfer is read-only.");
        if (index < self.Owner.Items.Count)
            self.Owner.Items.RemoveAt((int)index);
    }

    public static void clear(DomRealm dom, DataTransferItemListNative self)
    {
        if (self.Owner.Writable)
            self.Owner.Items.Clear();
    }
}

public static class DataTransferItemImpl
{
    private static string Data(DataTransferItemNative self)
    {
        foreach ((string format, string data) in self.Owner.Items)
        {
            if (format == self.Format)
                return data;
        }
        return null;
    }

    public static string get_kind(DomRealm dom, DataTransferItemNative self) => Data(self) == null ? "" : "string";
    public static string get_type(DomRealm dom, DataTransferItemNative self) => Data(self) == null ? "" : self.Format;

    /// <summary>getAsString (§6.11.5): the item's text to the callback, in a task.</summary>
    public static void getAsString(DomRealm dom, DataTransferItemNative self, JsFunction callback)
    {
        if (callback == null || Data(self) is not { } data)
            return;
        dom.Host?.QueueTask(() => callback.Call(JsValue.Undefined, [new JsValue((object)data)]));
    }

    public static FileNative getAsFile(DomRealm dom, DataTransferItemNative self) => null;
}
