using BlazorNative.Browser.Web.Dom;

namespace BlazorNative.Browser.Web.Scripting;

/// <summary>
/// The navigable of a page with no browser around it (a test's, the web-platform-tests'): a session history of the
/// page's own entries, traversed within the page; navigations to other documents go nowhere (<see cref="Navigations"/>
/// records them).
/// </summary>
public sealed class LocalNavigable : INavigable
{
    private readonly List<(Uri Url, object State)> _entries = [(null, null)];
    private int _index;

    /// <summary>The page to restore traversed entries in; set once it exists.</summary>
    public PageScripting Page { get; set; }

    public List<NavigationRequest> Navigations { get; } = [];

    public int Reloads { get; private set; }

    public int HistoryLength => _entries.Count;

    public void SetEntry(Uri url, object state, bool replace)
    {
        if (!replace)
        {
            _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);
            _entries.Add((url, state));
            _index++;
        }
        else
            _entries[_index] = (url, state);
    }

    public void Navigate(NavigationRequest request) => Navigations.Add(request);

    public void Reload() => Reloads++;

    public void Traverse(int delta)
    {
        int target = _index + delta;
        if (target < 0 || target >= _entries.Count || Page == null)
            return;
        _index = target;
        (Uri url, object state) = _entries[target];
        Page.Restore(url ?? Page.InitialUrl, state, fire: true);
    }
}
