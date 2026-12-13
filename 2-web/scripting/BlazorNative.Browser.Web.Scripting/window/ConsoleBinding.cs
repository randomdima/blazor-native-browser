using System.Diagnostics;
using System.Globalization;
using System.Text;
using BlazorNative.Browser.JavaScript;

namespace BlazorNative.Browser.Web.Scripting;

public enum ConsoleLevel
{
    Debug,
    Log,
    Info,
    Warn,
    Error,
}

/// <summary>
/// The <c>console</c> namespace (WHATWG Console Standard) over a sink: its Logger's format specifiers (<c>%s %d %i %f %o
/// %O %c</c>), counts, timers and groups; values printed as a developer reads them, one level deep.
/// </summary>
internal static class ConsoleBinding
{
    public static JsObject Install(Realm realm, Action<ConsoleLevel, string> sink)
    {
        JsObject console = realm.NewObject();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var timers = new Dictionary<string, long>(StringComparer.Ordinal);
        int depth = 0;

        void Print(ConsoleLevel level, string text) => sink(level, depth == 0 ? text : new string(' ', 2 * depth) + text);
        void Method(string name, ConsoleLevel level) => realm.Method(console, name, 0, (_, a) =>
        {
            Print(level, Format(a));
            return JsValue.Undefined;
        });

        Method("log", ConsoleLevel.Log);
        Method("info", ConsoleLevel.Info);
        Method("warn", ConsoleLevel.Warn);
        Method("error", ConsoleLevel.Error);
        Method("debug", ConsoleLevel.Debug);
        Method("trace", ConsoleLevel.Debug);
        Method("dir", ConsoleLevel.Log);
        Method("dirxml", ConsoleLevel.Log);
        Method("table", ConsoleLevel.Log);
        realm.Method(console, "assert", 0, (_, a) =>
        {
            if (a.Length == 0 || !Conversions.ToBoolean(a[0]))
                Print(ConsoleLevel.Error, a.Length > 1 ? "Assertion failed: " + Format(a[1..]) : "Assertion failed");
            return JsValue.Undefined;
        });
        realm.Method(console, "count", 0, (_, a) =>
        {
            string label = Label(a);
            counts[label] = counts.GetValueOrDefault(label) + 1;
            Print(ConsoleLevel.Info, $"{label}: {counts[label]}");
            return JsValue.Undefined;
        });
        realm.Method(console, "countReset", 0, (_, a) =>
        {
            counts[Label(a)] = 0;
            return JsValue.Undefined;
        });
        realm.Method(console, "time", 0, (_, a) =>
        {
            timers[Label(a)] = Stopwatch.GetTimestamp();
            return JsValue.Undefined;
        });
        NativeCall timeLog(bool end) => (_, a) =>
        {
            string label = Label(a);
            if (!timers.TryGetValue(label, out long start))
            {
                Print(ConsoleLevel.Warn, $"Timer '{label}' does not exist");
                return JsValue.Undefined;
            }
            if (end)
                timers.Remove(label);
            string extra = a.Length > 1 ? " " + Format(a[1..]) : "";
            Print(ConsoleLevel.Info, $"{label}: {Stopwatch.GetElapsedTime(start).TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture)} ms{extra}");
            return JsValue.Undefined;
        };
        realm.Method(console, "timeLog", 0, timeLog(end: false));
        realm.Method(console, "timeEnd", 0, timeLog(end: true));
        NativeCall group = (_, a) =>
        {
            if (a.Length > 0)
                Print(ConsoleLevel.Log, Format(a));
            depth++;
            return JsValue.Undefined;
        };
        realm.Method(console, "group", 0, group);
        realm.Method(console, "groupCollapsed", 0, group);
        realm.Method(console, "groupEnd", 0, (_, _) =>
        {
            depth = Math.Max(0, depth - 1);
            return JsValue.Undefined;
        });
        realm.Method(console, "clear", 0, (_, _) => JsValue.Undefined);
        return console;
    }

    private static string Label(ReadOnlySpan<JsValue> a) => a.Length > 0 && !a[0].IsUndefined ? Conversions.ToString(a[0]) : "default";

    /// <summary>The Console Standard's Formatter over the first argument, then the rest printed and joined by spaces.</summary>
    public static string Format(ReadOnlySpan<JsValue> args)
    {
        if (args.Length == 0)
            return "";
        var text = new StringBuilder();
        int next = 1;
        if (args[0].O is string format && format.Contains('%'))
        {
            for (int i = 0; i < format.Length; i++)
            {
                char c = format[i];
                if (c != '%' || i + 1 == format.Length)
                {
                    text.Append(c);
                    continue;
                }
                char spec = format[i + 1];
                if (spec == '%')
                {
                    text.Append('%');
                    i++;
                    continue;
                }
                if ("sdifoOc".IndexOf(spec) < 0 || next >= args.Length)
                {
                    text.Append(c);
                    continue;
                }
                JsValue value = args[next++];
                i++;
                switch (spec)
                {
                    case 's':
                        text.Append(value.O is string s ? s : Display(value, 0));
                        break;
                    case 'd' or 'i':
                        text.Append(value.IsSymbol ? "NaN" : Conversions.NumberToString(Math.Truncate(SafeNumber(value))));
                        break;
                    case 'f':
                        text.Append(value.IsSymbol ? "NaN" : Conversions.NumberToString(SafeNumber(value)));
                        break;
                    case 'c':
                        break;
                    default:
                        text.Append(Display(value, 0));
                        break;
                }
            }
        }
        else
        {
            next = 0;
        }
        for (; next < args.Length; next++)
        {
            if (text.Length > 0 || next > 0)
                text.Append(' ');
            text.Append(args[next].O is string s ? s : Display(args[next], 0));
        }
        return text.ToString();
    }

    private static double SafeNumber(JsValue value)
    {
        try
        {
            return Conversions.ToNumber(value);
        }
        catch (JsException)
        {
            return double.NaN;
        }
    }

    /// <summary>A value as a developer reads it: strings quoted inside objects, objects and arrays one level deep.</summary>
    public static string Display(JsValue value, int depth)
    {
        try
        {
            return value.O switch
            {
                string s => depth == 0 ? s : "'" + s + "'",
                JsFunction f => $"[Function: {(f.Get("name").O is string { Length: > 0 } n ? n : "(anonymous)")}]",
                ErrorObject e => ErrorText(e),
                JsArray array => depth > 1 ? "[Array]" : "[" + string.Join(", ", Elements(array, depth)) + "]",
                JsObject o => depth > 1 ? "[Object]" : ObjectText(o, depth),
                _ => Conversions.ToDisplayString(value),
            };
        }
        catch (JsException)
        {
            return "[object]";
        }
    }

    private static IEnumerable<string> Elements(JsArray array, int depth)
    {
        double length = Conversions.ToLength(array.Get("length"));
        for (int i = 0; i < length && i < 100; i++)
            yield return Display(array.Get(Conversions.IndexToString((uint)i)), depth + 1);
        if (length > 100)
            yield return $"... {length - 100} more";
    }

    private static string ObjectText(JsObject o, int depth)
    {
        var parts = new List<string>();
        foreach (object key in o.OwnPropertyKeys())
        {
            if (key is not string name || !o.GetOwnProperty(name, out PropertyDescriptor descriptor) || !descriptor.Enumerable)
                continue;
            parts.Add(name + ": " + Display(o.Get(name), depth + 1));
            if (parts.Count == 50)
                break;
        }
        return parts.Count == 0 ? "{}" : "{ " + string.Join(", ", parts) + " }";
    }

    /// <summary>An error as its <c>name</c> and <c>message</c> say.</summary>
    /// <summary>
    /// What an uncaught value reads as: an error's name and message, an error-like object's (one with a <c>message</c> or
    /// <c>name</c>, as libraries throw) the same, with its <c>stack</c> when it has one; anything else as the console shows it.
    /// </summary>
    public static string UncaughtText(JsValue error)
    {
        try
        {
            if (error.O is not JsObject o || o is JsFunction)
                return Conversions.ToDisplayString(error);
            bool errorLike = o is ErrorObject || o.HasProperty("message") || o.HasProperty("name") && o.Get("name").O is string;
            if (!errorLike)
                return Display(error, 1);
            string text = ErrorText(o);
            if (o is not ErrorObject && o.Get("stack").O is string { Length: > 0 } stack && !stack.StartsWith(text, StringComparison.Ordinal))
                text += " " + stack.Replace('\n', ' ');
            if (o is ErrorObject || o.Get("name").O is string name && (name.EndsWith("Error", StringComparison.Ordinal) || name == "DOMException"))
                return text;
            string fields = Display(error, 1);
            return text + " (not an Error: " + (fields.Length > 300 ? fields[..300] + "…" : fields) + ")";
        }
        catch (Exception)
        {
            return Conversions.ToDisplayString(error);
        }
    }

    public static string ErrorText(JsObject error)
    {
        string name = error.Get("name").O as string ?? "Error";
        string message = error.Get("message") is { IsUndefined: false } m ? Conversions.ToString(m) : "";
        return message.Length == 0 ? name : name + ": " + message;
    }
}
