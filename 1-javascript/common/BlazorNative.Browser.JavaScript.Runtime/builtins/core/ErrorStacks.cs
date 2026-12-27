using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>A script function's frame in an error's stack: its code and the source position it was at.</summary>
public readonly record struct ScriptFrame(FunctionCode Code, int Position);

/// <summary>
/// Error stacks as V8 writes them, <c>Name: message\n    at fn (url:line:col)</c> (Browser-Plan "Error stacks"): the
/// frames are the .NET stack's frames that run compiled script, each mapped to its function's code by
/// <see cref="Register"/>, at the position its code last stored (<see cref="FunctionCode.Position"/>).
/// </summary>
/// <remarks>
/// An error a <c>throw new</c> makes, or one the runtime throws, walks no stack when made: its exception's own trace,
/// which the runtime records as it unwinds, gives its frames when <c>stack</c> is first read, from the throw to the first
/// <c>catch</c>. Any other error walks the stack when made (V8's moment), the costly path. <c>stack</c> is an accessor
/// on %Error.prototype% (the error-stack-accessor proposal's and SpiderMonkey's place, not V8's own property), so making
/// an error adds no property.
/// </remarks>
public static class ErrorStacks
{
    /// <summary>An error a <c>throw new</c> made, before its exception exists: the exception takes its stack.</summary>
    internal static readonly object ThrownNext = new();
    /// <summary><c>Error.stackTraceLimit</c> was not a number when the error was made: it has no stack.</summary>
    static readonly object NoStack = new();

    const int DefaultLimit = 10;

    // ---- which function a .NET frame runs

    sealed class Entry(FunctionCode code, bool body)
    {
        public readonly FunctionCode Code = code;
        public readonly bool Body = body;
    }

    static readonly ConditionalWeakTable<DynamicMethod, Entry> DynamicMethods = [];
    /// <summary>Emitted types' methods by name: a stack frame's <see cref="MethodInfo"/> may be another instance than the
    /// one registered once reflection's cache of the type was dropped. Weak, as a cached image's type is shared by every
    /// realm that loads it (the latest one's code is found).</summary>
    static readonly ConditionalWeakTable<Type, MethodCodes> TypeMethods = [];

    /// <summary>One type's methods' codes: the first in fields, as nearly every tier-0 batch's type has one method and a
    /// page makes thousands (Memory-Plan ME25).</summary>
    sealed class MethodCodes
    {
        string name;
        WeakReference<FunctionCode> code;
        bool body;
        Dictionary<string, (WeakReference<FunctionCode> Code, bool Body)> others;

        public void Set(string method, FunctionCode of, bool isBody)
        {
            lock (this)
            {
                if (name is null || name == method)
                    (name, code, body) = (method, new WeakReference<FunctionCode>(of), isBody);
                else
                    (others ??= new(StringComparer.Ordinal))[method] = (new WeakReference<FunctionCode>(of), isBody);
            }
        }

        public bool TryFind(string method, out FunctionCode of, out bool isBody)
        {
            lock (this)
            {
                (WeakReference<FunctionCode> Code, bool Body) found = (code, body);
                if (name == method || others is not null && others.TryGetValue(method, out found))
                {
                    isBody = found.Body;
                    return found.Code.TryGetTarget(out of);
                }
            }
            (of, isBody) = (null, false);
            return false;
        }
    }

    /// <summary>Records that <paramref name="method"/> runs <paramref name="code"/> (its body method, for a generator or
    /// async function, when <paramref name="body"/>).</summary>
    public static void Register(MethodBase method, FunctionCode code, bool body = false)
    {
        if (method is DynamicMethod dm)
        {
            DynamicMethods.AddOrUpdate(dm, new Entry(code, body));
            return;
        }
        if (method.DeclaringType is not { } type)
            return;
        TypeMethods.GetValue(type, static _ => new MethodCodes()).Set(method.Name, code, body);
    }

    static bool TryFind(MethodBase method, out FunctionCode code, out bool body)
    {
        if (method is DynamicMethod dm)
        {
            if (DynamicMethods.TryGetValue(dm, out var entry))
            {
                (code, body) = (entry.Code, entry.Body);
                return true;
            }
        }
        else if (method.DeclaringType is { } type && TypeMethods.TryGetValue(type, out var methods))
            return methods.TryFind(method.Name, out code, out body);
        (code, body) = (null, false);
        return false;
    }

    // ---- capturing

    /// <summary><c>Error.stackTraceLimit</c> as V8 reads it, a data property only: -1 when it is not a number.</summary>
    static int Limit(Realm r)
    {
        if (r.ErrorConstructors[0] is not { } error || !error.GetOwnProperty("stackTraceLimit", out var d) || !d.IsData || !d.Value.IsNumber)
            return -1;
        double n = d.Value.D;
        return n > 0 ? n < int.MaxValue ? (int)n : int.MaxValue : 0;
    }

    /// <summary>A new error's stack: left to the exception a <c>throw new</c> is about to make, otherwise the stack now.</summary>
    internal static void Construct(Realm r, ErrorObject error)
    {
        if (r.NextErrorThrown)
        {
            r.NextErrorThrown = false;
            error.StackSource = ThrownNext;
            return;
        }
        error.StackSource = CaptureNow(r, null);
    }

    /// <summary>The script frames on the stack now, innermost first, past the first frame of <paramref name="skipThrough"/>
    /// when given (none if it is not on the stack).</summary>
    static object CaptureNow(Realm r, FunctionCode skipThrough)
    {
        int limit = Limit(r);
        if (limit < 0)
            return NoStack;
        if (limit == 0)
            return Array.Empty<ScriptFrame>();
        return Collect(new StackTrace(1, false), limit, skipThrough, live: true).ToArray();
    }

    /// <summary>The script frames of <paramref name="trace"/>. A suspending function's calling method and its body are
    /// one frame, as is a function whose lowered <c>finally</c> rethrew (the trace holds it on both sides of the rethrow).</summary>
    static List<ScriptFrame> Collect(StackTrace trace, int limit, FunctionCode skipThrough, bool live)
    {
        var frames = new List<ScriptFrame>();
        bool skipping = skipThrough is not null;
        FunctionCode previous = null, chunkOf = null;
        bool previousBody = false, rethrown = false;
        foreach (var f in trace.GetFrames())
        {
            if (f.GetMethod() is not { } method)
                continue;
            if (method.DeclaringType == typeof(ExceptionDispatchInfo) || method.DeclaringType == typeof(Op) && method.Name == nameof(Op.Rethrow))
            {
                rethrown = true;
                continue;
            }
            if (!TryFind(method, out var code, out bool body))
                continue;
            bool same = code == previous && (previousBody && !body || rethrown) || code == chunkOf;
            (previous, previousBody, rethrown, chunkOf) = (code, body, false, code.ChunkOf);
            if (same)
                continue;
            if (skipping)
            {
                skipping = code != skipThrough;
                continue;
            }
            frames.Add(new ScriptFrame(code, code.Position));
            if (live && frames.Count == limit)
                break;
        }
        return frames;
    }

    /// <summary>The frames of an error <paramref name="e"/> threw: its trace's, with the positions the throw and the
    /// first catch knew.</summary>
    static ScriptFrame[] FromException(Exception e, int limit)
    {
        var frames = Collect(new StackTrace(e, false), int.MaxValue, null, live: false);
        if (e is JsException js && frames.Count > 0)
        {
            if (js.Finally is { } held)
                for (int i = 0, j = 0; i < frames.Count && j < held.Count; i++)
                    if (frames[i].Code == held[j].Code)
                    {
                        frames[i] = new ScriptFrame(held[j].Code, held[j].Position);
                        j++;
                    }
            if (js.CatchCode is { } catcher && frames[^1].Code == catcher)
                frames[^1] = new ScriptFrame(catcher, js.CatchPosition);
            if (js.ThrowPosition >= 0)
                frames[0] = new ScriptFrame(frames[0].Code, js.ThrowPosition);
        }
        if (frames.Count > limit)
            frames.RemoveRange(limit, frames.Count - limit);
        return frames.ToArray();
    }

    /// <summary>The frames an error's stack shows, from what it kept when made; null when it has no stack.</summary>
    static ScriptFrame[] FramesOf(Realm r, object source)
    {
        switch (source)
        {
            case ScriptFrame[] frames:
                return frames;
            case Exception e:
                int limit = Limit(r);
                return limit < 0 ? null : FromException(e, limit);
            case null:
                return [];
            default:
                if (source == NoStack)
                    return null;
                // Marked for a throw that never came (its constructor threw first): the stack as it is now.
                return CaptureNow(r, null) as ScriptFrame[];
        }
    }

    // ---- the string

    /// <summary>The <c>stack</c> of <paramref name="error"/>, formatted at the first read (so with the name and message it
    /// has then, as V8's); null when it has none.</summary>
    static string TextOf(Realm r, ErrorObject error)
    {
        if (error.StackText is { } text)
            return text;
        if (FramesOf(r, error.StackSource) is not { } frames)
            return null;
        error.StackSource = null;
        return error.StackText = Format(error, frames);
    }

    public static string Format(JsObject error, ReadOnlySpan<ScriptFrame> frames)
    {
        var sb = new StringBuilder(Header(error));
        foreach (var frame in frames)
        {
            sb.Append("\n    at ");
            var code = frame.Code;
            string name = code.Kind switch
            {
                FunctionKind.Script or FunctionKind.Module => null,
                FunctionKind.BaseConstructor or FunctionKind.DerivedConstructor => "new " + code.Name,
                _ => code.Name is { Length: > 0 } n ? n : null,
            };
            if (name is not null)
                sb.Append(name).Append(" (");
            AppendLocation(sb, code, frame.Position);
            if (name is not null)
                sb.Append(')');
        }
        return sb.ToString();
    }

    /// <summary>The first line, as Error.prototype.toString would give it.</summary>
    static string Header(JsObject error)
    {
        try
        {
            var name = error.Get("name");
            string n = name.IsUndefined ? "Error" : Conversions.ToString(name);
            var message = error.Get("message");
            string m = message.IsUndefined ? "" : Conversions.ToString(message);
            return n.Length == 0 ? m : m.Length == 0 ? n : n + ": " + m;
        }
        catch (JsException)
        {
            return "<error>";
        }
    }

    static void AppendLocation(StringBuilder sb, FunctionCode code, int position)
    {
        sb.Append(code.SourceName ?? "<anonymous>");
        if (code.Source is not { } source)
            return;
        if (position < 0 || position > source.Length)
            position = code.SourceStart;
        var (line, column) = source.LineAndColumn(position);
        sb.Append(':').Append(line).Append(':').Append(column);
    }

    // ---- the built-ins

    /// <summary>Objects other than errors that <c>Error.captureStackTrace</c> gave a stack: their frames, then their text.</summary>
    static readonly ConditionalWeakTable<JsObject, StrongBox<object>> Captured = [];

    internal static void Install(Realm r, NativeFunction error, JsObject errorPrototype)
    {
        var get = new NativeFunction(r, "get stack", 0, (t, _) =>
        {
            var o = t.O as JsObject ?? throw JsException.TypeError("Error.prototype.stack getter called on non-object");
            if (o is ErrorObject e)
                return TextOf(r, e) is { } text ? text : JsValue.Undefined;
            if (Captured.TryGetValue(o, out var box))
            {
                if (box.Value is ScriptFrame[] frames)
                    box.Value = Format(o, frames);
                return box.Value is string s ? s : JsValue.Undefined;
            }
            return JsValue.Undefined;
        });
        var set = new NativeFunction(r, "set stack", 1, (t, a) =>
        {
            var o = t.O as JsObject ?? throw JsException.TypeError("Error.prototype.stack setter called on non-object");
            if (a.Length == 0)
                throw JsException.TypeError("Error.prototype.stack setter needs a value");
            SetIgnoringPrototype(o, null, "stack", a[0]);
            return JsValue.Undefined;
        });
        errorPrototype.AddProperty("stack", new JsValue(new Accessor(get, set)), PropertyFlags.Configurable | PropertyFlags.Accessor);

        error.AddProperty("stackTraceLimit", DefaultLimit, PropertyFlags.Default);
        r.Method(error, "captureStackTrace", 2, (_, a) =>
        {
            var target = Arg(a, 0).O as JsObject ?? throw JsException.TypeError("Error.captureStackTrace: invalid argument");
            var until = Arg(a, 1);
            object source = until.O switch
            {
                ScriptFunction f => CaptureNow(r, f.Code),
                JsFunction => Array.Empty<ScriptFrame>(),
                _ => CaptureNow(r, null),
            };
            if (source == NoStack)
                source = null;
            if (target is ErrorObject e)
                (e.StackSource, e.StackText) = (source ?? Array.Empty<ScriptFrame>(), null);
            else
                Captured.AddOrUpdate(target, new StrongBox<object>(source));
            DefineOrThrow(target, "stack", PropertyDescriptor.AccessorOf(get, set, PropertyFlags.Configurable));
            return JsValue.Undefined;
        });
    }
}
