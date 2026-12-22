using System.Runtime.CompilerServices;
using BlazorNative.Browser.Web.Network;
using BlazorNative.Components;
using BlazorNative.Dom;
using BlazorNative.Html;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// What a page's <c>iframe</c>s show in the engine (Blazor Native's <see cref="DocumentFrames"/>): the view the browser made
/// of each frame's document, given to the frame once it is made (<see cref="DocumentFrames.Navigate"/>, which a resolver
/// answering later than it is asked uses, Mirror-Plan N10), never read synchronously as the engine asks (Tech-Debt B4).
/// A scripted page's frames are its scripting's navigables (<see cref="PageScripts"/> shows their documents); a page shown
/// with scripts off loads its frames' documents itself.
/// </summary>
internal static class PageFrames
{
    /// <summary>A frame's state: the view it shows, the source it was loaded for, the token its last view was given under, a source on its way.</summary>
    private sealed class FrameState
    {
        public DocumentView View;
        public string Source, Token, Loading;
        public PageResources Resources;
    }

    private static readonly ConditionalWeakTable<Element, FrameState> States = new ConditionalWeakTable<Element, FrameState>();
    private static int _tokens;

    /// <summary>A scripted page's frames: each shows what its navigable's active document's view is, nothing until there is one.</summary>
    public static readonly FrameResolver Scripted = static (frame, _) => States.TryGetValue(frame, out FrameState state) ? state.View : null;

    /// <summary>
    /// <paramref name="view"/> shown in <paramref name="frame"/> of <paramref name="host"/> from its next update: under a
    /// new token, as a link followed in the frame would be, so the engine resolves the frame again; a frame not shown yet
    /// takes it when first shown. A frame is asked for, as nothing in the page may have changed.
    /// </summary>
    public static void Show(DocumentView host, Element frame, DocumentView view, UiWindow window, FrameResolver nested = null)
    {
        view.Frames.Resolver = nested ?? Scripted;
        FrameState state = States.GetValue(frame, static _ => new FrameState());
        state.View = view;
        state.Token = "browser-frame:" + Interlocked.Increment(ref _tokens);
        host.Frames.Navigate(frame, state.Token);
        SizeAsPainted(host, frame, view);
        window.RequestAnimationFrame(static _ => { });
    }

    /// <summary>
    /// The view laid out now at the content box the host last painted the frame with, as the host's next update would lay
    /// it out: the frame's document is shown (and its <c>load</c> fires) before that update, and script reading its
    /// geometry or the viewport in between read 0 (a chart sized at 0 there was drawn again at its first resize).
    /// </summary>
    private static void SizeAsPainted(DocumentView host, Element frame, DocumentView view)
    {
        foreach (BlazorNative.Paint.DisplayFrame painted in host.List.Frames)
        {
            if (painted.Element != frame)
                continue;
            view.DeviceScale = host.DeviceScale;
            view.Preferences = host.Frames.PreferencesOf(frame);
            view.Update(painted.Content.Width, painted.Content.Height);
            return;
        }
    }

    /// <summary>
    /// A page shown with scripts off: a frame's source, or a link followed in it, fetched through the network layer as a
    /// frame's document after the page is shown, parsed, its sheets and fonts fetched, its view made on the UI thread and
    /// shown; meanwhile the frame shows what it showed.
    /// </summary>
    public static FrameResolver Static(WebNetwork network, UiWindow window, DocumentView host, Uri page) => (frame, source) =>
    {
        FrameState state = States.GetValue(frame, static _ => new FrameState());
        if (source == state.Token || source == state.Source || source == state.Loading || SynchronizationContext.Current is null)
            return state.View;
        state.Loading = source;
        _ = LoadAsync(network, window, host, page, frame, state, source);
        return state.View;
    };

    private static async Task LoadAsync(WebNetwork network, UiWindow window, DocumentView host, Uri page, Element frame, FrameState state, string source)
    {
        if (!Uri.TryCreate(page, source, out Uri url) || url.Scheme is not ("http" or "https" or "file"))
            return;
        var request = new WebRequest(url) { Destination = RequestDestination.Frame, Referrer = page, Initiator = Origin.Of(page), TopLevel = page };
        PageResources resources = null;
        try
        {
            Uri at;
            Document document;
            using (WebResponse response = await network.FetchAsync(request, CancellationToken.None))
            {
                byte[] body = await response.ReadAllAsync(CancellationToken.None);
                at = response.Url;
                document = HtmlParser.Parse(body, response.Charset, Path.GetFileName(at.AbsolutePath));
            }
            resources = new PageResources(network, at);
            await NativeContentArea.PrefetchAsync(document, at.AbsoluteUri, resources);
            DocumentView view = await DocumentLoader.LoadAsync(at.AbsoluteUri, document, window.Page.Text, resources, new Diagnostics());
            if (state.Loading != source || view == null || !frame.IsConnected)
            {
                resources.Cancel();
                return;
            }
            state.Resources?.Cancel();
            (state.Source, state.Loading, state.Resources) = (source, null, resources);
            Show(host, frame, view, window, Static(network, window, view, at));
        }
        catch (Exception e) when (e is NetworkException or IOException or OperationCanceledException)
        {
            resources?.Cancel();
            if (state.Loading == source)
                state.Loading = null;
        }
    }
}
