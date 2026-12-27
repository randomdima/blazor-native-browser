using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;

namespace BlazorNative.Browser.JavaScript.Compiler;

/// <summary>
/// A <see cref="DynamicMethod"/>'s tokens, one for each member however often its code names it, the runtime's entry
/// behind it shared by every method; and its generator let go once its delegate is made (<see cref="MakeDelegate"/>).
/// </summary>
/// <remarks>
/// CoreCLR's generator adds an entry to the method's token list at every call, field access and type operand, most of
/// them a boxed handle, and the method keeps the list for its life, and its generator with the IL buffer, labels and
/// fix-ups: 13 of the 16 MiB YouTube's 2,700 optimised methods held (Memory-Plan ME23). The list itself must stay: the
/// JIT resolves the tokens at the method's first call, and a callee's <see cref="DynamicMethod"/> lives through it. The
/// generator is read only for the method's descriptor, which its first delegate makes.
/// These are the runtime's private fields: where one is missing (os.net, which lets go of the generator itself) the
/// runtime's generator is used as it is, and kept.
/// </remarks>
sealed class DynamicTokens(List<object> entries) : BatchILGenerator.Tokens
{
    const int TypeTable = 0x02000000, FieldTable = 0x04000000, MethodTable = 0x06000000, StringTable = 0x70000000;

    static readonly FieldInfo Generator = Field(typeof(DynamicMethod), "_ilGenerator");
    static readonly FieldInfo Scope = Field(Generator?.FieldType, "m_scope");
    static readonly FieldInfo Entries = Field(Scope?.FieldType, "m_tokens");
    internal static readonly bool Supported = Entries?.FieldType == typeof(List<object>) && BatchILGenerator.Supported.Value;

    static FieldInfo Field(Type type, string name) => type?.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);

    static List<object> EntriesOf(object generator) => (List<object>)Entries.GetValue(Scope.GetValue(generator));

    /// <summary>A member's entry in any method's list, and a call's stack effect.</summary>
    readonly record struct Shared(object Entry, int Change);

    /// <summary>For the life of the process, so never a collectible assembly's members.</summary>
    static readonly ConcurrentDictionary<MemberInfo, Shared> SharedEntries = new(ReferenceEqualityComparer.Instance);

    readonly Dictionary<MemberInfo, (int Token, int Change)> members = new(ReferenceEqualityComparer.Instance);

    /// <summary>The generator for <paramref name="method"/>'s body: one emitting by these tokens where supported, else the
    /// runtime's.</summary>
    public static ILGenerator For(DynamicMethod method)
    {
        var il = method.GetILGenerator();
        return Supported ? new BatchILGenerator(il, new DynamicTokens(EntriesOf(il))) : il;
    }

    /// <summary>The delegate of a method whose emission is complete.</summary>
    public static Delegate MakeDelegate(DynamicMethod method, Type type)
    {
        var made = method.CreateDelegate(type);
        if (Supported && Generator.GetValue(method) is { } il)
        {
            EntriesOf(il).TrimExcess();
            Generator.SetValue(method, null);
        }
        return made;
    }

    public override int String(string text)
    {
        entries.Add(text);
        return StringTable | entries.Count - 1;
    }

    protected override (int Token, int Change) Find(MemberInfo member)
    {
        if (members.TryGetValue(member, out var found))
            return found;
        var (entry, change) = member is DynamicMethod callee ? new Shared(callee, StackEffect(callee))
            : member.IsCollectible ? Make(member)
            : SharedEntries.GetOrAdd(member, Make);
        entries.Add(entry);
        int table = member switch { Type => TypeTable, FieldInfo => FieldTable, _ => MethodTable };
        return members[member] = (table | entries.Count - 1, change);
    }

    /// <summary>The entry the runtime's generator makes for a member, taken from a method of its own.</summary>
    static Shared Make(MemberInfo member)
    {
        var il = new DynamicMethod("js-token", typeof(void), Type.EmptyTypes, typeof(DynamicTokens).Module, skipVisibility: true).GetILGenerator();
        switch (member)
        {
            case MethodInfo m:
                il.Emit(OpCodes.Call, m);
                break;
            case ConstructorInfo c:
                il.Emit(OpCodes.Newobj, c);
                break;
            case FieldInfo f:
                il.Emit(OpCodes.Ldtoken, f);
                break;
            case Type t:
                il.Emit(OpCodes.Ldtoken, t);
                break;
            default:
                throw new ArgumentException("no token for " + member, nameof(member));
        }
        return new Shared(EntriesOf(il)[^1], member is MethodBase method ? StackEffect(method) : 0);
    }
}
