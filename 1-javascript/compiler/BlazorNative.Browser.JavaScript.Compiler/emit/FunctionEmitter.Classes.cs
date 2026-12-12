using System.Reflection.Emit;
using Acornima.Ast;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>Classes (ClassDefinitionEvaluation), their constructors' extra steps, and the initializers that run fields
/// and static blocks.</summary>
sealed partial class FunctionEmitter
{
    void EmitClass(ClassDeclaration cd) => EmitClass(cd, cd.Id.Name);

    /// <summary>Evaluates a class and pushes its constructor. <paramref name="dynamicName"/>, if given, pushes the name
    /// (a computed key's) instead of <paramref name="name"/>.</summary>
    void EmitClass(IClass node, string name, Action dynamicName = null)
    {
        var ci = (ClassInfo)((Node)node).UserData;
        var saved = scope;
        EnterScope(ci.Scope);
        foreach (var b in ci.Scope.Bindings)
        {
            if (b.Kind != BindingKind.PrivateName)
                continue;
            il.Emit(OpCodes.Ldstr, b.Name);
            Call(nameof(Op.NewPrivateName));
            il.Emit(OpCodes.Newobj, R.ObjectValue);
            StoreBinding(b, Kind.Value);
        }

        var protoParent = Temp(typeof(JsValue));
        var ctorParent = Temp(typeof(JsObject));
        if (ci.HasHeritage)
        {
            EmitValue(node.SuperClass);
            LoadRealm();
            il.Emit(OpCodes.Ldloca, ctorParent);
            Call(nameof(Op.ClassProtoParent));
            il.Emit(OpCodes.Stloc, protoParent);
        }
        else
        {
            il.Emit(OpCodes.Ldsfld, R.Null);
            il.Emit(OpCodes.Stloc, protoParent);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Stloc, ctorParent);
        }

        var f = DeclareLocal(typeof(JsValue));
        var proto = DeclareLocal(typeof(JsObject));
        var fObject = DeclareLocal(typeof(JsObject));
        EmitConstant(ci.Constructor.Code);
        EmitParentEnvironment();
        LoadRealm();
        il.Emit(OpCodes.Ldloc, protoParent);
        il.Emit(OpCodes.Ldloc, ctorParent);
        if (dynamicName is not null)
            dynamicName();
        else
            EmitString(name ?? "");
        il.Emit(ci.HasHeritage ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
        Call(nameof(Op.MakeClass));
        il.Emit(OpCodes.Stloc, f);
        il.Emit(OpCodes.Ldloc, f);
        Call(nameof(Op.HomeOf));
        il.Emit(OpCodes.Stloc, proto);
        il.Emit(OpCodes.Ldloc, f);
        il.Emit(OpCodes.Ldfld, R.O);
        il.Emit(OpCodes.Castclass, typeof(JsObject));
        il.Emit(OpCodes.Stloc, fObject);
        Free(protoParent);
        Free(ctorParent);

        // Instance field keys, evaluated in order with the methods' computed keys.
        LocalBuilder instanceKeys = null;
        int instanceKeyCount = ci.InstanceInitializer?.Elements.Count(e => e.KeyIndex >= 0) ?? 0;
        if (instanceKeyCount > 0)
        {
            instanceKeys = DeclareLocal(typeof(object[]));
            il.Emit(OpCodes.Ldc_I4, instanceKeyCount);
            il.Emit(OpCodes.Newarr, typeof(object));
            il.Emit(OpCodes.Stloc, instanceKeys);
        }
        var staticKeys = new Dictionary<FunctionInfo, LocalBuilder>();
        var key = Temp(typeof(object));
        foreach (var element in node.Body.Body)
        {
            switch (element)
            {
                case MethodDefinition { Kind: PropertyKind.Constructor }:
                    break;
                case MethodDefinition md:
                {
                    var method = (FunctionInfo)md.Value.UserData;
                    var home = md.Static ? fObject : proto;
                    if (md.Key is PrivateIdentifier pk)
                    {
                        EmitPrivateName(pk);
                        il.Emit(OpCodes.Stloc, key);
                        il.Emit(OpCodes.Ldloc, f);
                        il.Emit(OpCodes.Ldloc, key);
                        il.Emit(OpCodes.Castclass, typeof(PrivateName));
                        EmitMethodClosure(method, home, key);
                        il.Emit(OpCodes.Ldc_I4, md.Kind switch { PropertyKind.Get => 1, PropertyKind.Set => 2, _ => 0 });
                        Call(md.Static ? nameof(Op.AddStaticPrivateMethod) : nameof(Op.AddPrivateMethod));
                        break;
                    }
                    EmitKey(md.Key, md.Computed);
                    il.Emit(OpCodes.Stloc, key);
                    il.Emit(OpCodes.Ldloc, home);
                    il.Emit(OpCodes.Ldloc, key);
                    EmitMethodClosure(method, home, key);
                    if (md.Kind is PropertyKind.Get or PropertyKind.Set)
                    {
                        il.Emit(md.Kind == PropertyKind.Get ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                        il.Emit(OpCodes.Ldc_I4_0);
                        Call(nameof(Op.DefineAccessor));
                    }
                    else
                        Call(nameof(Op.DefineMethod));
                    break;
                }
                case PropertyDefinition pd when pd.Key is not PrivateIdentifier:
                {
                    var owner = pd.Static ? ci.StaticInitializers.First(s => s.Elements[0].Node == pd) : ci.InstanceInitializer;
                    var e = owner.Elements.First(x => x.Node == pd);
                    LocalBuilder keys;
                    if (pd.Static)
                    {
                        keys = staticKeys[owner] = DeclareLocal(typeof(object[]));
                        il.Emit(OpCodes.Ldc_I4_1);
                        il.Emit(OpCodes.Newarr, typeof(object));
                        il.Emit(OpCodes.Stloc, keys);
                    }
                    else
                        keys = instanceKeys;
                    // The key first, into a local: a computed key may suspend (await), which needs the stack empty.
                    EmitKey(pd.Key, pd.Computed);
                    il.Emit(OpCodes.Stloc, key);
                    il.Emit(OpCodes.Ldloc, keys);
                    il.Emit(OpCodes.Ldc_I4, e.KeyIndex);
                    il.Emit(OpCodes.Ldloc, key);
                    il.Emit(OpCodes.Stelem_Ref);
                    break;
                }
            }
        }
        Free(key);

        if (ci.InstanceInitializer is { } instance)
        {
            if (instanceKeys is not null)
            {
                il.Emit(OpCodes.Ldloc, f);
                il.Emit(OpCodes.Ldloc, instanceKeys);
                Call(nameof(Op.SetFieldKeys));
            }
            il.Emit(OpCodes.Ldloc, f);
            EmitConstant(instance.Code);
            EmitParentEnvironment();
            LoadRealm();
            il.Emit(OpCodes.Ldloc, proto);
            il.Emit(OpCodes.Ldloc, f);
            il.Emit(OpCodes.Ldfld, R.O);
            il.Emit(OpCodes.Castclass, typeof(ScriptFunction));
            Call(nameof(Op.Elements));
            Call(nameof(Op.MakeInitializer));
            Call(nameof(Op.SetFieldInitializer));
        }

        // The class's own name inside its body is initialized before static elements run.
        if (node.Id is not null && ci.Scope.Find(node.Id.Name) is { Kind: BindingKind.ClassInner } inner)
        {
            il.Emit(OpCodes.Ldloc, f);
            StoreBinding(inner, Kind.Value);
        }

        foreach (var s in ci.StaticInitializers)
        {
            EmitConstant(s.Code);
            EmitParentEnvironment();
            LoadRealm();
            il.Emit(OpCodes.Ldloc, fObject);
            if (staticKeys.TryGetValue(s, out var keys))
                il.Emit(OpCodes.Ldloc, keys);
            else
                il.Emit(OpCodes.Ldnull);
            Call(nameof(Op.ElementsWithKeys));
            Call(nameof(Op.MakeInitializer));
            il.Emit(OpCodes.Ldloc, f);
            Call(nameof(Op.Call0));
            il.Emit(OpCodes.Pop);
        }

        il.Emit(OpCodes.Ldloc, f);
        scope = saved;
    }

    /// <summary>A base class constructor's first step: its instance's private methods and fields.</summary>
    void EmitInitializeInstance()
    {
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldfld, R.O);
        il.Emit(OpCodes.Castclass, typeof(JsObject));
        il.Emit(OpCodes.Ldarg_0);
        Call(nameof(Op.InitializeInstance));
    }

    /// <summary>A derived constructor's result: an object it returned, else its <c>this</c> (which must be bound).</summary>
    void EmitDerivedReturn()
    {
        il.Emit(OpCodes.Ldloc, returnLocal);
        LoadBinding(info.This, checkTdz: false);
        Call(nameof(Op.DerivedReturn));
        il.Emit(OpCodes.Stloc, returnLocal);
    }

    /// <summary><c>constructor() {}</c> or <c>constructor(...args) { super(...args); }</c>.</summary>
    void EmitDefaultConstructor()
    {
        if (info.Kind == FunctionKind.BaseConstructor)
        {
            EmitInitializeInstance();
            return;
        }
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_2);
        LoadBinding(info.This, checkTdz: false);
        il.Emit(OpCodes.Ldarg_3);
        Call(nameof(Op.SuperCall));
        StoreBinding(info.This, Kind.Value);
    }

    /// <summary>Fields (each defined on <c>this</c> in order) or a static block.</summary>
    void EmitInitializerBody()
    {
        foreach (var e in info.Elements)
        {
            if (e.Block is { } block)
            {
                EmitStatements(block.Body);
                continue;
            }
            var pd = (PropertyDefinition)e.Node;
            LoadBinding(info.This, checkTdz: false);
            if (e.PrivateName is { } pn)
            {
                LoadBinding(pn, checkTdz: false);
                il.Emit(OpCodes.Ldfld, R.O);
                il.Emit(OpCodes.Castclass, typeof(PrivateName));
                EmitFieldValue(pd, pn.Name);
                Call(nameof(Op.DefinePrivateField));
            }
            else
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldc_I4, e.KeyIndex);
                Call(nameof(Op.FieldKey));
                if (StaticKey(pd.Key, pd.Computed) is { } name)
                    EmitFieldValue(pd, name);
                else
                {
                    var key = Temp(typeof(object));
                    il.Emit(OpCodes.Dup);
                    il.Emit(OpCodes.Stloc, key);
                    if (pd.Value is FunctionExpression { Id: null } or ArrowFunctionExpression or ClassExpression { Id: null })
                        EmitNamedDynamic(pd.Value, key);
                    else if (pd.Value is not null)
                        EmitValue(pd.Value);
                    else
                        Undefined();
                    Free(key);
                }
                Call(nameof(Op.DefineField));
            }
        }
    }

    void EmitFieldValue(PropertyDefinition pd, string name)
    {
        if (pd.Value is null)
            Undefined();
        else
            EmitNamed(pd.Value, name);
    }
}
