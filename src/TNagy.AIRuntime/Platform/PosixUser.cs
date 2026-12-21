using System.Runtime.InteropServices;

namespace TNagy.AIRuntime;

/// <summary>Checks whether the current process runs as root, which decides whether apt needs sudo.</summary>
internal static class PosixUser
{
    /// <summary>True on Linux when the effective user id is 0.</summary>
    public static bool IsRoot => PlatformInfo.IsLinux && GetEffectiveUserId() == 0;

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();
}
