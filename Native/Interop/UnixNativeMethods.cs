using System.Runtime.InteropServices;

namespace HyprNetShell.Native.Interop;

internal static partial class UnixNativeMethods
{
    [LibraryImport("libc", EntryPoint = "geteuid")]
    internal static partial uint GetEffectiveUserId();
}
