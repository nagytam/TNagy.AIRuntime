using System.Runtime.InteropServices;

namespace TNagy.AIRuntime;

/// <summary>Describes the operating system the library runs on.</summary>
public static class PlatformInfo
{
    public static bool IsWindows => OperatingSystem.IsWindows();

    public static bool IsMacOS => OperatingSystem.IsMacOS();

    public static bool IsLinux => OperatingSystem.IsLinux();

    public static string OperatingSystemName =>
        IsWindows ? "Windows" : IsMacOS ? "macOS" : IsLinux ? "Linux" : RuntimeInformation.OSDescription;

    public static string Architecture => RuntimeInformation.OSArchitecture.ToString();
}
