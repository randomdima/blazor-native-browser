using System.Runtime.CompilerServices;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>A <c>MutationObserver</c> (DOM §4.3.1): its callback, record queue and the nodes it observes.</summary>
public sealed class MutationObserverNative : DomNative
{
    public DomRealm Dom;
    public JsFunction Callback;
    public long Order;
    public readonly List<MutationRecordNative> Records = new List<MutationRecordNative>();

    /// <summary>The nodes it observes (held weakly, as the spec's node list is), so disconnect can find its registrations.</summary>
    public readonly List<WeakReference<Node>> Nodes = new List<WeakReference<Node>>();
}

/// <summary>A registered observer (§4.3): the observer and its options; for a transient one, the registration it came from.</summary>
internal sealed class Registration(MutationObserverNative observer, Dict_MutationObserverInit options, Registration source = null)
{
    public readonly MutationObserverNative Observer = observer;
    public Dict_MutationObserverInit Options = options;
    public readonly Registration Source = source;
}

/// <summary>A <c>MutationRecord</c> (§4.3.3).</summary>
public sealed class MutationRecordNative : DomNative
{
    public string Type = "";
    public Node Target, PreviousSibling, NextSibling;
    public Node[] Added = [], Removed = [];
    public string AttributeName, AttributeNamespace, OldValue;
}

/// <summary>
/// Queuing mutation records (DOM §4.3.2) from the bindings' mutations: insertions and removals (<see cref="Tree"/>),
/// attribute changes, character data changes. The parser's and the engine's own changes (form controls' state, the
/// mirror) are not observed.
/// </summary>
/// <remarks>Free while nothing is observed: <see cref="Active"/> is one read, and no record is made.</remarks>
public static class Mutations
{
    private static readonly ConditionalWeakTable<Node, List<Registration>> Observed = new ConditionalWeakTable<Node, List<Registration>>();
    private static int _registrations;

    internal static void Forget(Node node)
    {
        if (Observed.TryGetValue(node, out List<Registration> list) && Observed.Remove(node))
            Registered(-list.Count);
    }

    /// <summary>Whether any node of any realm has a registered observer.</summary>
    public static bool Active
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Volatile.Read(ref _registrations) > 0;
    }

    internal static List<Registration> Of(Node node, bool make)
        => make ? Observed.GetValue(node, static _ => new List<Registration>()) : Observed.TryGetValue(node, out List<Registration> list) ? list : null;

    internal static void Registered(int delta) => Interlocked.Add(ref _registrations, delta);

    /// <summary>"Queue a tree mutation record" (§4.3.2) for <paramref name="target"/>; nothing when no node changed.</summary>
    public static void ChildList(Node target, Node[] added, Node[] removed, Node previous, Node next)
    {
        if (Active && (added.Length > 0 || removed.Length > 0))
            Queue("childList", target, null, null, null, added, removed, previous, next);
    }

    /// <summary>Before attribute <paramref name="qualifiedName"/> of <paramref name="e"/> changes or goes: its old value read now.</summary>
    public static void Attribute(Element e, string qualifiedName)
    {
        if (Active)
            Queue("attributes", e, AttrNative.LocalOf(qualifiedName), AttrNative.NamespaceOf(qualifiedName), e.GetAttribute(qualifiedName), [], [], null, null);
    }

    /// <summary>Sets an attribute as the bindings do, its record queued.</summary>
    public static void SetAttribute(Element e, string qualifiedName, string value)
    {
        Attribute(e, qualifiedName);
        bool observed = CustomElements.Observes(e, qualifiedName);
        string old = observed ? e.GetAttribute(qualifiedName) : null;
        e.SetAttribute(qualifiedName, value);
        if (observed)
            CustomElements.AttributeChanged(e, qualifiedName, old, value);
    }

    public static void SetAttribute(Element e, int atom, string value) => SetAttribute(e, e.Document.Atoms.Name(atom), value);

    /// <summary>Removes an attribute as the bindings do, its record queued when there was one.</summary>
    public static bool RemoveAttribute(Element e, string qualifiedName)
    {
        string old = e.GetAttribute(qualifiedName);
        if (old == null)
            return false;
        if (Active)
            Attribute(e, qualifiedName);
        e.RemoveAttribute(qualifiedName);
        if (CustomElements.Observes(e, qualifiedName))
            CustomElements.AttributeChanged(e, qualifiedName, old, null);
        return true;
    }

    public static bool RemoveAttribute(Element e, int atom) => RemoveAttribute(e, e.Document.Atoms.Name(atom));

    /// <summary>Before <paramref name="node"/>'s data is replaced: its old data read now.</summary>
    public static void CharacterData(Node node)
    {
        if (Active)
            Queue("characterData", node, null, null, CharacterDataImpl.Data(node), [], [], null, null);
    }

    /// <summary>"Remove" (§4.2.3) step 15: <paramref name="child"/> keeps the subtree observers of <paramref name="parent"/>'s inclusive ancestors until they are next notified.</summary>
    public static void Removing(Node child, Node parent)
    {
        if (!Active)
            return;
        for (Node n = parent; n != null; n = n.Parent)
        {
            if (Of(n, make: false) is not { } list)
                continue;
            foreach (Registration r in list.ToArray())
            {
                if (r.Options.Subtree)
                {
                    Of(child, make: true).Add(new Registration(r.Observer, r.Options, r));
                    Registered(1);
                }
            }
        }
    }

    /// <summary>"Queue a mutation record" (§4.3.2): each interested observer gets one, its old value as it asked; then the microtask.</summary>
    private static void Queue(string type, Node target, string name, string ns, string oldValue, Node[] added, Node[] removed, Node previous, Node next)
    {
        Dictionary<MutationObserverNative, string> interested = null;
        for (Node n = target; n != null; n = n.Parent)
        {
            if (Of(n, make: false) is not { Count: > 0 } list)
                continue;
            foreach (Registration r in list)
            {
                Dict_MutationObserverInit o = r.Options;
                if (n != target && !o.Subtree)
                    continue;
                if (type == "attributes" && (o.Attributes != true || o.HasAttributeFilter && (ns != null || !o.AttributeFilter.Contains(name))))
                    continue;
                if (type == "characterData" && o.CharacterData != true || type == "childList" && !o.ChildList)
                    continue;
                interested ??= new Dictionary<MutationObserverNative, string>(ReferenceEqualityComparer.Instance);
                interested.TryAdd(r.Observer, null);
                if (type == "attributes" && o.AttributeOldValue == true || type == "characterData" && o.CharacterDataOldValue == true)
                    interested[r.Observer] = oldValue;
            }
        }
        if (interested == null)
            return;
        foreach ((MutationObserverNative observer, string old) in interested)
        {
            observer.Records.Add(Host.Make(observer.Dom, new MutationRecordNative
            {
                Type = type, Target = target, AttributeName = name, AttributeNamespace = ns, OldValue = old,
                Added = added, Removed = removed, PreviousSibling = previous, NextSibling = next,
            }, InterfaceIds.MutationRecord));
            observer.Dom.PendingObservers.Add(observer);
            QueueMicrotask(observer.Dom);
        }
    }

    /// <summary>"Queue a mutation observer microtask" (§4.3.2): once per realm until it runs.</summary>
    private static void QueueMicrotask(DomRealm dom)
    {
        if (dom.MutationMicrotaskQueued)
            return;
        dom.MutationMicrotaskQueued = true;
        dom.Realm.Jobs.Enqueue(dom.Realm, () => Notify(dom));
    }

    /// <summary>
    /// "Notify mutation observers" (§4.3.2): each observer with records, in the order they were made, called with them.
    /// Only those with records are walked, not every observer of the agent: one with none keeps its transient registrations
    /// until it next has some.
    /// </summary>
    private static void Notify(DomRealm dom)
    {
        dom.MutationMicrotaskQueued = false;
        MutationObserverNative[] observers = [.. dom.PendingObservers.OrderBy(o => o.Order)];
        dom.PendingObservers.Clear();
        foreach (MutationObserverNative mo in observers)
        {
            MutationRecordNative[] records = Take(mo);
            RemoveTransients(mo);
            if (records.Length == 0)
                continue;
            try
            {
                JsValue list = Idl.FromSequence(dom, records, static (dom, r) => Host.Wrap(dom, r));
                mo.Callback.Call(mo.Wrapper, [list, new JsValue(mo.Wrapper)]);
            }
            catch (Exception e)
            {
                dom.ReportException(e);
            }
        }
    }

    internal static MutationRecordNative[] Take(MutationObserverNative mo)
    {
        MutationRecordNative[] records = [.. mo.Records];
        mo.Records.Clear();
        return records;
    }

    private static void RemoveTransients(MutationObserverNative mo)
    {
        foreach (WeakReference<Node> weak in mo.Nodes)
        {
            if (weak.TryGetTarget(out Node node) && Of(node, make: false) is { } list)
                Registered(-list.RemoveAll(r => r.Observer == mo && r.Source != null));
        }
    }
}

public static class MutationObserverImpl
{
    private static long _order;

    public static MutationObserverNative Construct(DomRealm dom, JsFunction callback)
        => new MutationObserverNative { Dom = dom, Callback = callback, Order = Interlocked.Increment(ref _order) };

    /// <summary>observe (§4.3.1): the options checked and completed, then a registration on <paramref name="target"/>, or its options replaced.</summary>
    public static void observe(DomRealm dom, MutationObserverNative self, Node target, Dict_MutationObserverInit options)
    {
        if ((options.AttributeOldValue != null || options.HasAttributeFilter) && options.Attributes == null)
            options.Attributes = true;
        if (options.CharacterDataOldValue != null && options.CharacterData == null)
            options.CharacterData = true;
        if (!options.ChildList && options.Attributes != true && options.CharacterData != true)
            throw JsException.TypeError("Failed to execute 'observe' on 'MutationObserver': The options object must set at least one of 'attributes', 'characterData', or 'childList' to true.");
        if (options.AttributeOldValue == true && options.Attributes != true)
            throw JsException.TypeError("Failed to execute 'observe' on 'MutationObserver': The options object may only set 'attributeOldValue' to true when 'attributes' is true or not present.");
        if (options.HasAttributeFilter && options.Attributes != true)
            throw JsException.TypeError("Failed to execute 'observe' on 'MutationObserver': The options object may only set 'attributeFilter' when 'attributes' is true or not present.");
        if (options.CharacterDataOldValue == true && options.CharacterData != true)
            throw JsException.TypeError("Failed to execute 'observe' on 'MutationObserver': The options object may only set 'characterDataOldValue' to true when 'characterData' is true or not present.");
        List<Registration> list = Mutations.Of(target, make: true);
        if (list.Find(r => r.Observer == self && r.Source == null) is { } existing)
        {
            foreach (WeakReference<Node> weak in self.Nodes)
            {
                if (weak.TryGetTarget(out Node node) && Mutations.Of(node, make: false) is { } l)
                    Mutations.Registered(-l.RemoveAll(r => r.Observer == self && r.Source == existing));
            }
            existing.Options = options;
            return;
        }
        list.Add(new Registration(self, options));
        Mutations.Registered(1);
        self.Nodes.Add(new WeakReference<Node>(target));
    }

    /// <summary>disconnect (§4.3.1): every registration of it gone, its records dropped.</summary>
    public static void disconnect(DomRealm dom, MutationObserverNative self)
    {
        foreach (WeakReference<Node> weak in self.Nodes)
        {
            if (weak.TryGetTarget(out Node node) && Mutations.Of(node, make: false) is { } list)
                Mutations.Registered(-list.RemoveAll(r => r.Observer == self));
        }
        self.Nodes.Clear();
        self.Records.Clear();
    }

    public static MutationRecordNative[] takeRecords(DomRealm dom, MutationObserverNative self) => Mutations.Take(self);
}

public static class MutationRecordImpl
{
    public static string get_type(DomRealm dom, MutationRecordNative self) => self.Type;
    public static Node get_target(DomRealm dom, MutationRecordNative self) => self.Target;
    public static NodeListNative get_addedNodes(DomRealm dom, MutationRecordNative self) => Host.Make(dom, new StaticNodeList(self.Added), InterfaceIds.NodeList);
    public static NodeListNative get_removedNodes(DomRealm dom, MutationRecordNative self) => Host.Make(dom, new StaticNodeList(self.Removed), InterfaceIds.NodeList);
    public static Node get_previousSibling(DomRealm dom, MutationRecordNative self) => self.PreviousSibling;
    public static Node get_nextSibling(DomRealm dom, MutationRecordNative self) => self.NextSibling;
    public static string get_attributeName(DomRealm dom, MutationRecordNative self) => self.AttributeName;
    public static string get_attributeNamespace(DomRealm dom, MutationRecordNative self) => self.AttributeNamespace;
    public static string get_oldValue(DomRealm dom, MutationRecordNative self) => self.OldValue;
}
