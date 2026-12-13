namespace BlazorNative.Browser.JavaScript;

/// <summary>A script stopped by <see cref="Realm.RequestInterrupt"/>: not a JavaScript exception, so compiled
/// <c>catch</c> clauses rethrow it; <c>finally</c> blocks run, and stop again at their first check.</summary>
public sealed class ScriptTerminatedException() : Exception("script terminated");

public enum ErrorKind { Error, TypeError, RangeError, ReferenceError, SyntaxError, EvalError, URIError, AggregateError }

/// <summary>
/// A JavaScript exception crossing .NET frames. The runtime throws errors by kind and message, with no realm at hand;
/// the error object is made in the realm of the code that catches it (<see cref="GetValue"/>), or reported by kind and
/// message if nothing does.
/// </summary>
public sealed class JsException : Exception
{
    JsValue value;
    bool hasValue;
    public readonly ErrorKind Kind;
    readonly string text;

    public JsException(JsValue value) : base(null)
    {
        this.value = value;
        hasValue = true;
    }

    JsException(ErrorKind kind, string message) : base(null)
    {
        Kind = kind;
        text = message;
    }

    public static JsException TypeError(string message) => new(ErrorKind.TypeError, message);
    public static JsException RangeError(string message) => new(ErrorKind.RangeError, message);
    public static JsException ReferenceError(string message) => new(ErrorKind.ReferenceError, message);
    public static JsException SyntaxError(string message) => new(ErrorKind.SyntaxError, message);
    public static JsException URIError(string message) => new(ErrorKind.URIError, message);
    public static JsException Error(ErrorKind kind, string message) => new(kind, message);

    /// <summary>The thrown value; an error thrown by kind is made now, once, in <paramref name="realm"/>.</summary>
    public JsValue GetValue(Realm realm)
    {
        if (!hasValue)
        {
            value = realm.NewError(Kind, text);
            hasValue = true;
        }
        return value;
    }

    /// <summary>Whether the error was thrown by kind and not yet made into an object.</summary>
    public bool IsPending => !hasValue;

    public override string Message => hasValue ? Describe(value) : $"{Kind}: {text}";

    static string Describe(JsValue v)
    {
        if (v.O is JsObject o)
        {
            try
            {
                var name = o.Get("name");
                var message = o.Get("message");
                return $"{(name.IsString ? name.AsString : "Error")}: {(message.IsString ? message.AsString : Conversions.ToDisplayString(message))}";
            }
            catch (JsException)
            {
                return "[object]";
            }
        }
        return "Uncaught " + Conversions.ToDisplayString(v);
    }
}
