using System.Text;
using BlazorNative.Browser.JavaScript.RegularExpressions;
using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>
/// RegExpExec and RegExpBuiltinExec (§22.2.7), the Symbol methods of RegExp.prototype (§22.2.6.8–14) and
/// %RegExpStringIteratorPrototype% (§22.2.9). Each method follows the specification's steps through property reads
/// and <c>exec</c> calls, which user code may observe; on a RegExp that is still as built
/// (<see cref="RegExpIntrinsics.IsPristine"/>) the same result comes from the matcher directly, with no match arrays.
/// </summary>
static class RegExpMethods
{
    public static void Install(Realm r, RegExpIntrinsics x)
    {
        var proto = x.Prototype;
        r.Method(proto, JsSymbol.Match, 1, (t, a) => Match(r, RequireObject(t, "RegExp.prototype[Symbol.match]"), Conversions.ToString(Arg(a, 0))));
        r.Method(proto, JsSymbol.MatchAll, 1, (t, a) => MatchAll(r, RequireObject(t, "RegExp.prototype[Symbol.matchAll]"), Conversions.ToString(Arg(a, 0))));
        r.Method(proto, JsSymbol.Replace, 2, (t, a) => Replace(r, RequireObject(t, "RegExp.prototype[Symbol.replace]"), Conversions.ToString(Arg(a, 0)), Arg(a, 1)));
        r.Method(proto, JsSymbol.Search, 1, (t, a) => Search(r, RequireObject(t, "RegExp.prototype[Symbol.search]"), Conversions.ToString(Arg(a, 0))));
        r.Method(proto, JsSymbol.Split, 2, (t, a) => Split(r, RequireObject(t, "RegExp.prototype[Symbol.split]"), Conversions.ToString(Arg(a, 0)), Arg(a, 1)));

        var iterator = x.StringIteratorPrototype = new JsObject(Shape.Root(r.IteratorPrototype, 0));
        r.Method(iterator, "next", 0, (t, _) =>
        {
            if (t.O is not RegExpStringIterator it)
                throw JsException.TypeError("%RegExpStringIteratorPrototype%.next called on incompatible receiver");
            if (it.Done)
                return IteratorBuiltins.Result(r, JsValue.Undefined, true);
            var match = Exec(r, it.Matcher, it.Text);
            if (match.IsNull)
            {
                it.Done = true;
                return IteratorBuiltins.Result(r, JsValue.Undefined, true);
            }
            if (!it.Global)
                it.Done = true;
            else if (Conversions.ToString(((JsObject)match.O).Get("0")).Length == 0)
                AdvanceLastIndex(it.Matcher, it.Text, it.FullUnicode);
            return IteratorBuiltins.Result(r, match, false);
        });
        iterator.AddProperty(JsSymbol.ToStringTag, "RegExp String Iterator", PropertyFlags.Configurable);
    }

    // ---- lastIndex

    static JsValue GetLastIndex(Realm r, JsObject rx) =>
        rx.Shape == r.RegExp.InstanceShape ? rx.SlotRef(0) : rx.Get("lastIndex");

    static void SetLastIndex(Realm r, JsObject rx, double value)
    {
        if (rx.Shape == r.RegExp.InstanceShape)
            rx.SlotRef(0) = value;
        else
            SetOrThrow(rx, "lastIndex", value);
    }

    /// <summary>After an empty match: lastIndex to the next code point (AdvanceStringIndex, §22.2.7.3).</summary>
    static void AdvanceLastIndex(JsObject rx, string s, bool fullUnicode)
    {
        double thisIndex = Conversions.ToLength(rx.Get("lastIndex"));
        SetOrThrow(rx, "lastIndex", AdvanceStringIndex(s, thisIndex, fullUnicode));
    }

    static double AdvanceStringIndex(string s, double index, bool fullUnicode)
    {
        if (!fullUnicode || index + 1 >= s.Length)
            return index + 1;
        int i = (int)index;
        return char.IsHighSurrogate(s[i]) && char.IsLowSurrogate(s[i + 1]) ? index + 2 : index + 1;
    }

    // ---- exec

    /// <summary>RegExpExec (§22.2.7.1): the object's own <c>exec</c> when callable, else the built-in.</summary>
    public static JsValue Exec(Realm r, JsObject rx, string s)
    {
        var exec = rx.Get("exec");
        if (exec.O is JsFunction f)
        {
            if (f == r.RegExp.Exec && rx is RegExpObject { Program: not null } own)
                return BuiltinExec(r, own, s);
            var result = f.Call1(rx, s);
            if (!result.IsNull && !result.IsObject)
                throw JsException.TypeError("exec result must be an object or null");
            return result;
        }
        if (rx is not RegExpObject { Program: not null } builtin)
            throw JsException.TypeError("RegExp exec method called on an incompatible receiver");
        return BuiltinExec(r, builtin, s);
    }

    /// <summary>RegExpBuiltinExec's matching steps (§22.2.7.2, steps 1–16): the captures' indexes, or null; lastIndex
    /// read and written as the specification does.</summary>
    public static int[] BuiltinMatch(Realm r, RegExpObject rx, string s, out RegExpProgram program)
    {
        double lastIndex = Conversions.ToLength(GetLastIndex(r, rx));
        program = rx.Program;
        var flags = program.Flags;
        bool global = (flags & RegExpFlags.Global) != 0, sticky = (flags & RegExpFlags.Sticky) != 0;
        if (!global && !sticky)
            lastIndex = 0;
        if (lastIndex > s.Length)
        {
            if (global || sticky)
                SetLastIndex(r, rx, 0);
            return null;
        }
        int start = (int)lastIndex;
        // A lastIndex inside a surrogate pair reads the pair's code point (step 13.b).
        if ((flags & (RegExpFlags.Unicode | RegExpFlags.UnicodeSets)) != 0 && start > 0 && start < s.Length && char.IsLowSurrogate(s[start]) && char.IsHighSurrogate(s[start - 1]))
            start--;
        var captures = program.Exec(s, start, sticky);
        if (captures is null)
        {
            if (global || sticky)
                SetLastIndex(r, rx, 0);
            return null;
        }
        if (global || sticky)
            SetLastIndex(r, rx, captures[1]);
        return captures;
    }

    /// <summary>RegExpBuiltinExec for <c>test</c>: whether it matches, lastIndex as it would leave it.</summary>
    public static bool BuiltinTest(Realm r, RegExpObject rx, string s)
    {
        var program = rx.Program;
        if ((program.Flags & (RegExpFlags.Global | RegExpFlags.Sticky)) != 0)
            return BuiltinMatch(r, rx, s, out _) is not null;
        Conversions.ToLength(GetLastIndex(r, rx));
        return program.IsMatch(s, 0, sticky: false);
    }

    /// <summary>RegExpBuiltinExec (§22.2.7.2): the match array, or null.</summary>
    public static JsValue BuiltinExec(Realm r, RegExpObject rx, string s)
    {
        var captures = BuiltinMatch(r, rx, s, out var program);
        return captures is null ? JsValue.Null : MatchArray(r, program, s, captures);
    }

    /// <summary>The match array (§22.2.7.2, steps 20–34): the captures, <c>index</c>, <c>input</c>, <c>groups</c> and
    /// with <c>d</c> <c>indices</c>.</summary>
    static JsArray MatchArray(Realm r, RegExpProgram program, string s, int[] captures)
    {
        int n = program.GroupCount;
        var items = new JsValue[n + 1];
        for (int i = 0; i <= n; i++)
            items[i] = captures[2 * i] < 0 ? JsValue.Undefined : new JsValue(s.Substring(captures[2 * i], captures[2 * i + 1] - captures[2 * i]));
        var a = r.NewArray(items);
        a.AddProperty("index", captures[0], PropertyFlags.Default);
        a.AddProperty("input", s, PropertyFlags.Default);
        JsObject groups = null;
        if (program.HasNamedGroups)
        {
            groups = new JsObject(Shape.Root(null, 0));
            for (int i = 1; i <= n; i++)
                if (program.GroupNames[i] is { } name && (!groups.HasOwnProperty(name) || !items[i].IsUndefined))
                    groups.CreateDataProperty(name, items[i]);
        }
        a.AddProperty("groups", groups is null ? JsValue.Undefined : new JsValue(groups), PropertyFlags.Default);
        if ((program.Flags & RegExpFlags.HasIndices) != 0)
            a.AddProperty("indices", IndicesArray(r, program, captures), PropertyFlags.Default);
        return a;
    }

    /// <summary>MakeMatchIndicesIndexPairArray (§22.2.7.8).</summary>
    static JsArray IndicesArray(Realm r, RegExpProgram program, int[] captures)
    {
        int n = program.GroupCount;
        var pairs = new JsValue[n + 1];
        for (int i = 0; i <= n; i++)
            pairs[i] = captures[2 * i] < 0 ? JsValue.Undefined : new JsValue(r.NewArray([captures[2 * i], captures[2 * i + 1]]));
        var a = r.NewArray(pairs);
        JsObject groups = null;
        if (program.HasNamedGroups)
        {
            groups = new JsObject(Shape.Root(null, 0));
            for (int i = 1; i <= n; i++)
                if (program.GroupNames[i] is { } name && (!groups.HasOwnProperty(name) || !pairs[i].IsUndefined))
                    groups.CreateDataProperty(name, pairs[i]);
        }
        a.AddProperty("groups", groups is null ? JsValue.Undefined : new JsValue(groups), PropertyFlags.Default);
        return a;
    }

    static string FlagsOf(Realm r, JsObject rx, out bool pristine)
    {
        pristine = r.RegExp.IsPristine(rx, out var own);
        return pristine ? own.Program.FlagsText : Conversions.ToString(rx.Get("flags"));
    }

    // ---- @@match, @@matchAll, @@search

    /// <summary>RegExp.prototype[@@match] (§22.2.6.8).</summary>
    static JsValue Match(Realm r, JsObject rx, string s)
    {
        string flags = FlagsOf(r, rx, out _);
        if (!flags.Contains('g'))
            return Exec(r, rx, s);
        bool fullUnicode = flags.Contains('u') || flags.Contains('v');
        SetOrThrow(rx, "lastIndex", 0);
        var a = r.NewArray();
        if (r.RegExp.IsPristine(rx, out var own))
        {
            while (BuiltinMatch(r, own, s, out _) is { } captures)
            {
                a.Push(s.Substring(captures[0], captures[1] - captures[0]));
                if (captures[1] == captures[0])
                    SetLastIndex(r, own, AdvanceStringIndex(s, Conversions.ToLength(GetLastIndex(r, own)), fullUnicode));
            }
            return a.Length == 0 ? JsValue.Null : a;
        }
        while (true)
        {
            var result = Exec(r, rx, s);
            if (result.IsNull)
                return a.Length == 0 ? JsValue.Null : a;
            string matched = Conversions.ToString(((JsObject)result.O).Get("0"));
            a.Push(matched);
            if (matched.Length == 0)
                AdvanceLastIndex(rx, s, fullUnicode);
        }
    }

    /// <summary>RegExp.prototype[@@matchAll] (§22.2.6.9).</summary>
    static JsValue MatchAll(Realm r, JsObject rx, string s)
    {
        var c = Operators.SpeciesConstructor(rx, r.RegExp.Constructor);
        string flags = Conversions.ToString(rx.Get("flags"));
        var matcher = Operators.Construct(c, [rx, flags]);
        double lastIndex = Conversions.ToLength(rx.Get("lastIndex"));
        SetOrThrow(matcher, "lastIndex", lastIndex);
        return new RegExpStringIterator(Shape.Root(r.RegExp.StringIteratorPrototype, 0))
        {
            Matcher = matcher,
            Text = s,
            Global = flags.Contains('g'),
            FullUnicode = flags.Contains('u') || flags.Contains('v'),
        };
    }

    /// <summary>RegExp.prototype[@@search] (§22.2.6.12).</summary>
    static JsValue Search(Realm r, JsObject rx, string s)
    {
        var previousLastIndex = rx.Get("lastIndex");
        if (!Operators.SameValue(previousLastIndex, 0))
            SetOrThrow(rx, "lastIndex", 0);
        var result = Exec(r, rx, s);
        var currentLastIndex = rx.Get("lastIndex");
        if (!Operators.SameValue(currentLastIndex, previousLastIndex))
            SetOrThrow(rx, "lastIndex", previousLastIndex);
        return result.IsNull ? -1 : ((JsObject)result.O).Get("index");
    }

    // ---- @@replace

    /// <summary>RegExp.prototype[@@replace] (§22.2.6.11).</summary>
    static JsValue Replace(Realm r, JsObject rx, string s, JsValue replaceValue)
    {
        var function = replaceValue.O as JsFunction;
        string template = function is null ? Conversions.ToString(replaceValue) : null;
        string flags = FlagsOf(r, rx, out bool pristine);
        bool global = flags.Contains('g');
        bool fullUnicode = flags.Contains('u') || flags.Contains('v');
        if (global)
            SetOrThrow(rx, "lastIndex", 0);
        if (pristine)
            return ReplacePristine(r, (RegExpObject)rx, s, function, template, global, fullUnicode);
        var results = new List<JsObject>();
        while (true)
        {
            var result = Exec(r, rx, s);
            if (result.IsNull)
                break;
            results.Add((JsObject)result.O);
            if (!global)
                break;
            if (Conversions.ToString(((JsObject)result.O).Get("0")).Length == 0)
                AdvanceLastIndex(rx, s, fullUnicode);
        }
        var sb = new StringBuilder();
        int nextSourcePosition = 0;
        foreach (var result in results)
        {
            double resultLength = Operators.LengthOf(result);
            int nCaptures = (int)Math.Max(resultLength - 1, 0);
            string matched = Conversions.ToString(result.Get("0"));
            int position = (int)Math.Clamp(Conversions.ToIntegerOrInfinity(result.Get("index")), 0, s.Length);
            var captures = new JsValue[nCaptures];
            for (int n = 1; n <= nCaptures; n++)
            {
                var capture = result.Get(Conversions.IndexToString((uint)n));
                captures[n - 1] = capture.IsUndefined ? capture : Conversions.ToString(capture);
            }
            var namedCaptures = result.Get("groups");
            string replacement;
            if (function is not null)
            {
                var args = new List<JsValue>(nCaptures + 4) { matched };
                args.AddRange(captures);
                args.Add(position);
                args.Add(s);
                if (!namedCaptures.IsUndefined)
                    args.Add(namedCaptures);
                replacement = Conversions.ToString(function.Call(JsValue.Undefined, args.ToArray()));
            }
            else
            {
                JsObject named = namedCaptures.IsUndefined ? null : Conversions.ToObject(namedCaptures);
                var tmp = new StringBuilder();
                Substitute(tmp, matched, s, position, captures, named, template);
                replacement = tmp.ToString();
            }
            if (position >= nextSourcePosition)
            {
                sb.Append(s, nextSourcePosition, position - nextSourcePosition).Append(replacement);
                nextSourcePosition = position + matched.Length;
            }
        }
        if (nextSourcePosition >= s.Length)
            return sb.ToString();
        return sb.Append(s, nextSourcePosition, s.Length - nextSourcePosition).ToString();
    }

    /// <summary>@@replace on a pristine RegExp. A template's substitutions stream as matches arrive, which nothing can
    /// observe; a replacer function is called only after every match, as the specification orders them.</summary>
    static JsValue ReplacePristine(Realm r, RegExpObject rx, string s, JsFunction function, string template, bool global, bool fullUnicode)
    {
        List<int[]> matches = function is null ? null : [];
        var program = rx.Program;
        var sb = new StringBuilder();
        int next = 0;
        bool any = false;
        while (BuiltinMatch(r, rx, s, out _) is { } captures)
        {
            any = true;
            if (function is null)
            {
                sb.Append(s, next, captures[0] - next);
                SubstituteCaptures(sb, s, captures, program, template);
                next = captures[1];
            }
            else
                matches.Add(captures);
            if (!global)
                break;
            if (captures[1] == captures[0])
                SetLastIndex(r, rx, AdvanceStringIndex(s, Conversions.ToLength(GetLastIndex(r, rx)), fullUnicode));
        }
        if (!any)
            return s;
        if (function is not null)
        {
            foreach (var captures in matches)
            {
                int n = program.GroupCount;
                var args = new JsValue[n + 3 + (program.HasNamedGroups ? 1 : 0)];
                for (int i = 0; i <= n; i++)
                    args[i] = captures[2 * i] < 0 ? JsValue.Undefined : new JsValue(s.Substring(captures[2 * i], captures[2 * i + 1] - captures[2 * i]));
                args[n + 1] = captures[0];
                args[n + 2] = s;
                if (program.HasNamedGroups)
                {
                    var groups = new JsObject(Shape.Root(null, 0));
                    for (int i = 1; i <= n; i++)
                        if (program.GroupNames[i] is { } name && (!groups.HasOwnProperty(name) || !args[i].IsUndefined))
                            groups.CreateDataProperty(name, args[i]);
                    args[n + 3] = groups;
                }
                string replacement = Conversions.ToString(function.Call(JsValue.Undefined, args));
                sb.Append(s, next, captures[0] - next).Append(replacement);
                next = captures[1];
            }
        }
        sb.Append(s, next, s.Length - next);
        return sb.ToString();
    }

    /// <summary>GetSubstitution over a pristine match's capture indexes.</summary>
    static void SubstituteCaptures(StringBuilder sb, string s, int[] c, RegExpProgram program, string template)
    {
        if (template.IndexOf('$') < 0)
        {
            sb.Append(template);
            return;
        }
        int n = program.GroupCount;
        var captures = new JsValue[n];
        for (int i = 1; i <= n; i++)
            captures[i - 1] = c[2 * i] < 0 ? JsValue.Undefined : new JsValue(s.Substring(c[2 * i], c[2 * i + 1] - c[2 * i]));
        JsObject groups = null;
        if (program.HasNamedGroups)
        {
            groups = new JsObject(Shape.Root(null, 0));
            for (int i = 1; i <= n; i++)
                if (program.GroupNames[i] is { } name && (!groups.HasOwnProperty(name) || !captures[i - 1].IsUndefined))
                    groups.CreateDataProperty(name, captures[i - 1]);
        }
        Substitute(sb, s.Substring(c[0], c[1] - c[0]), s, c[0], captures, groups, template);
    }

    /// <summary>GetSubstitution (§22.1.3.19.1): <paramref name="template"/>'s <c>$</c> references, appended to
    /// <paramref name="sb"/>; <paramref name="namedCaptures"/> null when undefined.</summary>
    public static void Substitute(StringBuilder sb, string matched, string str, int position, JsValue[] captures, JsObject namedCaptures, string template)
    {
        for (int i = 0; i < template.Length; i++)
        {
            char c = template[i];
            if (c != '$' || i + 1 >= template.Length)
            {
                sb.Append(c);
                continue;
            }
            char n = template[i + 1];
            switch (n)
            {
                case '$':
                    sb.Append('$');
                    i++;
                    continue;
                case '&':
                    sb.Append(matched);
                    i++;
                    continue;
                case '`':
                    sb.Append(str, 0, position);
                    i++;
                    continue;
                case '\'':
                    {
                        int tail = Math.Min(position + matched.Length, str.Length);
                        sb.Append(str, tail, str.Length - tail);
                        i++;
                        continue;
                    }
                case >= '0' and <= '9':
                    {
                        int digits = i + 2 < template.Length && template[i + 2] is >= '0' and <= '9' ? 2 : 1;
                        int index = digits == 2 ? (n - '0') * 10 + (template[i + 2] - '0') : n - '0';
                        if (index > captures.Length && digits == 2)
                        {
                            digits = 1;
                            index = n - '0';
                        }
                        if (index >= 1 && index <= captures.Length)
                        {
                            var capture = captures[index - 1];
                            if (!capture.IsUndefined)
                                sb.Append(Conversions.ToString(capture));
                        }
                        else
                            sb.Append(template, i, 1 + digits);
                        i += digits;
                        continue;
                    }
                case '<':
                    {
                        int gt = template.IndexOf('>', i);
                        if (gt < 0 || namedCaptures is null)
                        {
                            sb.Append("$<");
                            i++;
                            continue;
                        }
                        var capture = namedCaptures.Get(template.Substring(i + 2, gt - i - 2));
                        if (!capture.IsUndefined)
                            sb.Append(Conversions.ToString(capture));
                        i = gt;
                        continue;
                    }
                default:
                    sb.Append('$');
                    continue;
            }
        }
    }

    // ---- @@split

    /// <summary>RegExp.prototype[@@split] (§22.2.6.14).</summary>
    static JsValue Split(Realm r, JsObject rx, string s, JsValue limit)
    {
        if (r.RegExp.IsPristineWithSpecies(rx, out var own))
            return SplitPristine(r, own.Program, s, limit);
        var c = Operators.SpeciesConstructor(rx, r.RegExp.Constructor);
        string flags = Conversions.ToString(rx.Get("flags"));
        bool unicodeMatching = flags.Contains('u') || flags.Contains('v');
        string newFlags = flags.Contains('y') ? flags : flags + "y";
        var splitter = Operators.Construct(c, [rx, newFlags]);
        var a = r.NewArray();
        uint lim = limit.IsUndefined ? uint.MaxValue : Conversions.ToUint32(limit);
        if (lim == 0)
            return a;
        if (s.Length == 0)
        {
            if (Exec(r, splitter, s).IsNull)
                a.Push(s);
            return a;
        }
        int size = s.Length, p = 0, q = 0;
        while (q < size)
        {
            SetOrThrow(splitter, "lastIndex", q);
            var z = Exec(r, splitter, s);
            if (z.IsNull)
            {
                q = (int)AdvanceStringIndex(s, q, unicodeMatching);
                continue;
            }
            int e = (int)Math.Min(Conversions.ToLength(splitter.Get("lastIndex")), size);
            if (e == p)
            {
                q = (int)AdvanceStringIndex(s, q, unicodeMatching);
                continue;
            }
            a.Push(s.Substring(p, q - p));
            if (a.Length == lim)
                return a;
            p = e;
            var zo = (JsObject)z.O;
            double captures = Math.Max(Operators.LengthOf(zo) - 1, 0);
            for (int i = 1; i <= captures; i++)
            {
                a.Push(zo.Get(Conversions.IndexToString((uint)i)));
                if (a.Length == lim)
                    return a;
            }
            q = p;
        }
        a.Push(s.Substring(p, size - p));
        return a;
    }

    /// <summary>@@split on a pristine RegExp: the splitter's sticky attempt at each position in turn finds what one
    /// forward scan from that position finds first, so the scan replaces them.</summary>
    static JsValue SplitPristine(Realm r, RegExpProgram program, string s, JsValue limit)
    {
        var a = r.NewArray();
        uint lim = limit.IsUndefined ? uint.MaxValue : Conversions.ToUint32(limit);
        if (lim == 0)
            return a;
        bool unicodeMatching = (program.Flags & (RegExpFlags.Unicode | RegExpFlags.UnicodeSets)) != 0;
        if (s.Length == 0)
        {
            if (program.Exec(s, 0, sticky: true) is null)
                a.Push(s);
            return a;
        }
        int size = s.Length, p = 0, q = 0;
        while (q < size)
        {
            var z = program.Exec(s, q, sticky: false);
            if (z is null || z[0] >= size)
                break;
            q = z[0];
            int e = Math.Min(z[1], size);
            if (e == p)
            {
                q = (int)AdvanceStringIndex(s, q, unicodeMatching);
                continue;
            }
            a.Push(s.Substring(p, q - p));
            if (a.Length == lim)
                return a;
            p = e;
            for (int i = 1; i <= program.GroupCount; i++)
            {
                a.Push(z[2 * i] < 0 ? JsValue.Undefined : new JsValue(s.Substring(z[2 * i], z[2 * i + 1] - z[2 * i])));
                if (a.Length == lim)
                    return a;
            }
            q = p;
        }
        a.Push(s.Substring(p, size - p));
        return a;
    }
}
