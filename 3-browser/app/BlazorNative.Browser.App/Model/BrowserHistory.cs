namespace BlazorNative.Browser.App.Model;

/// <summary>
/// A session history entry (HTML §7.4.1, simplified to one tab): its URL, the request that loads its document again,
/// the document it was made for, what script keeps in it and where the page was scrolled.
/// </summary>
public sealed class SessionEntry(Uri url, PageRequest request)
{
    public Uri Url { get; set; } = url;

    /// <summary>What loads the entry's document again (a form's POST resent as it was).</summary>
    public PageRequest Request { get; set; } = request;

    /// <summary>
    /// The document the entry belongs to (the content area's prepared page) while it is the one shown, so a traversal to
    /// another entry of it stays in the document; entries of a document no longer shown load it again.
    /// </summary>
    public object Document { get; set; }

    /// <summary>The serialized state script gave it (<c>pushState</c>), null for none.</summary>
    public object State { get; set; }

    public (double X, double Y) Scroll { get; set; }

    public string Title { get; set; }

    public override string ToString() => Url?.AbsoluteUri ?? "";
}

/// <summary>A tab's session history: its entries, in order, and which one is current.</summary>
public sealed class BrowserHistory
{
    private readonly List<SessionEntry> _entries = new List<SessionEntry>();

    public IReadOnlyList<SessionEntry> Entries => _entries;

    /// <summary>The entries' URLs, in order.</summary>
    public IReadOnlyList<Uri> Urls => _entries.Select(e => e.Url).ToList();

    /// <summary>The current entry's index; -1 while there is none.</summary>
    public int Index { get; private set; } = -1;

    public SessionEntry Current => Index >= 0 ? _entries[Index] : null;

    public bool CanGoBack => Index > 0;

    public bool CanGoForward => Index + 1 < _entries.Count;

    /// <summary>The entry <paramref name="delta"/> steps from the current one, or null past either end.</summary>
    public SessionEntry Peek(int delta) => Index + delta is int at && at >= 0 && at < _entries.Count ? _entries[at] : null;

    /// <summary>A new entry after the current one, those after it dropped, as a browser's are.</summary>
    public void Push(SessionEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _entries.RemoveRange(Index + 1, _entries.Count - Index - 1);
        _entries.Add(entry);
        Index = _entries.Count - 1;
    }

    /// <summary>Moves <paramref name="delta"/> entries and gives the entry now current.</summary>
    public SessionEntry Go(int delta)
    {
        if (Peek(delta) == null)
            throw new ArgumentOutOfRangeException(nameof(delta), $"no entry {delta} steps from {Index}");
        Index += delta;
        return Current;
    }

    /// <summary>The current entry replaced (a navigation with history handling "replace"); the first entry when there is none.</summary>
    public void Replace(SessionEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (Index < 0)
            Push(entry);
        else
            _entries[Index] = entry;
    }
}
