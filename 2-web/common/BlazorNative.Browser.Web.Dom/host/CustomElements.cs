using System.Runtime.CompilerServices;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>A custom element definition (HTML §4.13.4): its names, constructor, prototype, observed attributes and lifecycle callbacks.</summary>
public sealed class CustomElementDefinition
{
    public DomRealm Dom;
    public string Name, LocalName;
    public JsFunction Constructor;
    public JsObject Prototype;
    public HashSet<string> Observed = new HashSet<string>(StringComparer.Ordinal);
    public JsFunction Connected, Disconnected, Adopted, AttributeChanged;
    public bool DisableShadow;

    /// <summary>The elements being upgraded, innermost last; null marks one whose constructor already returned it (HTML's "already constructed marker").</summary>
    public readonly List<Element> ConstructionStack = new List<Element>();
}

/// <summary>The window's <c>CustomElementRegistry</c> (HTML §4.13.4).</summary>
public sealed class CustomElementRegistryNative : DomNative
{
    public readonly Dictionary<string, CustomElementDefinition> ByName = new Dictionary<string, CustomElementDefinition>(StringComparer.Ordinal);
    public readonly Dictionary<JsObject, CustomElementDefinition> ByConstructor = new Dictionary<JsObject, CustomElementDefinition>(ReferenceEqualityComparer.Instance);
    public readonly Dictionary<string, PromiseCapability> WhenDefined = new Dictionary<string, PromiseCapability>(StringComparer.Ordinal);
    public bool Defining;
}

/// <summary>
/// Custom elements (HTML §4.13; Browser-Plan WP6): definition, upgrades, the HTML element constructors, and the lifecycle
/// reactions the bindings' mutations enqueue (connected, disconnected, attribute changed), run as the mutation ends.
/// </summary>
/// <remarks>
/// The HTML parser is the engine's, so an element it makes is upgraded at the next script point or the parse's end rather
/// than as its tag is read (Tech-Debt W26); <c>adoptedCallback</c> is not called, nor <c>:defined</c> matched.
/// </remarks>
public static class CustomElements
{
    private enum State : byte { Undefined, Failed, Custom }

    private sealed class ElementState
    {
        public State State;
        public CustomElementDefinition Definition;
    }

    private static readonly ConditionalWeakTable<Element, ElementState> States = new ConditionalWeakTable<Element, ElementState>();

    internal static void Forget(Element element) => States.Remove(element);

    /// <summary>Whether any realm of the process defined a custom element: until then the mutation hooks cost one read.</summary>
    private static volatile bool _any;

    private static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.Ordinal)
    {
        "annotation-xml", "color-profile", "font-face", "font-face-src", "font-face-uri", "font-face-format", "font-face-name", "missing-glyph",
    };

    /// <summary>"Valid custom element name" (HTML §4.13.2): lower-case ASCII start, a hyphen, no upper-case ASCII, not reserved.</summary>
    public static bool IsValidName(string name)
        => name.Length > 1 && name[0] is >= 'a' and <= 'z' && name.Contains('-') && !name.Any(c => c is >= 'A' and <= 'Z' || c is ' ' or '\t' or '\n' or '\f' or '\r' or '/' or '>' or '\0')
           && !Reserved.Contains(name);

    internal static CustomElementRegistryNative RegistryOf(DomRealm dom) => dom.CustomElements ??= Host.Make(dom, new CustomElementRegistryNative(), InterfaceIds.CustomElementRegistry);

    /// <summary>The definition an element is custom by; null for one that is not.</summary>
    public static CustomElementDefinition DefinitionOf(Element element) => States.TryGetValue(element, out ElementState s) && s.State == State.Custom ? s.Definition : null;

    /// <summary>"Look up a custom element definition" (HTML §4.13.4) for an HTML element of <paramref name="localName"/> and <c>is</c> value.</summary>
    private static CustomElementDefinition LookUp(DomRealm dom, string localName, string isValue)
    {
        if (dom.CustomElements is not { } registry)
            return null;
        if (registry.ByName.TryGetValue(localName, out CustomElementDefinition autonomous) && autonomous.LocalName == localName)
            return autonomous;
        return isValue != null && registry.ByName.TryGetValue(isValue, out CustomElementDefinition builtIn) && builtIn.LocalName == localName ? builtIn : null;
    }

    /// <summary>"Look up a custom element definition" (HTML §4.13.4): none in a document with no browsing context (DOMParser's, createHTMLDocument's, a template's contents owner).</summary>
    private static CustomElementDefinition LookUp(DomRealm dom, Element element)
        => element.Namespace != ElementNamespace.Html || element.Document.IsTemplateContentsOwner || !dom.StateOf(element.Document).HasBrowsingContext ? null
            : LookUp(dom, element.Document.Atoms.Name(element.Tag), element.GetAttribute("is"));

    // ---- define, get, whenDefined, upgrade

    internal static void Define(DomRealm dom, CustomElementRegistryNative registry, string name, JsFunction constructor, string extends)
    {
        if (!constructor.IsConstructor)
            throw JsException.TypeError("Failed to execute 'define' on 'CustomElementRegistry': The provided value is not a constructor.");
        if (!IsValidName(name))
            throw DomError.Syntax(dom, $"Failed to execute 'define' on 'CustomElementRegistry': \"{name}\" is not a valid custom element name");
        if (registry.ByName.ContainsKey(name))
            throw DomError.NotSupported(dom, $"Failed to execute 'define' on 'CustomElementRegistry': the name \"{name}\" has already been used with this registry");
        if (registry.ByConstructor.ContainsKey(constructor))
            throw DomError.NotSupported(dom, "Failed to execute 'define' on 'CustomElementRegistry': this constructor has already been used with this registry");
        string localName = name;
        if (extends != null)
        {
            if (IsValidName(extends))
                throw DomError.NotSupported(dom, $"Failed to execute 'define' on 'CustomElementRegistry': \"{extends}\" is a valid custom element name");
            if (Host.ElementInterfaceOf(dom, extends) == InterfaceIds.HTMLUnknownElement)
                throw DomError.NotSupported(dom, $"Failed to execute 'define' on 'CustomElementRegistry': \"{extends}\" is not an HTML element");
            localName = extends;
        }
        if (registry.Defining)
            throw DomError.NotSupported(dom, "Failed to execute 'define' on 'CustomElementRegistry': a definition is being made already");
        registry.Defining = true;
        var definition = new CustomElementDefinition { Dom = dom, Name = name, LocalName = localName, Constructor = constructor };
        try
        {
            definition.Prototype = constructor.Get("prototype").O as JsObject
                ?? throw JsException.TypeError("Failed to execute 'define' on 'CustomElementRegistry': The 'prototype' property of the constructor is not an object.");
            definition.Connected = Callback(definition.Prototype, "connectedCallback");
            definition.Disconnected = Callback(definition.Prototype, "disconnectedCallback");
            definition.Adopted = Callback(definition.Prototype, "adoptedCallback");
            definition.AttributeChanged = Callback(definition.Prototype, "attributeChangedCallback");
            if (definition.AttributeChanged != null && constructor.Get("observedAttributes") is { IsUndefined: false } observed)
            {
                foreach (string attribute in Idl.ToSequence(dom, observed, static (dom, x) => Idl.ToDomString(x), "Failed to execute 'define' on 'CustomElementRegistry': observedAttributes"))
                    definition.Observed.Add(attribute);
            }
            if (constructor.Get("disabledFeatures") is { IsUndefined: false } disabled)
                definition.DisableShadow = Idl.ToSequence(dom, disabled, static (dom, x) => Idl.ToDomString(x), "disabledFeatures").Contains("shadow");
        }
        finally
        {
            registry.Defining = false;
        }
        registry.ByName[name] = definition;
        registry.ByConstructor[constructor] = definition;
        _any = true;
        // The document's candidates, in shadow-including tree order (§4.13.4 define step 16).
        if (dom.Host?.Document is { } document)
            UpgradeTree(dom, document);
        if (registry.WhenDefined.Remove(name, out PromiseCapability waiting))
            waiting.Resolve(new JsValue(constructor));
    }

    private static JsFunction Callback(JsObject prototype, string name)
    {
        JsValue value = prototype.Get(name);
        if (value.IsUndefined)
            return null;
        return value.O as JsFunction ?? throw JsException.TypeError($"Failed to execute 'define' on 'CustomElementRegistry': The '{name}' property of the prototype is not a function.");
    }

    internal static JsValue WhenDefined(DomRealm dom, CustomElementRegistryNative registry, string name)
    {
        PromiseCapability capability = Promises.NewPromiseCapability(dom.Realm);
        if (!IsValidName(name))
        {
            capability.Reject(new JsValue(DomError.Syntax(dom, $"Failed to execute 'whenDefined' on 'CustomElementRegistry': \"{name}\" is not a valid custom element name").GetValue(dom.Realm)));
            return new JsValue(capability.Promise);
        }
        if (registry.ByName.TryGetValue(name, out CustomElementDefinition defined))
        {
            capability.Resolve(new JsValue(defined.Constructor));
            return new JsValue(capability.Promise);
        }
        if (!registry.WhenDefined.TryGetValue(name, out PromiseCapability waiting))
            registry.WhenDefined[name] = waiting = capability;
        return new JsValue(waiting.Promise);
    }

    /// <summary>"Try to upgrade" every element of <paramref name="root"/>'s shadow-including inclusive descendants, in tree order.</summary>
    internal static void UpgradeTree(DomRealm dom, Node root)
    {
        if (!_any || dom.CustomElements is not { ByName.Count: > 0 })
            return;
        // The parser's script points ask again and again: nothing to do while the tree and the definitions are as they were.
        if (root is Document document && dom.UpgradedAt == (document.TreeVersion, dom.CustomElements.ByName.Count))
            return;
        if (ShadowIncludingElements(root, MayUpgrade) is { } undefined)
        {
            foreach (Element element in undefined)
                TryUpgrade(dom, element);
        }
        if (root is Document scanned)
            dom.UpgradedAt = (scanned.TreeVersion, dom.CustomElements.ByName.Count);
    }

    /// <summary>The elements of <paramref name="root"/>'s shadow-including inclusive descendants for which
    /// <paramref name="wanted"/> holds, in shadow-including tree order (an element, its shadow tree, then its children);
    /// null for none.</summary>
    /// <remarks>A walk with a stack, allocating only for what it finds: a recursive iterator made an object per node and
    /// yielded each through every level above it, at every insertion and removal once a page had defined a custom element
    /// (650 MB a Speedometer run, sites/Speedometer-Plan.md "W46, third step"). <paramref name="wanted"/> must not change
    /// the tree.</remarks>
    private static List<Element> ShadowIncludingElements(Node root, Func<Element, bool> wanted)
    {
        if (root is not ParentNode)
            return null;
        List<Element> found = null;
        var pending = walk ??= new Stack<Node>();
        int bottom = pending.Count;
        pending.Push(root);
        while (pending.Count > bottom)
        {
            Node node = pending.Pop();
            if (node is Element element && wanted(element))
                (found ??= new List<Element>()).Add(element);
            if (node is not ParentNode parent)
                continue;
            for (Node child = parent.LastChild; child != null; child = child.PreviousSibling)
                pending.Push(child);
            if (node is Element { ShadowRoot: { } own })
                pending.Push(own);
        }
        return found;
    }

    [ThreadStatic]
    private static Stack<Node> walk;

    /// <summary>Whether an element not custom may become so: an HTML element whose name could be a definition's, or with
    /// an <c>is</c> value (a customized built-in).</summary>
    private static bool MayUpgrade(Element element)
        => DefinitionOf(element) is null && element.Namespace == ElementNamespace.Html
           && (element.Document.Atoms.Name(element.Tag).Contains('-') || element.GetAttribute("is") != null);

    /// <summary>"Try to upgrade" (HTML §4.13.5): an element not yet custom whose definition exists now is upgraded.</summary>
    internal static void TryUpgrade(DomRealm dom, Element element)
    {
        if (States.TryGetValue(element, out ElementState s) && s.State != State.Undefined)
            return;
        if (LookUp(dom, element) is { } definition)
            Upgrade(dom, element, definition);
    }

    /// <summary>
    /// "Upgrade" (HTML §4.13.5): the element's wrapper takes the definition's prototype, its constructor runs with the element
    /// on the construction stack, and the reactions of its observed attributes and its connection follow.
    /// </summary>
    private static void Upgrade(DomRealm dom, Element element, CustomElementDefinition definition)
    {
        ElementState state = States.GetValue(element, static _ => new ElementState());
        state.Definition = definition;
        var wrapper = (PlatformObject)Host.WrapperOf(dom, element);
        wrapper.SetPrototypeOf(definition.Prototype);
        definition.ConstructionStack.Add(element);
        try
        {
            JsObject made = definition.Constructor.Construct([], definition.Constructor);
            if (made != wrapper)
                throw JsException.TypeError("The custom element's constructor did not return the element being upgraded.");
            state.State = State.Custom;
            element.IsDefined = true;
        }
        catch (Exception e)
        {
            state.State = State.Failed;
            dom.ReportException(e);
            return;
        }
        finally
        {
            definition.ConstructionStack.RemoveAt(definition.ConstructionStack.Count - 1);
        }
        if (definition.AttributeChanged != null)
        {
            for (int i = 0; i < element.AttributeCount; i++)
            {
                string name = element.Document.Atoms.Name(element.AttributeName(i));
                if (definition.Observed.Contains(name))
                    Call(definition, definition.AttributeChanged, element, new JsValue(name), JsValue.Null, new JsValue(element.AttributeValue(i)), JsValue.Null);
            }
        }
        if (element.IsConnected && definition.Connected != null)
            Call(definition, definition.Connected, element);
    }

    /// <summary>
    /// The HTML element constructors (HTML §3.2.3, [HTMLConstructor]): <c>new.target</c>'s definition, then the element being
    /// upgraded (the construction stack's) with its prototype, or a new element of the definition's local name.
    /// </summary>
    public static JsObject HtmlConstruct(DomRealm dom, int interfaceId, JsObject newTarget)
    {
        if (newTarget == null || newTarget == dom.Interfaces[interfaceId].InterfaceObject)
            throw JsException.TypeError("Illegal constructor");
        if (dom.CustomElements is not { } registry || !registry.ByConstructor.TryGetValue(newTarget, out CustomElementDefinition definition))
            throw JsException.TypeError("Illegal constructor: the constructor is not a defined custom element's");
        bool autonomous = definition.LocalName == definition.Name;
        if (autonomous ? interfaceId != InterfaceIds.HTMLElement : Host.ElementInterfaceOf(dom, definition.LocalName) != interfaceId)
            throw JsException.TypeError("Illegal constructor: the custom element's base is another element interface");
        var prototype = newTarget.Get("prototype").O as JsObject ?? definition.Prototype;
        if (definition.ConstructionStack.Count == 0)
        {
            Document document = dom.CurrentDocument;
            Element created = document.CreateElement(document.Atoms.Intern(definition.LocalName));
            if (!autonomous)
                created.SetAttribute("is", definition.Name);
            States.GetValue(created, static _ => new ElementState()).Definition = definition;
            States.GetValue(created, static _ => new ElementState()).State = State.Custom;
            created.IsDefined = true;
            var made = (PlatformObject)Host.WrapperOf(dom, created);
            made.SetPrototypeOf(prototype);
            return made;
        }
        Element element = definition.ConstructionStack[^1];
        if (element == null)
            throw DomError.InvalidState(dom, "The custom element's constructor was called twice for one upgrade.");
        var wrapper = (PlatformObject)Host.WrapperOf(dom, element);
        wrapper.SetPrototypeOf(prototype);
        definition.ConstructionStack[^1] = null;
        return wrapper;
    }

    /// <summary>
    /// <c>document.createElement</c>'s custom element step (DOM §4.9 "create an element", synchronous): a defined name's
    /// constructor runs now; its element is the one created.
    /// </summary>
    internal static Element Created(DomRealm dom, Element element)
    {
        if (!_any || LookUp(dom, element) is not { } definition)
            return element;
        Upgrade(dom, element, definition);
        return element;
    }

    // ---- reactions from the bindings' mutations

    /// <summary>
    /// After <paramref name="node"/> was inserted: connected custom elements in it called, undefined ones upgraded. The
    /// elements are those it held when inserted (DOM §4.2.3 insert step 7.7): a callback that adds children (a component
    /// stamping its template) must not have them called again here, as they were when they were added.
    /// </summary>
    internal static void Inserted(Node node)
    {
        if (!_any || !node.IsConnected)
            return;
        if (ShadowIncludingElements(node, static e => DefinitionOf(e) is { Connected: not null } || MayUpgrade(e)) is not { } elements)
            return;
        foreach (Element element in elements)
        {
            if (DefinitionOf(element) is { } definition)
            {
                if (definition.Connected != null)
                    Call(definition, definition.Connected, element);
            }
            else if (WrapperRealm(element) is { } dom)
                TryUpgrade(dom, element);
        }
    }

    /// <summary>Before <paramref name="node"/> leaves a connected tree: its custom elements to call once it has (<see cref="Removed"/>).</summary>
    internal static List<Element> Leaving(Node node)
    {
        if (!_any || !node.IsConnected)
            return null;
        return ShadowIncludingElements(node, static e => DefinitionOf(e) is { Disconnected: not null });
    }

    internal static void Removed(List<Element> leaving)
    {
        if (leaving == null)
            return;
        foreach (Element element in leaving)
        {
            if (!element.IsConnected && DefinitionOf(element) is { } definition)
                Call(definition, definition.Disconnected, element);
        }
    }

    /// <summary>Whether a change of attribute <paramref name="name"/> on <paramref name="element"/> calls its <c>attributeChangedCallback</c>.</summary>
    internal static bool Observes(Element element, string name)
        => _any && DefinitionOf(element) is { AttributeChanged: not null } definition && definition.Observed.Contains(AttrNative.LocalOf(name));

    internal static void AttributeChanged(Element element, string name, string oldValue, string newValue)
    {
        if (DefinitionOf(element) is not { } definition)
            return;
        Call(definition, definition.AttributeChanged, element, new JsValue(AttrNative.LocalOf(name)), Value(oldValue), Value(newValue),
            AttrNative.NamespaceOf(name) is { } ns ? new JsValue(ns) : JsValue.Null);
    }

    private static JsValue Value(string value) => value == null ? JsValue.Null : new JsValue(value);

    private static DomRealm WrapperRealm(Element element) => (element.HostData as PlatformObject ?? element.Document.HostData as PlatformObject)?.Info.Dom;

    private static void Call(CustomElementDefinition definition, JsFunction callback, Element element, params JsValue[] arguments)
    {
        try
        {
            callback.Call(Host.WrapperOf(definition.Dom, element), arguments);
        }
        catch (Exception e)
        {
            definition.Dom.ReportException(e);
        }
    }
}

public static class CustomElementRegistryImpl
{
    public static void define(DomRealm dom, CustomElementRegistryNative self, string name, JsFunction constructor, Dict_ElementDefinitionOptions options)
        => CustomElements.Define(dom, self, name, constructor, options.Extends);

    public static JsValue get(DomRealm dom, CustomElementRegistryNative self, string name)
        => self.ByName.TryGetValue(name, out CustomElementDefinition definition) ? new JsValue(definition.Constructor) : JsValue.Undefined;

    public static string getName(DomRealm dom, CustomElementRegistryNative self, JsFunction constructor)
        => self.ByConstructor.TryGetValue(constructor, out CustomElementDefinition definition) ? definition.Name : null;

    public static JsValue whenDefined(DomRealm dom, CustomElementRegistryNative self, string name) => CustomElements.WhenDefined(dom, self, name);

    public static void upgrade(DomRealm dom, CustomElementRegistryNative self, Node root) => CustomElements.UpgradeTree(dom, root);
}

public static partial class WindowImpl
{
    public static CustomElementRegistryNative get_customElements(DomRealm dom, JsObject self) => CustomElements.RegistryOf(dom);
}
