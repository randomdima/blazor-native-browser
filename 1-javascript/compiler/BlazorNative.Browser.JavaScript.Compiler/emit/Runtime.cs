using System.Collections.Frozen;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>The runtime members emitted code refers to, found once by reflection.</summary>
static class R
{
    public static readonly Type V = typeof(JsValue);
    public static readonly ConstructorInfo NumberValue = V.GetConstructor([typeof(double)]);
    public static readonly ConstructorInfo ObjectValue = V.GetConstructor([typeof(object)]);
    public static readonly FieldInfo D = V.GetField(nameof(JsValue.D));
    public static readonly FieldInfo O = V.GetField(nameof(JsValue.O));
    public static readonly FieldInfo Undefined = V.GetField(nameof(JsValue.Undefined));
    public static readonly FieldInfo Null = V.GetField(nameof(JsValue.Null));
    public static readonly FieldInfo True = V.GetField(nameof(JsValue.True));
    public static readonly FieldInfo False = V.GetField(nameof(JsValue.False));
    public static readonly FieldInfo Uninitialized = V.GetField(nameof(JsValue.Uninitialized));
    public static readonly FieldInfo Hole = V.GetField(nameof(JsValue.Hole));
    public static readonly FieldInfo UninitializedTag = typeof(Tag).GetField(nameof(Tag.Uninitialized));

    public static readonly FieldInfo CodeDelegate = typeof(FunctionCode).GetField(nameof(FunctionCode.Delegate));
    public static readonly FieldInfo CodeOfFunction = typeof(ScriptFunction).GetField(nameof(ScriptFunction.Code));
    public static readonly FieldInfo CodePosition = typeof(FunctionCode).GetField(nameof(FunctionCode.Position));
    public static readonly FieldInfo CodeOsrState = typeof(FunctionCode).GetField(nameof(FunctionCode.OsrState));
    public static readonly FieldInfo NextErrorThrown = typeof(Realm).GetField(nameof(Realm.NextErrorThrown));
    public static readonly FieldInfo FunctionEnv = typeof(ScriptFunction).GetField(nameof(ScriptFunction.Env));
    public static readonly FieldInfo FunctionHome = typeof(ScriptFunction).GetField(nameof(ScriptFunction.HomeObject));
    public static readonly FieldInfo FunctionOuter = typeof(ScriptFunction).GetField(nameof(ScriptFunction.Outer));
    public static readonly FieldInfo FunctionRealm = typeof(JsFunction).GetField(nameof(JsFunction.Realm));
    public static readonly FieldInfo InterruptsPending = typeof(BlazorNative.Browser.JavaScript.Op).GetField(nameof(BlazorNative.Browser.JavaScript.Op.InterruptsPending));
    public static readonly FieldInfo Constants = typeof(FunctionCode).GetField(nameof(FunctionCode.Constants));
    public static readonly FieldInfo BodyConstants = typeof(FunctionCode).GetField(nameof(FunctionCode.BodyConstants));

    static readonly Type G = typeof(GeneratorObject);
    public static readonly FieldInfo GeneratorState = G.GetField(nameof(GeneratorObject.State));
    public static readonly FieldInfo GeneratorResuming = G.GetField(nameof(GeneratorObject.Resuming));
    public static readonly FieldInfo GeneratorSuspendKind = G.GetField(nameof(GeneratorObject.SuspendKind));
    public static readonly FieldInfo GeneratorMode = G.GetField(nameof(GeneratorObject.Mode));
    public static readonly FieldInfo GeneratorSent = G.GetField(nameof(GeneratorObject.Sent));
    public static readonly FieldInfo GeneratorEnv = G.GetField(nameof(GeneratorObject.Env));
    /// <summary>The spill arrays by kind: references, values, doubles, integers (FunctionEmitter.SpillArray).</summary>
    public static readonly FieldInfo[] SpillArrays =
    [
        G.GetField(nameof(GeneratorObject.SpillRefs)),
        G.GetField(nameof(GeneratorObject.SpillValues)),
        G.GetField(nameof(GeneratorObject.SpillNumbers)),
        G.GetField(nameof(GeneratorObject.SpillInts)),
    ];
    public static readonly FieldInfo YieldStarValue = typeof(BlazorNative.Browser.JavaScript.Op.YieldStar).GetField(nameof(BlazorNative.Browser.JavaScript.Op.YieldStar.Value));
    public static readonly MethodInfo Interrupted = typeof(ScriptCompiler).GetMethod(nameof(ScriptCompiler.ThrowInterrupted));

    public static readonly MethodInfo DoubleToInt32 = typeof(Conversions).GetMethod(nameof(Conversions.DoubleToInt32));
    public static readonly MethodInfo NumberToString = typeof(Conversions).GetMethod(nameof(Conversions.NumberToString));

    static readonly FrozenDictionary<string, MethodInfo> ops = typeof(Op).GetMethods(BindingFlags.Public | BindingFlags.Static)
        .GroupBy(m => m.Name).ToFrozenDictionary(g => g.Key, g => g.First());

    /// <summary>A method of <see cref="Op"/> by name; the runtime keeps them unoverloaded.</summary>
    public static MethodInfo Op(string name) => ops.TryGetValue(name, out var m) ? m : throw new MissingMethodException(nameof(BlazorNative.Browser.JavaScript.Op), name);

    static readonly MethodInfo UnsafeAsDefinition = typeof(Unsafe).GetMethods().Single(m => m.Name == nameof(Unsafe.As) && m.GetGenericArguments().Length == 1);
    static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, MethodInfo> unsafeAs = [];

    /// <summary><c>Unsafe.As&lt;T&gt;</c> for <paramref name="type"/>, made once: every constant's load names it.</summary>
    public static MethodInfo UnsafeAs(Type type) => unsafeAs.GetOrAdd(type, static t => UnsafeAsDefinition.MakeGenericMethod(t));

    /// <summary>The delegate type of a compiled function with <paramref name="signature"/> IL arguments (or the array form).</summary>
    public static Type DelegateType(int signature) => signature switch
    {
        0 => typeof(Code0),
        1 => typeof(Code1),
        2 => typeof(Code2),
        3 => typeof(Code3),
        4 => typeof(Code4),
        5 => typeof(Code5),
        6 => typeof(Code6),
        _ => typeof(CodeArray),
    };

    /// <summary>A suspending function's body method: the function, unused <c>this</c> and <c>new.target</c>, its frame.</summary>
    public static readonly Type[] BodyParameterTypes = [typeof(ScriptFunction), V, typeof(JsObject), typeof(GeneratorObject)];
    /// <summary>A runtime-async body: the function, unused <c>this</c> and <c>new.target</c>, its call's <see cref="AsyncRun"/>.</summary>
    public static readonly Type[] AsyncBodyParameterTypes = [typeof(ScriptFunction), V, typeof(JsObject), typeof(AsyncRun)];
    public static readonly MethodInfo UnsafeAwaitAwaiter = typeof(AsyncHelpers).GetMethod(nameof(AsyncHelpers.UnsafeAwaitAwaiter)).MakeGenericMethod(typeof(JsAwaiter));
    public static readonly MethodInfo AwaiterResult = typeof(JsAwaiter).GetMethod(nameof(JsAwaiter.GetResult));

    public static Type[] ParameterTypes(int signature)
    {
        if (signature == FunctionCode.ArraySignature)
            return [typeof(ScriptFunction), V, typeof(JsObject), typeof(JsValue[])];
        var types = new Type[3 + signature];
        types[0] = typeof(ScriptFunction);
        types[1] = V;
        types[2] = typeof(JsObject);
        for (int i = 0; i < signature; i++)
            types[3 + i] = V;
        return types;
    }
}
