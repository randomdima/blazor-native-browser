using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// Emits the same IL into the method that runs now and into its copy in a code cache image (JS9): labels and locals are
/// pairs, and a call of another compiled function's method names that function's copy in the image
/// (<see cref="CodeRecorder.Callee"/>).
/// </summary>
sealed class TeeILGenerator(ILGenerator live, ILGenerator saved, CodeRecorder recorder, CodeRecorder.Entry owner) : ILGenerator
{
    readonly List<(Label Live, Label Saved)> labels = [];

    sealed class TeeLocal(LocalBuilder live, LocalBuilder saved) : LocalBuilder
    {
        public readonly LocalBuilder Live = live, Saved = saved;
        public override Type LocalType => Live.LocalType;
        public override int LocalIndex => Live.LocalIndex;
        public override bool IsPinned => Live.IsPinned;
    }

    Label Pair(Label l, Label s)
    {
        labels.Add((l, s));
        return CreateLabel(labels.Count - 1);
    }

    (Label Live, Label Saved) Of(Label label) => labels[label.Id];

    public override int ILOffset => live.ILOffset;

    public override void Emit(OpCode opcode)
    {
        live.Emit(opcode);
        saved.Emit(opcode);
    }

    public override void Emit(OpCode opcode, byte arg)
    {
        live.Emit(opcode, arg);
        saved.Emit(opcode, arg);
    }

    public override void Emit(OpCode opcode, short arg)
    {
        live.Emit(opcode, arg);
        saved.Emit(opcode, arg);
    }

    /// <remarks>A constant in its short form in the image too, as <see cref="BatchILGenerator"/> writes the live one's:
    /// long forms were a tenth of YouTube's app script's image.</remarks>
    public override void Emit(OpCode opcode, int arg)
    {
        live.Emit(opcode, arg);
        BatchILGenerator.EmitInt(saved, opcode, arg);
    }

    public override void Emit(OpCode opcode, long arg)
    {
        live.Emit(opcode, arg);
        saved.Emit(opcode, arg);
    }

    public override void Emit(OpCode opcode, float arg)
    {
        live.Emit(opcode, arg);
        saved.Emit(opcode, arg);
    }

    public override void Emit(OpCode opcode, double arg)
    {
        live.Emit(opcode, arg);
        saved.Emit(opcode, arg);
    }

    public override void Emit(OpCode opcode, string str)
    {
        live.Emit(opcode, str);
        saved.Emit(opcode, str);
    }

    public override void Emit(OpCode opcode, MethodInfo meth)
    {
        live.Emit(opcode, meth);
        var callee = recorder.Callee(meth, owner);
        if (!recorder.Tokens.TryEmit(saved, opcode, callee))
            saved.Emit(opcode, callee);
    }

    public override void Emit(OpCode opcode, ConstructorInfo con)
    {
        live.Emit(opcode, con);
        if (!recorder.Tokens.TryEmit(saved, opcode, con))
            saved.Emit(opcode, con);
    }

    public override void Emit(OpCode opcode, FieldInfo field)
    {
        live.Emit(opcode, field);
        if (!recorder.Tokens.TryEmit(saved, opcode, field))
            saved.Emit(opcode, field);
    }

    public override void Emit(OpCode opcode, Type cls)
    {
        live.Emit(opcode, cls);
        if (!recorder.Tokens.TryEmit(saved, opcode, cls))
            saved.Emit(opcode, cls);
    }

    public override void Emit(OpCode opcode, Label label)
    {
        var (l, s) = Of(label);
        live.Emit(opcode, l);
        saved.Emit(opcode, s);
    }

    public override void Emit(OpCode opcode, Label[] labels)
    {
        live.Emit(opcode, [.. labels.Select(l => Of(l).Live)]);
        saved.Emit(opcode, [.. labels.Select(l => Of(l).Saved)]);
    }

    public override void Emit(OpCode opcode, LocalBuilder local)
    {
        var tee = (TeeLocal)local;
        live.Emit(opcode, tee.Live);
        saved.Emit(opcode, tee.Saved);
    }

    public override void Emit(OpCode opcode, SignatureHelper signature) => throw new NotSupportedException("calli by signature in a cached method");

    public override void EmitCall(OpCode opcode, MethodInfo methodInfo, Type[] optionalParameterTypes)
    {
        live.EmitCall(opcode, methodInfo, optionalParameterTypes);
        var callee = recorder.Callee(methodInfo, owner);
        if (optionalParameterTypes is { Length: > 0 } || !recorder.Tokens.TryEmit(saved, opcode, callee))
            saved.EmitCall(opcode, callee, optionalParameterTypes);
    }

    public override void EmitCalli(OpCode opcode, CallingConventions callingConvention, Type returnType, Type[] parameterTypes, Type[] optionalParameterTypes)
    {
        live.EmitCalli(opcode, callingConvention, returnType, parameterTypes, optionalParameterTypes);
        saved.EmitCalli(opcode, callingConvention, returnType, parameterTypes, optionalParameterTypes);
    }

    public override void EmitCalli(OpCode opcode, CallingConvention unmanagedCallConv, Type returnType, Type[] parameterTypes)
    {
        live.EmitCalli(opcode, unmanagedCallConv, returnType, parameterTypes);
        saved.EmitCalli(opcode, unmanagedCallConv, returnType, parameterTypes);
    }

    public override Label BeginExceptionBlock() => Pair(live.BeginExceptionBlock(), saved.BeginExceptionBlock());

    public override void EndExceptionBlock()
    {
        live.EndExceptionBlock();
        saved.EndExceptionBlock();
    }

    public override void BeginExceptFilterBlock()
    {
        live.BeginExceptFilterBlock();
        saved.BeginExceptFilterBlock();
    }

    public override void BeginCatchBlock(Type exceptionType)
    {
        live.BeginCatchBlock(exceptionType);
        saved.BeginCatchBlock(exceptionType);
    }

    public override void BeginFaultBlock()
    {
        live.BeginFaultBlock();
        saved.BeginFaultBlock();
    }

    public override void BeginFinallyBlock()
    {
        live.BeginFinallyBlock();
        saved.BeginFinallyBlock();
    }

    public override Label DefineLabel() => Pair(live.DefineLabel(), saved.DefineLabel());

    public override void MarkLabel(Label loc)
    {
        var (l, s) = Of(loc);
        live.MarkLabel(l);
        saved.MarkLabel(s);
    }

    public override LocalBuilder DeclareLocal(Type localType, bool pinned) => new TeeLocal(live.DeclareLocal(localType, pinned), saved.DeclareLocal(localType, pinned));

    public override void UsingNamespace(string usingNamespace)
    {
    }

    public override void BeginScope()
    {
    }

    public override void EndScope()
    {
    }
}
