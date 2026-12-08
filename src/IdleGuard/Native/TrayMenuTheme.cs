using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace IdleGuard.Native;

internal static class TrayMenuTheme
{
    private const string Personalize = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private static bool _supported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362);
    private static PreferredAppMode? _appliedMode;

    internal static void Apply()
    {
        if (!_supported) return;
        var contrast = new HighContrast { Size = (uint)Marshal.SizeOf<HighContrast>() };
        var highContrast = SystemParametersInfo(0x42, contrast.Size, ref contrast, 0) && (contrast.Flags & 1) != 0;
        var mode = highContrast ? PreferredAppMode.Default : ReadWindowsMode();
        if (mode == _appliedMode) return;
        try
        {
            SetPreferredAppMode(mode);
            FlushMenuThemes();
            _appliedMode = mode;
        }
        catch (EntryPointNotFoundException) { _supported = false; }
    }

    private static PreferredAppMode ReadWindowsMode()
    {
        try { return Registry.GetValue(Personalize, "SystemUsesLightTheme", 1) is 0 ? PreferredAppMode.ForceDark : PreferredAppMode.ForceLight; }
        catch (UnauthorizedAccessException) { return PreferredAppMode.Default; }
        catch (System.Security.SecurityException) { return PreferredAppMode.Default; }
    }

    private enum PreferredAppMode { Default = 0, ForceDark = 2, ForceLight = 3 }

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrast { internal uint Size, Flags; internal nint Scheme; }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SystemParametersInfo(uint action, uint size, ref HighContrast contrast, uint flags);

    // Windows 10 1903 and newer expose these menu theme functions by ordinal.
    [DllImport("uxtheme.dll", EntryPoint = "#135")]
    private static extern PreferredAppMode SetPreferredAppMode(PreferredAppMode mode);

    [DllImport("uxtheme.dll", EntryPoint = "#136")]
    private static extern void FlushMenuThemes();
}
