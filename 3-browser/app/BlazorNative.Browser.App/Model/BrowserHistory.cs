namespace BlazorNative.Browser.App.Model;

/// <summary>A tab's session history: the pages shown, in order, and which one is current.</summary>
/// <remarks>Entries are URLs only; WP3 adds what script keeps in them (state, titles, scroll positions).</remarks>
public sealed class BrowserHistory
{
    private readonly List<Uri> _entries = new List<Uri>();

    public IReadOnlyList<Uri> Entries => _entries;

    /// <summary>The current entry's index; -1 while there is none.</summary>
    public int Index { get; private set; } = -1;

    public Uri Current => Index >= 0 ? _entries[Index] : null;

    public bool CanGoBack => Index > 0;

    public bool CanGoForward => Index + 1 < _entries.Count;

    /// <summary>The entry <paramref name="delta"/> steps from the current one, or null past either end.</summary>
    public Uri Peek(int delta) => Index + delta is int at && at >= 0 && at < _entries.Count ? _entries[at] : null;

    /// <summary>A new page shown: the entries after the current one are dropped, as a browser's are.</summary>
    public void Push(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        _entries.RemoveRange(Index + 1, _entries.Count - Index - 1);
        _entries.Add(url);
        Index = _entries.Count - 1;
    }

    /// <summary>Moves <paramref name="delta"/> entries and gives the URL now current (where a redirect may have led: <see cref="Replace"/>).</summary>
    public Uri Go(int delta)
    {
        if (Peek(delta) == null)
            throw new ArgumentOutOfRangeException(nameof(delta), $"no entry {delta} steps from {Index}");
        Index += delta;
        return Current;
    }

    /// <summary>The current entry's URL replaced: a reload or a history step that was redirected.</summary>
    public void Replace(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (Index < 0)
            Push(url);
        else
            _entries[Index] = url;
    }
}
