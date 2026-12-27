using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// The IL generator of a tier-0 method in a batch's emitted assembly: the runtime's own, with each member's, type's and
/// string's metadata token looked up once per module and emitted as an operand, where the runtime's generator asks its
/// module for the token again at every instruction (a QCall into its metadata emitter, and for a call a member reference
/// signature built from the method's parameters). Everything else is the runtime's generator's. An optimised method's
/// is the same over the tokens of its own (<see cref="DynamicTokens"/>).
/// </summary>
/// <remarks>Those look-ups were 65 % of emission on the thread emitting YouTube's app script's chunks ahead (Youtube-Plan
/// YT18); 20,000 statements of a string, a static field and a call emit in 2 ms here against 28 ms. A call emitted by its
/// token tells the runtime's generator its stack effect (<see cref="UpdateStackSize"/>, a member of its own, as its
/// <c>EmitCall</c> does), so the method's maximum stack stays right. Used only where the runtime has that member
/// (<see cref="Supported"/>, probed once): elsewhere the runtime's generator is used as it is.</remarks>
sealed class BatchILGenerator(ILGenerator inner, BatchILGenerator.Tokens tokens) : ILGenerator
{
    /// <summary>What instructions name members and strings by.</summary>
    internal abstract class Tokens
    {
        public int Of(FieldInfo field) => Find(field).Token;
        public int Of(Type type) => Find(type).Token;
        public int Of(MethodBase method) => Find(method).Token;

        /// <summary>A method's token and its call's stack effect with <paramref name="newobj"/> or a call.</summary>
        public (int Token, int Change) Call(MethodBase method, bool newobj)
        {
            var (token, change) = Find(method);
            // Kept for a call; newobj pushes the object where a call of a constructor (a base's, chained) pops its this.
            return (token, newobj ? change + 2 : change);
        }

        public abstract int String(string text);

        /// <summary>A member's token and, for a method, a call's stack effect.</summary>
        protected abstract (int Token, int Change) Find(MemberInfo member);

        protected static int StackEffect(MethodBase method) =>
            (method is MethodInfo m && m.ReturnType != typeof(void) ? 1 : 0) - method.GetParameters().Length - (method.IsStatic ? 0 : 1);
    }

    /// <summary>A module's tokens; shared by the units of a realm, which may emit on two threads at once (a page's thread
    /// and the chunks emitted ahead).</summary>
    sealed class ModuleTokens(ModuleBuilder module) : Tokens
    {
        readonly Dictionary<MemberInfo, (int Token, int Change)> members = new(ReferenceEqualityComparer.Instance);
        readonly Dictionary<string, int> strings = new(StringComparer.Ordinal);
        readonly Lock gate = new();

        public override int String(string text)
        {
            lock (gate)
            {
                if (!strings.TryGetValue(text, out int token))
                    strings[text] = token = module.GetStringMetadataToken(text);
                return token;
            }
        }

        /// <remarks>By reference: reflection gives one instance per member of a runtime type (and <see cref="R.UnsafeAs"/>
        /// one per instantiation), while a <see cref="MethodBuilder"/> equals any other of the same name and signature,
        /// so the batches' <c>js:anonymous#0</c> would all have had the first one's token.</remarks>
        protected override (int Token, int Change) Find(MemberInfo member)
        {
            lock (gate)
            {
                if (!members.TryGetValue(member, out var found))
                    members[member] = found = member switch
                    {
                        // A method not yet made gives no parameters; the calls of one go through the runtime's generator.
                        MethodBuilder b => (module.GetMethodMetadataToken(b), 0),
                        MethodInfo m => (module.GetMethodMetadataToken(m), StackEffect(m)),
                        ConstructorInfo c => (module.GetMethodMetadataToken(c), StackEffect(c)),
                        FieldInfo f => (module.GetFieldMetadataToken(f), 0),
                        Type t => (module.GetTypeMetadataToken(t), 0),
                        _ => throw new ArgumentException("no token for " + member, nameof(member)),
                    };
                return found;
            }
        }
    }

    static readonly ConditionalWeakTable<Module, ModuleTokens> Modules = [];

    /// <summary>The generator for <paramref name="method"/>'s body: this one where supported, else the runtime's; and the
    /// runtime's for a runtime-async body (<see cref="CompileOptions.RuntimeAsync"/>, off by default), whose IL the JIT
    /// refused as invalid when emitted so.</summary>
    public static ILGenerator For(MethodBuilder method)
    {
        var il = method.GetILGenerator();
        return Supported.Value && method.Module is ModuleBuilder module && (method.GetMethodImplementationFlags() & MethodImplAttributes.Async) == 0
            ? new BatchILGenerator(il, Modules.GetValue(module, static m => new ModuleTokens((ModuleBuilder)m)))
            : il;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateStackSize")]
    static extern void UpdateStackSize([UnsafeAccessorType("System.Reflection.Emit.RuntimeILGenerator")] object il, OpCode opcode, int change);

    /// <summary>Whether this runtime's generator has the members a call by token needs (CoreCLR's has; another runtime's
    /// may not, and then keeps its own generator).</summary>
    /// <remarks>os.net has no <c>RuntimeILGenerator</c> (its emitted assemblies are <see cref="PersistedAssemblyBuilder"/>s):
    /// the accessor throws <see cref="TypeLoadException"/> there, which the lazy value would otherwise rethrow at every
    /// batch, and no page showed.</remarks>
    internal static readonly Lazy<bool> Supported = new(() =>
    {
        try
        {
            var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("js-probe"), AssemblyBuilderAccess.RunAndCollect);
            var il = assembly.DefineDynamicModule("js-probe").DefineType("Probe").DefineMethod("M", MethodAttributes.Static, typeof(void), Type.EmptyTypes).GetILGenerator();
            UpdateStackSize(il, OpCodes.Nop, 0);
            return true;
        }
        catch (Exception e) when (e is MissingMemberException or NotSupportedException or PlatformNotSupportedException or InvalidCastException or TypeLoadException)
        {
            return false;
        }
    });

    public override int ILOffset => inner.ILOffset;

    public override void Emit(OpCode opcode) => inner.Emit(opcode);

    public override void Emit(OpCode opcode, byte arg) => inner.Emit(opcode, arg);

    public override void Emit(OpCode opcode, short arg) => inner.Emit(opcode, arg);

    /// <remarks>A constant in its short form, as the runtime's generator writes locals' and arguments' but not constants:
    /// most of a method's constants' indexes are under 128.</remarks>
    public override void Emit(OpCode opcode, int arg) => EmitInt(inner, opcode, arg);

    /// <summary><paramref name="opcode"/> with <paramref name="arg"/> into <paramref name="il"/>, an <c>ldc.i4</c> in its
    /// shortest form.</summary>
    internal static void EmitInt(ILGenerator il, OpCode opcode, int arg)
    {
        if (opcode != OpCodes.Ldc_I4)
            il.Emit(opcode, arg);
        else if (arg is >= -1 and <= 8)
            il.Emit(ShortConstants[arg + 1]);
        else if (arg is >= sbyte.MinValue and <= sbyte.MaxValue)
            il.Emit(OpCodes.Ldc_I4_S, (sbyte)arg);
        else
            il.Emit(opcode, arg);
    }

    static readonly OpCode[] ShortConstants = [OpCodes.Ldc_I4_M1, OpCodes.Ldc_I4_0, OpCodes.Ldc_I4_1, OpCodes.Ldc_I4_2, OpCodes.Ldc_I4_3,
        OpCodes.Ldc_I4_4, OpCodes.Ldc_I4_5, OpCodes.Ldc_I4_6, OpCodes.Ldc_I4_7, OpCodes.Ldc_I4_8];

    public override void Emit(OpCode opcode, long arg) => inner.Emit(opcode, arg);

    public override void Emit(OpCode opcode, float arg) => inner.Emit(opcode, arg);

    public override void Emit(OpCode opcode, double arg) => inner.Emit(opcode, arg);

    public override void Emit(OpCode opcode, string str) => inner.Emit(opcode, tokens.String(str));

    public override void Emit(OpCode opcode, MethodInfo meth) => EmitMethod(opcode, meth);

    public override void Emit(OpCode opcode, ConstructorInfo con) => EmitMethod(opcode, con);

    void EmitMethod(OpCode opcode, MethodBase method)
    {
        if (opcode.FlowControl != FlowControl.Call)
        {
            // ldftn, ldvirtftn, ldtoken: their stack effect is the opcode's.
            inner.Emit(opcode, tokens.Of(method));
            return;
        }
        if (method is MethodBuilder builder)
        {
            // A direct call within the batch: a method not yet made gives no parameters to count.
            inner.Emit(opcode, builder);
            return;
        }
        var (token, change) = tokens.Call(method, opcode == OpCodes.Newobj);
        inner.Emit(opcode, token);
        UpdateStackSize(inner, opcode, change - opcode.EvaluationStackDelta);
    }

    public override void Emit(OpCode opcode, FieldInfo field) => inner.Emit(opcode, tokens.Of(field));

    public override void Emit(OpCode opcode, Type cls) => inner.Emit(opcode, tokens.Of(cls));

    public override void Emit(OpCode opcode, Label label) => inner.Emit(opcode, label);

    public override void Emit(OpCode opcode, Label[] labels) => inner.Emit(opcode, labels);

    public override void Emit(OpCode opcode, LocalBuilder local) => inner.Emit(opcode, local);

    public override void Emit(OpCode opcode, SignatureHelper signature) => inner.Emit(opcode, signature);

    public override void EmitCall(OpCode opcode, MethodInfo methodInfo, Type[] optionalParameterTypes)
    {
        if (optionalParameterTypes is { Length: > 0 })
            inner.EmitCall(opcode, methodInfo, optionalParameterTypes);
        else
            Emit(opcode, methodInfo);
    }

    public override void EmitCalli(OpCode opcode, CallingConventions callingConvention, Type returnType, Type[] parameterTypes, Type[] optionalParameterTypes) =>
        inner.EmitCalli(opcode, callingConvention, returnType, parameterTypes, optionalParameterTypes);

    public override void EmitCalli(OpCode opcode, System.Runtime.InteropServices.CallingConvention unmanagedCallConv, Type returnType, Type[] parameterTypes) =>
        inner.EmitCalli(opcode, unmanagedCallConv, returnType, parameterTypes);

    public override Label BeginExceptionBlock() => inner.BeginExceptionBlock();

    public override void EndExceptionBlock() => inner.EndExceptionBlock();

    public override void BeginExceptFilterBlock() => inner.BeginExceptFilterBlock();

    public override void BeginCatchBlock(Type exceptionType) => inner.BeginCatchBlock(exceptionType);

    public override void BeginFaultBlock() => inner.BeginFaultBlock();

    public override void BeginFinallyBlock() => inner.BeginFinallyBlock();

    public override Label DefineLabel() => inner.DefineLabel();

    public override void MarkLabel(Label loc) => inner.MarkLabel(loc);

    public override LocalBuilder DeclareLocal(Type localType, bool pinned) => inner.DeclareLocal(localType, pinned);

    public override void UsingNamespace(string usingNamespace) => inner.UsingNamespace(usingNamespace);

    public override void BeginScope() => inner.BeginScope();

    public override void EndScope() => inner.EndScope();
}
