using BlazorNative.Browser.JavaScript;
using BlazorNative.Dom;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>A <c>DOMTokenList</c> (DOM §7.1) over an element's attribute (<c>class</c> for <c>classList</c>): its ordered set of tokens, read from the attribute each time.</summary>
public sealed class DOMTokenListNative(Element element, int atom, string name) : LegacyNative
{
    public Element Element => element;
    public int Atom => atom;
    public string AttributeName => name;
    public override bool HasIndexedProperties => true;

    public string Value => Reflection.GetString(element, atom, name);

    public List<string> Tokens() => Ascii.Tokens(Reflection.Get(element, atom, name));

    public void Update(List<string> tokens)
    {
        if (Reflection.Get(element, atom, name) == null && tokens.Count == 0)
            return;
        Reflection.SetString(element, atom, name, string.Join(' ', tokens));
    }

    public override int Length => Tokens().Count;

    public override bool TryGetIndexed(uint index, out JsValue value)
    {
        List<string> tokens = Tokens();
        value = index < tokens.Count ? new JsValue((object)tokens[(int)index]) : default;
        return index < tokens.Count;
    }
}

public static class DOMTokenListImpl
{
    public static DOMTokenListNative Make(DomRealm dom, Element element, int atom, string name) => Host.Make(dom, new DOMTokenListNative(element, atom, name), InterfaceIds.DOMTokenList);

    /// <summary>A reflected DOMTokenList attribute's object ([SameObject]).</summary>
    public static JsValue For(DomRealm dom, Element element, int atom, string name) => new JsValue(Make(dom, element, atom, name).Wrapper);

    private static void Check(DomRealm dom, string token)
    {
        if (token.Length == 0)
            throw DomError.Syntax(dom, "The token is empty.");
        if (token.IndexOfAny([' ', '\t', '\n', '\f', '\r']) >= 0)
            throw DomError.InvalidCharacter(dom, $"The token '{token}' contains white space.");
    }

    public static uint get_length(DomRealm dom, DOMTokenListNative self) => (uint)self.Length;

    public static string item(DomRealm dom, DOMTokenListNative self, uint index)
    {
        List<string> tokens = self.Tokens();
        return index < tokens.Count ? tokens[(int)index] : null;
    }

    public static bool contains(DomRealm dom, DOMTokenListNative self, string token) => self.Tokens().Contains(token);

    public static void add(DomRealm dom, DOMTokenListNative self, string[] tokens)
    {
        foreach (string t in tokens)
            Check(dom, t);
        List<string> set = self.Tokens();
        foreach (string t in tokens)
        {
            if (!set.Contains(t))
                set.Add(t);
        }
        self.Update(set);
    }

    public static void remove(DomRealm dom, DOMTokenListNative self, string[] tokens)
    {
        foreach (string t in tokens)
            Check(dom, t);
        List<string> set = self.Tokens();
        foreach (string t in tokens)
            set.Remove(t);
        self.Update(set);
    }

    public static bool toggle(DomRealm dom, DOMTokenListNative self, string token, bool? force)
    {
        Check(dom, token);
        List<string> set = self.Tokens();
        if (set.Contains(token))
        {
            if (force == true)
                return true;
            set.Remove(token);
            self.Update(set);
            return false;
        }
        if (force == false)
            return false;
        set.Add(token);
        self.Update(set);
        return true;
    }

    public static bool replace(DomRealm dom, DOMTokenListNative self, string token, string newToken)
    {
        Check(dom, token);
        Check(dom, newToken);
        List<string> set = self.Tokens();
        int at = set.IndexOf(token);
        if (at < 0)
            return false;
        if (set.Contains(newToken))
            set.RemoveAt(at);
        else
            set[at] = newToken;
        self.Update(set);
        return true;
    }

    /// <summary>"The supported tokens" of the attribute (HTML §4.6.6, §4.8.5): a link's, an anchor's or a form's <c>rel</c>, an iframe's <c>sandbox</c>; ASCII case-insensitive.</summary>
    public static bool supports(DomRealm dom, DOMTokenListNative self, string token)
    {
        string[] supported = (self.Element.Tag, self.AttributeName) switch
        {
            (KnownAtoms.Link, "rel") => ["alternate", "dns-prefetch", "expect", "icon", "manifest", "modulepreload", "next", "pingback", "preconnect", "prefetch", "preload", "search", "stylesheet"],
            (KnownAtoms.A or KnownAtoms.Area or KnownAtoms.Form, "rel") => ["noreferrer", "noopener", "opener"],
            (KnownAtoms.Iframe, "sandbox") => ["allow-downloads", "allow-forms", "allow-modals", "allow-orientation-lock", "allow-pointer-lock", "allow-popups", "allow-popups-to-escape-sandbox", "allow-presentation", "allow-same-origin", "allow-scripts", "allow-top-navigation", "allow-top-navigation-by-user-activation", "allow-top-navigation-to-custom-protocols"],
            _ => throw JsException.TypeError("This DOMTokenList has no supported tokens."),
        };
        return Array.IndexOf(supported, Ascii.Lower(token)) >= 0;
    }

    public static string get_value(DomRealm dom, DOMTokenListNative self) => self.Value;
    public static void set_value(DomRealm dom, DOMTokenListNative self, string value) => Reflection.SetString(self.Element, self.Atom, self.AttributeName, value);
    public static string toString(DomRealm dom, DOMTokenListNative self) => self.Value;
}

/// <summary><c>dataset</c> (HTML §3.2.6.1): the element's <c>data-*</c> attributes by camel-cased name, live, read and written as named properties.</summary>
public sealed class DOMStringMapNative(Element element) : LegacyNative
{
    public override bool HasNamedProperties => true;
    public override bool HasNamedSetter => true;
    public override bool HasNamedDeleter => true;
    public override bool OverrideBuiltIns => true;

    /// <summary>A property name's attribute: each upper-case ASCII letter after a dash is invalid, else <c>-x</c>; null when the name has <c>-a</c> to <c>-z</c>.</summary>
    private static string AttributeOf(string name)
    {
        for (int i = 0; i + 1 < name.Length; i++)
        {
            if (name[i] == '-' && name[i + 1] is >= 'a' and <= 'z')
                return null;
        }
        var text = new System.Text.StringBuilder("data-");
        foreach (char c in name)
        {
            if (c is >= 'A' and <= 'Z')
                text.Append('-').Append((char)(c + 32));
            else
                text.Append(c);
        }
        return text.ToString();
    }

    private static string PropertyOf(string attribute)
    {
        var text = new System.Text.StringBuilder();
        string rest = attribute[5..];
        for (int i = 0; i < rest.Length; i++)
        {
            if (rest[i] == '-' && i + 1 < rest.Length && rest[i + 1] is >= 'a' and <= 'z')
                text.Append((char)(rest[++i] - 32));
            else
                text.Append(rest[i]);
        }
        return text.ToString();
    }

    public override bool IsSupportedName(string name) => AttributeOf(name) is { } a && element.GetAttribute(a) != null;

    public override bool TryGetNamed(string name, out JsValue value)
    {
        string v = AttributeOf(name) is { } a ? element.GetAttribute(a) : null;
        value = v == null ? default : new JsValue((object)v);
        return v != null;
    }

    public override void SetNamed(string name, JsValue value)
    {
        for (int i = 0; i + 1 < name.Length; i++)
        {
            if (name[i] == '-' && name[i + 1] is >= 'a' and <= 'z')
                throw DomError.Syntax(Wrapper.Info.Dom, $"'{name}' is not a valid dataset name.");
        }
        string attribute = AttributeOf(name);
        if (!Names.IsValidAttributeLocalName(attribute))
            throw DomError.InvalidCharacter(Wrapper.Info.Dom, $"'{attribute}' is not a valid attribute name.");
        Mutations.SetAttribute(element, attribute, Idl.ToDomString(value));
    }

    public override bool DeleteNamed(string name)
    {
        if (AttributeOf(name) is { } a)
            Mutations.RemoveAttribute(element, a);
        return true;
    }

    public override IEnumerable<string> SupportedNames()
    {
        for (int i = 0; i < element.AttributeCount; i++)
        {
            string name = element.Document.Atoms.Name(element.AttributeName(i));
            if (name.StartsWith("data-", StringComparison.Ordinal) && !name.AsSpan(5).ContainsAny('A', 'Z'))
                yield return PropertyOf(name);
        }
    }
}
