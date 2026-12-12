using static BlazorNative.Browser.JavaScript.Builtins;

namespace BlazorNative.Browser.JavaScript;

/// <summary>Symbol and Symbol.prototype (ECMA-262 §20.4).</summary>
static class SymbolBuiltins
{
    /// <summary>The GlobalSymbolRegistry: shared by every realm of the agent, as <c>Symbol.for</c> must be.</summary>
    static readonly Dictionary<string, JsSymbol> Registry = new(StringComparer.Ordinal);

    public static void Install(Realm r)
    {
        var proto = r.SymbolPrototype = r.NewObject();
        var ctor = r.SymbolConstructor = r.Constructor("Symbol", 0, proto,
            (_, a) => new JsValue(new JsSymbol(Arg(a, 0).IsUndefined ? null : Conversions.ToString(a[0]))),
            (_, _) => throw JsException.TypeError("Symbol is not a constructor"));
        foreach (var symbol in JsSymbol.WellKnown)
            ctor.AddProperty(symbol.Description["Symbol.".Length..], new JsValue(symbol), PropertyFlags.None);
        r.Method(ctor, "for", 1, (_, a) =>
        {
            string key = Conversions.ToString(Arg(a, 0));
            lock (Registry)
            {
                if (!Registry.TryGetValue(key, out var s))
                    Registry[key] = s = new JsSymbol(key, key);
                return new JsValue(s);
            }
        });
        r.Method(ctor, "keyFor", 1, (_, a) =>
        {
            if (Arg(a, 0).O is not JsSymbol s)
                throw JsException.TypeError($"{Conversions.ToDisplayString(Arg(a, 0))} is not a symbol");
            return s.RegistryKey is null ? JsValue.Undefined : new JsValue(s.RegistryKey);
        });

        r.Method(proto, "toString", 0, (t, _) => "Symbol(" + (ThisSymbol(t).Description ?? "") + ")");
        r.Method(proto, "valueOf", 0, (t, _) => new JsValue(ThisSymbol(t)));
        r.Getter(proto, "description", (t, _) => ThisSymbol(t).Description is { } d ? new JsValue(d) : JsValue.Undefined);
        var toPrimitive = new NativeFunction(r, "[Symbol.toPrimitive]", 1, (t, _) => new JsValue(ThisSymbol(t)));
        proto.AddProperty(JsSymbol.ToPrimitive, new JsValue(toPrimitive), PropertyFlags.Configurable);
        proto.AddProperty(JsSymbol.ToStringTag, "Symbol", PropertyFlags.Configurable);
    }

    static JsSymbol ThisSymbol(JsValue t) => t.O switch
    {
        JsSymbol s => s,
        PrimitiveObject { Primitive.O: JsSymbol s } => s,
        _ => throw JsException.TypeError("Symbol.prototype method called on incompatible receiver"),
    };
}
