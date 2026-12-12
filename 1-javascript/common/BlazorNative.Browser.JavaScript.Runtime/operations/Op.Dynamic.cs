namespace BlazorNative.Browser.JavaScript;

/// <summary>The object a sloppy direct eval puts the vars it declares in when its caller has no binding of that name
/// (EvalDeclarationInstantiation); names reach it before any outer binding, as the caller's var scope would.</summary>
public sealed class EvalVarsObject(Shape shape) : JsObject(shape);

/// <summary>Names reached at run time: the objects of <c>with</c> statements (object environment records, ECMA-262
/// §9.1.1.2) and the vars sloppy direct eval declares.</summary>
public static partial class Op
{
    /// <summary>HasBinding of a <c>with</c> object (its <c>@@unscopables</c> honoured) or of eval's vars.</summary>
    public static bool DynamicHas(JsValue holder, string name)
    {
        if (holder.O is EvalVarsObject vars)
            return vars.HasOwnProperty(name);
        if (holder.O is not JsObject o || !o.HasProperty(name))
            return false;
        return !(o.Get(JsSymbol.Unscopables).O is JsObject unscopables && Conversions.ToBoolean(unscopables.Get(name)));
    }

    public static JsValue DynamicGet(JsValue holder, string name, bool strict)
    {
        var o = (JsObject)holder.O;
        if (strict && o is not EvalVarsObject && !o.HasProperty(name))
            throw JsException.ReferenceError($"{name} is not defined");
        return o.Get(name);
    }

    public static void DynamicSet(JsValue holder, string name, JsValue value, bool strict)
    {
        var o = (JsObject)holder.O;
        if (strict && o is not EvalVarsObject && !o.HasProperty(name))
            throw JsException.ReferenceError($"{name} is not defined");
        if (!o.Set(name, value, holder) && strict)
            throw JsException.TypeError($"Cannot assign to read only property '{name}' of object");
    }

    public static bool DynamicDelete(JsValue holder, string name) => ((JsObject)holder.O).Delete(name);

    /// <summary>The <c>this</c> of a call to a name found on a <c>with</c> object (WithBaseObject); eval's vars give none.</summary>
    public static JsValue DynamicThis(JsValue holder) => holder.O is EvalVarsObject || holder.IsHole ? JsValue.Undefined : holder;

    /// <summary><c>with (o)</c>'s ToObject of <c>o</c>.</summary>
    public static JsValue WithObject(JsValue v) => new(Conversions.ToObject(v));

    /// <summary>The caller's eval-vars object, made at its first var.</summary>
    public static JsValue EnsureEvalVars(JsValue current, Realm realm) =>
        current.O is EvalVarsObject ? current : new JsValue(new EvalVarsObject(Shape.NewDictionary(null, 0)));

    public static void EvalDeclareVar(JsValue vars, string name)
    {
        var o = (JsObject)vars.O;
        if (!o.HasOwnProperty(name))
            o.AddProperty(name, JsValue.Undefined, PropertyFlags.Default);
    }

    /// <summary>A sloppy global eval's vars and functions: deletable globals (CreateGlobalVarBinding with deletable),
    /// a SyntaxError for a name a global lexical declaration has, a TypeError for one the global object cannot take
    /// (CanDeclareGlobalVar, CanDeclareGlobalFunction).</summary>
    public static void EvalDeclareGlobals(Realm realm, string[] vars, string[] functions)
    {
        var global = realm.GlobalObject;
        foreach (var name in vars.Concat(functions))
            if (realm.Lexicals.ContainsKey(name))
                throw JsException.SyntaxError($"Identifier '{name}' has already been declared");
        foreach (var name in functions)
        {
            bool definable = global.GetOwnProperty(name, out var d)
                ? d.Configurable || d.IsData && d.Writable && d.Enumerable
                : global.IsExtensible();
            if (!definable)
                throw JsException.TypeError($"Cannot declare global function '{name}'");
        }
        foreach (var name in vars)
            if (!global.HasOwnProperty(name) && !global.IsExtensible())
                throw JsException.TypeError($"Cannot declare global variable '{name}'");
        foreach (var name in vars)
        {
            if (!global.HasOwnProperty(name))
                global.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.Undefined, PropertyFlags.Default));
            realm.VarNames.Add(name);
        }
        foreach (var name in functions)
        {
            if (!global.GetOwnProperty(name, out var d) || d.Configurable)
                global.DefineOwnProperty(name, PropertyDescriptor.Data(JsValue.Undefined, PropertyFlags.Default));
            realm.VarNames.Add(name);
        }
    }
}

/// <summary>A direct eval's view of its caller: the compiler's call site, the environment there, the calling function.</summary>
public sealed record EvalScope(object Site, JsValue[] Env, ScriptFunction Function);
