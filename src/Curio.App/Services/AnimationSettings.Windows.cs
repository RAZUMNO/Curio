using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Curio.App.Services;

public static partial class AnimationSettings
{
    private const uint SpiGetClientAreaAnimation = 0x1042;

    [SupportedOSPlatform("windows")]
    private static bool WindowsAnimationsEnabled() =>
        !SystemParametersInfo(SpiGetClientAreaAnimation, 0, out var enabled, 0) || enabled != 0;

    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfo(uint action, uint param, out int value, uint winIni);
}
