using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace IdleGuard.Services.Windows;

public static class AdministratorService
{
    internal const string EnableOnRestart = "--enable-administrator";
    public static string? LaunchError { get; set; }
    [SupportedOSPlatform("windows")]
    public static bool IsAdministrator
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    [SupportedOSPlatform("windows")]
    internal static string CurrentUserSid
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User!.Value;
        }
    }

    [SupportedOSPlatform("windows")]
    internal static bool CanElevateCurrentUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        // TokenElevationTypeLimited identifies the filtered half of a split administrator token.
        return GetTokenInformation(identity.AccessToken, 18, out var elevationType, sizeof(int), out _) && elevationType == 3;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, out int value, int length, out int returnedLength);

    [SupportedOSPlatform("windows")]
    public static void StartElevated(bool background, bool enableAdministrator = false)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Executable path is unavailable.");
        var arguments = $"--wait-for-exit {Environment.ProcessId}";
        if (background) arguments += " --background";
        if (enableAdministrator) arguments += $" {EnableOnRestart} {CurrentUserSid}";
        // The child waits for this process to release the singleton before starting its listener.
        using var process = Process.Start(new ProcessStartInfo(executable)
        {
            UseShellExecute = true, Verb = "runas",
            Arguments = arguments
        });
        if (process is null) throw new InvalidOperationException("Administrator restart did not start.");
    }
}
