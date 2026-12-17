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
        if (value.O is ErrorObject e && e.StackSource == ErrorStacks.ThrownNext)
            e.StackSource = this;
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
            var error = realm.NewError(Kind, text);
            error.StackSource = this;
            value = new JsValue(error);
            hasValue = true;
        }
        return value;
    }

    /// <summary>The source position the first script frame of the error's stack was at, where the thrower knew it (a
    /// <c>throw</c> statement, a property site); -1 when not.</summary>
    internal int ThrowPosition = -1;

    /// <summary>The function whose <c>catch</c> first caught this, and the position it was at then: the last frame of the
    /// error's stack, whose function goes on running.</summary>
    internal FunctionCode CatchCode;
    internal int CatchPosition;

    /// <summary>The positions of the functions whose <c>finally</c> blocks ran as this unwound, innermost first: a
    /// <c>finally</c> block's calls move its function's position before the error's stack is read.</summary>
    internal List<(FunctionCode Code, int Position)> Finally;

    /// <summary>Gives the error a position for its first script frame (see <see cref="ThrowPosition"/>).</summary>
    internal JsException At(int position)
    {
        ThrowPosition = position;
        return this;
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
