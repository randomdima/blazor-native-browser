using System.Globalization;
using System.Text;
using BlazorNative.Browser.JavaScript.RegularExpressions;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>RegExp and RegExp.prototype (ECMA-262 §22.2.4–§22.2.6, ES2025), over the engine's
/// <see cref="RegExpProgram"/>; the Symbol methods and the string iterator are in <see cref="RegExpMethods"/>.</summary>
static class RegExpBuiltins
{
    /// <summary>The flag getters in the order <c>flags</c> reads them (§22.2.6.4).</summary>
    public static readonly (string Name, char Flag, RegExpFlags Bit)[] FlagGetters =
    [
        ("hasIndices", 'd', RegExpFlags.HasIndices), ("global", 'g', RegExpFlags.Global),
        ("ignoreCase", 'i', RegExpFlags.IgnoreCase), ("multiline", 'm', RegExpFlags.Multiline),
        ("dotAll", 's', RegExpFlags.DotAll), ("unicode", 'u', RegExpFlags.Unicode),
        ("unicodeSets", 'v', RegExpFlags.UnicodeSets), ("sticky", 'y', RegExpFlags.Sticky),
    ];

    public static void Install(Realm r)
    {
        var x = r.RegExp = new RegExpIntrinsics();
        var proto = x.Prototype = new JsObject(Shape.Root(r.ObjectPrototype, 0));
        var ctor = x.Constructor = r.Constructor("RegExp", 2, proto,
            (_, a) => Construct(r, Arg(a, 0), Arg(a, 1), null),
            (a, nt) => Construct(r, Arg(a, 0), Arg(a, 1), nt));
        r.RegExpConstructor = ctor;
        x.InstanceShape = Shape.Root(proto, 0).With("lastIndex", PropertyFlags.Writable);
        r.Getter(ctor, JsSymbol.Species, static (t, _) => t);
        r.Method(ctor, "escape", 1, (_, a) => Escape(Arg(a, 0)));

        x.Exec = r.Method(proto, "exec", 1, (t, a) =>
        {
            var rx = t.O as RegExpObject;
            if (rx?.Program is null)
                throw JsException.TypeError($"RegExp.prototype.exec called on incompatible receiver {Conversions.ToDisplayString(t)}");
            return RegExpMethods.BuiltinExec(r, rx, Conversions.ToString(Arg(a, 0)));
        });
        r.Method(proto, "test", 1, (t, a) =>
        {
            var rx = RequireObject(t, "RegExp.prototype.test");
            string s = Conversions.ToString(Arg(a, 0));
            if (x.IsPristine(t, out var pristine))
                return RegExpMethods.BuiltinTest(r, pristine, s);
            return !RegExpMethods.Exec(r, rx, s).IsNull;
        });
        r.Method(proto, "toString", 0, (t, _) =>
        {
            var rx = RequireObject(t, "RegExp.prototype.toString");
            return "/" + Conversions.ToString(rx.Get("source")) + "/" + Conversions.ToString(rx.Get("flags"));
        });
        r.Method(proto, "compile", 2, (t, a) =>
        {
            if (t.O is not RegExpObject rx)
                throw JsException.TypeError("RegExp.prototype.compile called on incompatible receiver");
            JsValue pattern = Arg(a, 0), flags = Arg(a, 1);
            if (pattern.O is RegExpObject { Program: { } other })
            {
                if (!flags.IsUndefined)
                    throw JsException.TypeError("Cannot supply flags when constructing one RegExp from another");
                return Initialize(rx, other.Source, other.FlagsText);
            }
            return Initialize(rx, pattern, flags);
        });

        r.Getter(proto, "flags", static (t, _) =>
        {
            var rx = RequireObject(t, "RegExp.prototype.flags getter");
            var sb = new StringBuilder(8);
            foreach (var (name, flag, _) in FlagGetters)
                if (Conversions.ToBoolean(rx.Get(name)))
                    sb.Append(flag);
            return sb.ToString();
        });
        // The getters' TypeErrors are made in their own realm: their tests call one realm's getter on another's
        // %RegExp.prototype% (Tech-Debt J11 for errors thrown by kind).
        foreach (var (name, _, bit) in FlagGetters)
        {
            r.Getter(proto, name, (t, _) =>
            {
                if (t.O is RegExpObject { Program: { } p })
                    return (p.Flags & bit) != 0;
                if (t.O == proto)
                    return JsValue.Undefined;
                throw new JsException(r.NewError(ErrorKind.TypeError, $"RegExp.prototype.{name} getter called on incompatible receiver {Conversions.ToDisplayString(t)}"));
            });
        }
        r.Getter(proto, "source", (t, _) =>
        {
            if (t.O is RegExpObject { Program: { } p })
                return EscapePattern(p.Source);
            if (t.O == proto)
                return "(?:)";
            throw new JsException(r.NewError(ErrorKind.TypeError, $"RegExp.prototype.source getter called on incompatible receiver {Conversions.ToDisplayString(t)}"));
        });
        RegExpMethods.Install(r, x);
        x.Seal();
    }

    /// <summary>The RegExp constructor (§22.2.4.1); <paramref name="newTarget"/> null when called as a function.</summary>
    static JsObject Construct(Realm r, JsValue pattern, JsValue flags, JsObject newTarget)
    {
        bool patternIsRegExp = IsRegExp(pattern);
        if (newTarget is null)
        {
            newTarget = r.RegExp.Constructor;
            if (patternIsRegExp && flags.IsUndefined)
            {
                var patternConstructor = ((JsObject)pattern.O).Get("constructor");
                if (patternConstructor.O == newTarget)
                    return (JsObject)pattern.O;
            }
        }
        JsValue p, f;
        if (pattern.O is RegExpObject { Program: { } program })
        {
            p = program.Source;
            f = flags.IsUndefined ? program.FlagsText : flags;
        }
        else if (patternIsRegExp)
        {
            var o = (JsObject)pattern.O;
            p = o.Get("source");
            f = flags.IsUndefined ? o.Get("flags") : flags;
        }
        else
        {
            p = pattern;
            f = flags;
        }
        var rx = Alloc(r, newTarget);
        Initialize(rx, p, f);
        return rx;
    }

    /// <summary>RegExpAlloc (§22.2.3.2): the object and its <c>lastIndex</c>, not yet initialized.</summary>
    static RegExpObject Alloc(Realm r, JsObject newTarget)
    {
        var proto = newTarget == r.RegExp.Constructor ? r.RegExp.Prototype : PrototypeFrom(newTarget, r, static realm => realm.RegExp.Prototype);
        if (proto == r.RegExp.Prototype)
        {
            var rx = new RegExpObject(r.RegExp.InstanceShape);
            rx.EnsureSlot(0, 0);
            return rx;
        }
        var other = new RegExpObject(Shape.Root(proto, 0));
        other.AddProperty("lastIndex", JsValue.Undefined, PropertyFlags.Writable);
        return other;
    }

    /// <summary>RegExpInitialize (§22.2.3.3).</summary>
    static JsValue Initialize(RegExpObject rx, JsValue pattern, JsValue flags)
    {
        string p = pattern.IsUndefined ? "" : Conversions.ToString(pattern);
        string f = flags.IsUndefined ? "" : Conversions.ToString(flags);
        try
        {
            rx.Program = RegExpProgram.For(p, f);
        }
        catch (RegExpSyntaxException e)
        {
            throw JsException.SyntaxError(e.Message);
        }
        SetOrThrow(rx, "lastIndex", 0);
        return rx;
    }

    /// <summary>RegExpCreate (§22.2.3.1).</summary>
    public static JsObject Create(Realm r, JsValue pattern, JsValue flags)
    {
        var rx = Alloc(r, r.RegExp.Constructor);
        Initialize(rx, pattern, flags);
        return rx;
    }

    /// <summary>RegExpCreate for a literal (§13.2.7.3): the program its site found once, a new object each time.</summary>
    public static JsValue CreateLiteral(Realm r, RegExpSite site)
    {
        var program = site.Program;
        if (program is null)
        {
            try
            {
                program = site.Program = RegExpProgram.For(site.Pattern, site.Flags);
            }
            catch (RegExpSyntaxException e)
            {
                throw JsException.SyntaxError(e.Message);
            }
        }
        var rx = new RegExpObject(r.RegExp.InstanceShape);
        rx.EnsureSlot(0, 0);
        rx.SlotRef(0) = 0;
        rx.Program = program;
        return rx;
    }

    /// <summary>IsRegExp (§7.2.8).</summary>
    public static bool IsRegExp(JsValue v)
    {
        if (v.O is not JsObject o)
            return false;
        var matcher = o.Get(JsSymbol.Match);
        return matcher.IsUndefined ? o is RegExpObject { Program: not null } : Conversions.ToBoolean(matcher);
    }

    /// <summary>EscapeRegExpPattern (§22.2.6.13.1): a source that reads back as the same pattern between slashes.</summary>
    static string EscapePattern(string source)
    {
        if (source.Length == 0)
            return "(?:)";
        StringBuilder sb = null;
        bool inClass = false;
        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            string replacement = null;
            if (c == '\\' && i + 1 < source.Length)
            {
                sb?.Append(c).Append(source[i + 1]);
                i++;
                continue;
            }
            if (c == '[')
                inClass = true;
            else if (c == ']')
                inClass = false;
            else if (c == '/' && !inClass)
                replacement = "\\/";
            else if (c == '\n')
                replacement = "\\n";
            else if (c == '\r')
                replacement = "\\r";
            else if (c == '\u2028')
                replacement = "\\u2028";
            else if (c == '\u2029')
                replacement = "\\u2029";
            if (replacement is not null)
                (sb ??= new StringBuilder(source, 0, i, source.Length + 8)).Append(replacement);
            else
                sb?.Append(c);
        }
        return sb?.ToString() ?? source;
    }

    /// <summary>RegExp.escape (ES2025, §22.2.5.1).</summary>
    static JsValue Escape(JsValue v)
    {
        if (v.O is not string s)
            throw JsException.TypeError("RegExp.escape requires a string");
        var sb = new StringBuilder(s.Length + 8);
        for (int i = 0; i < s.Length; i++)
        {
            int c = s[i];
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                sb.Append(s, i, 2);
                i++;
                continue;
            }
            if (sb.Length == 0 && c is >= '0' and <= '9' or >= 'a' and <= 'z' or >= 'A' and <= 'Z')
            {
                sb.Append("\\x").Append(c.ToString("x2", CultureInfo.InvariantCulture));
                continue;
            }
            if (@"^$\.*+?()[]{}|/".Contains((char)c))
                sb.Append('\\').Append((char)c);
            else if (c is '\t' or '\n' or '\v' or '\f' or '\r')
                sb.Append(c switch { '\t' => "\\t", '\n' => "\\n", '\v' => "\\v", '\f' => "\\f", _ => "\\r" });
            else if (",-=<>#&!%:;@~'`\"".Contains((char)c) || Conversions.IsWhiteSpaceOrLineTerminator((char)c) || char.IsSurrogate((char)c))
                sb.Append(c <= 0xFF ? "\\x" + c.ToString("x2", CultureInfo.InvariantCulture) : "\\u" + c.ToString("x4", CultureInfo.InvariantCulture));
            else
                sb.Append((char)c);
        }
        return sb.ToString();
    }
}
