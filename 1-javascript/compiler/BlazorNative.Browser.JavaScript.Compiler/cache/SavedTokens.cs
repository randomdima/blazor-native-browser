using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// The metadata tokens of the runtime's members (the runtime library's methods, constructors, fields and types) in a code
/// cache image's module, looked up once: the image's IL generator (<see cref="PersistedAssemblyBuilder"/>'s) asks its
/// module for a member's handle at every instruction, testing whether it was made from a type builder, and counts a call's
/// stack effect from a fresh copy of the method's parameters. The same look-ups <see cref="BatchILGenerator"/> saves the
/// live method.
/// </summary>
/// <remarks>
/// They were two thirds of emission on the thread emitting YouTube's app script's chunks ahead, at its first visit, when
/// every method is recorded (Youtube-Plan YT18). Members of the image itself (its methods, a type builder's) keep the
/// generator's own path, which reserves their tokens until the image is saved. A call emitted by token tells the
/// generator its stack effect through its own <c>UpdateStackSize</c> (an <see cref="UnsafeAccessor"/>, probed once;
/// where the library lacks it the generator is used as it is).
/// </remarks>
sealed class SavedTokens(ModuleBuilder module)
{
    readonly Dictionary<MemberInfo, (int Token, int Change)> members = new(ReferenceEqualityComparer.Instance);
    readonly Lock gate = new();

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateStackSize")]
    static extern void UpdateStackSize([UnsafeAccessorType("System.Reflection.Emit.ILGeneratorImpl, System.Reflection.Emit")] object il, int change);

    public static readonly bool Supported = Probe();

    static bool Probe()
    {
        try
        {
            var assembly = new PersistedAssemblyBuilder(new AssemblyName("jsc-probe"), typeof(object).Assembly);
            var il = assembly.DefineDynamicModule("jsc-probe").DefineType("Probe").DefineMethod("M", MethodAttributes.Static, typeof(void), Type.EmptyTypes).GetILGenerator();
            UpdateStackSize(il, 0);
            return true;
        }
        catch (Exception e) when (e is MissingMemberException or NotSupportedException or PlatformNotSupportedException or InvalidCastException or TypeLoadException)
        {
            return false;
        }
    }

    /// <summary>Whether <paramref name="member"/> is the runtime's own (a reflection object of a loaded type), whose
    /// token the module gives at once: not a builder's, not a generic method's instantiation (a method specification).</summary>
    static bool IsRuntime(MemberInfo member) => member.GetType().Name switch
    {
        "RuntimeMethodInfo" => !((MethodInfo)member).IsGenericMethod,
        "RuntimeConstructorInfo" or "RtFieldInfo" or "MdFieldInfo" or "RuntimeType" => true,
        _ => false,
    };

    (int Token, int Change) Find(MemberInfo member)
    {
        using var _ = gate.EnterScope();
        if (!members.TryGetValue(member, out var found))
            members[member] = found = member switch
            {
                MethodInfo m => (module.GetMethodMetadataToken(m), (m.ReturnType == typeof(void) ? 0 : 1) - m.GetParameters().Length - (m.IsStatic ? 0 : 1)),
                ConstructorInfo c => (module.GetMethodMetadataToken(c), -1 - c.GetParameters().Length),
                FieldInfo f => (module.GetFieldMetadataToken(f), 0),
                Type t => (module.GetTypeMetadataToken(t), 0),
                _ => throw new ArgumentException("no token for " + member, nameof(member)),
            };
        return found;
    }

    /// <summary>Emits <paramref name="opcode"/> with <paramref name="member"/> into the image's <paramref name="il"/> by its
    /// token; false, emitting nothing, for a member that is not the runtime's.</summary>
    public bool TryEmit(ILGenerator il, OpCode opcode, MemberInfo member)
    {
        if (!Supported || !IsRuntime(member))
            return false;
        var (token, change) = Find(member);
        il.Emit(opcode, token);
        if (opcode.FlowControl == FlowControl.Call && member is MethodBase)
            // newobj pushes the object where a call of a constructor (a base's, chained) pops its this.
            UpdateStackSize(il, (opcode == OpCodes.Newobj ? change + 2 : change) - opcode.EvaluationStackDelta);
        return true;
    }
}
