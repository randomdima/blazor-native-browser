namespace System.Runtime.CompilerServices;

/// <summary>The runtime's own convention (it matches the attribute by name): an assembly carrying it may use the named
/// assembly's non-public members. Tier-0 methods' assemblies carry it for the compiler and the runtime.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
sealed class IgnoresAccessChecksToAttribute(string assemblyName) : Attribute
{
    public string AssemblyName { get; } = assemblyName;
}
