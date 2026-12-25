using System.Runtime.InteropServices;

namespace BlazorNative.Browser.App.Native;

/// <summary>
/// The C library's heap, where the runtime's JIT and Reflection.Emit work: glibc keeps what they freed in its arenas, one
/// for every few threads, and gives it back only when asked (Memory-Plan ME13).
/// </summary>
/// <remarks>Found at run time: other C libraries (musl, Windows') and os.net have no <c>malloc_trim</c>, and nothing is
/// done there.</remarks>
internal static unsafe class NativeHeap
{
    private static readonly delegate* unmanaged<nuint, int> MallocTrim = Find();

    public static bool CanTrim => MallocTrim != null;

    /// <summary>Gives the pages glibc's arenas hold free back to the system: a few milliseconds, on any thread; each
    /// arena is locked while it is walked.</summary>
    public static void Trim()
    {
        if (CanTrim)
            MallocTrim(0);
    }

    private static delegate* unmanaged<nuint, int> Find()
    {
        if (!OperatingSystem.IsLinux())
            return null;
        try
        {
            return NativeLibrary.TryLoad("libc.so.6", out nint libc) && NativeLibrary.TryGetExport(libc, "gnu_get_libc_version", out _)
                && NativeLibrary.TryGetExport(libc, "malloc_trim", out nint trim) ? (delegate* unmanaged<nuint, int>)trim : null;
        }
        catch (Exception)
        {
            // A runtime that cannot load native libraries (os.net).
            return null;
        }
    }
}
