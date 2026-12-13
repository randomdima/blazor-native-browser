using BlazorNative.Browser.JavaScript;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>A <c>DOMException</c> (Web IDL §3.14.1): its name, message and legacy code.</summary>
public sealed class DomExceptionNative : DomNative
{
    public string Name { get; init; } = "Error";
    public string Message { get; init; } = "";

    /// <summary>The legacy code of a name in Web IDL's table, else 0.</summary>
    public int Code => Names.IndexOf(Name) is var i and >= 0 ? Codes[i] : 0;

    private static readonly List<string> Names =
    [
        "IndexSizeError", "HierarchyRequestError", "WrongDocumentError", "InvalidCharacterError", "NoModificationAllowedError", "NotFoundError",
        "NotSupportedError", "InUseAttributeError", "InvalidStateError", "SyntaxError", "InvalidModificationError", "NamespaceError",
        "InvalidAccessError", "TypeMismatchError", "SecurityError", "NetworkError", "AbortError", "URLMismatchError", "QuotaExceededError",
        "TimeoutError", "InvalidNodeTypeError", "DataCloneError",
    ];

    private static readonly int[] Codes = [1, 3, 4, 5, 7, 8, 9, 10, 11, 12, 13, 14, 15, 17, 18, 19, 20, 21, 22, 23, 24, 25];
}

public static class DOMExceptionImpl
{
    public static DomExceptionNative Construct(DomRealm dom, string message, string name) => new DomExceptionNative { Message = message, Name = name };

    public static string get_name(DomRealm dom, DomExceptionNative self) => self.Name;
    public static string get_message(DomRealm dom, DomExceptionNative self) => self.Message;
    public static ushort get_code(DomRealm dom, DomExceptionNative self) => (ushort)self.Code;

    /// <summary>DOMException.prototype's [[Prototype]] is %Error.prototype% (Web IDL §3.14.1).</summary>
    internal static void Install(DomRealm dom) => dom.Interfaces[InterfaceIds.DOMException].Prototype.SetPrototypeOf(dom.Realm.ErrorPrototype);
}

/// <summary>Throwing DOM errors by the DOM's names (Browser-Requirements WR42: the bindings check what the spec checks and name the failure).</summary>
public static class DomError
{
    public static JsException Make(DomRealm dom, string name, string message)
    {
        DomExceptionNative e = Host.Make(dom, new DomExceptionNative { Name = name, Message = message }, InterfaceIds.DOMException);
        return new JsException(new JsValue(e.Wrapper));
    }

    public static JsException HierarchyRequest(DomRealm dom, string message) => Make(dom, "HierarchyRequestError", message);
    public static JsException NotFound(DomRealm dom, string message) => Make(dom, "NotFoundError", message);
    public static JsException InvalidCharacter(DomRealm dom, string message) => Make(dom, "InvalidCharacterError", message);
    public static JsException Syntax(DomRealm dom, string message) => Make(dom, "SyntaxError", message);
    public static JsException NotSupported(DomRealm dom, string message) => Make(dom, "NotSupportedError", message);
    public static JsException InvalidState(DomRealm dom, string message) => Make(dom, "InvalidStateError", message);
    public static JsException IndexSize(DomRealm dom, string message) => Make(dom, "IndexSizeError", message);
    public static JsException Namespace(DomRealm dom, string message) => Make(dom, "NamespaceError", message);
    public static JsException InUseAttribute(DomRealm dom, string message) => Make(dom, "InUseAttributeError", message);
    public static JsException Security(DomRealm dom, string message) => Make(dom, "SecurityError", message);
    public static JsException DataClone(DomRealm dom, string message) => Make(dom, "DataCloneError", message);
    public static JsException InvalidAccess(DomRealm dom, string message) => Make(dom, "InvalidAccessError", message);
}
