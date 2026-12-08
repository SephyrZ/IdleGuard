using System.Diagnostics;
using Microsoft.Win32;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;

namespace IdleGuard.Services.Windows;

[SupportedOSPlatform("windows")]
public sealed class StartupService
{
    internal const string TaskCommand = "--update-startup-task";
    private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "IdleGuard";
    public static string CommandFor(string executable) => $"\"{executable}\" --background";
    private static string Executable => Environment.ProcessPath ?? throw new InvalidOperationException("Executable path is unavailable.");
    private static string UserSid
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User!.Value;
        }
    }

    public bool CheckStartup(bool administrator, bool migrate, out string? migrationError)
    {
        migrationError = null;
        var runEntry = ReadRunEntry();
        var task = runEntry is null ? RunTaskCommand("status") : null;
        var needsMigration = runEntry is not null
            ? administrator || !string.Equals(runEntry, CommandFor(Executable), StringComparison.OrdinalIgnoreCase)
            : task == "enabled-other-path";
        if (migrate && needsMigration)
        {
            try { SetEnabled(true, administrator); }
            catch (Exception ex) { migrationError = ex.Message; }
        }
        return runEntry is not null || task is "enabled" or "enabled-other-path";
    }

    public void SetEnabled(bool enabled, bool administrator)
    {
        var previousRunEntry = ReadRunEntry();
        if (enabled && administrator)
        {
            // Keep the existing startup entry until the replacement is registered.
            var hadTask = RunTaskCommand("status") != "missing";
            UpdateTask("register");
            try { WriteRunEntry(null); }
            catch
            {
                if (!hadTask) UpdateTask("delete");
                throw;
            }
            return;
        }

        var runEntry = enabled ? CommandFor(Executable) : null;
        WriteRunEntry(runEntry);
        try
        {
            if (RunTaskCommand("status") != "missing") UpdateTask("delete");
        }
        catch
        {
            WriteRunEntry(previousRunEntry);
            throw;
        }
    }

    private static string? ReadRunEntry()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        return key?.GetValue(ValueName) as string;
    }

    private static void WriteRunEntry(string? command)
    {
        if (command is null)
        {
            using var existing = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
            existing?.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath, writable: true);
        key.SetValue(ValueName, command, RegistryValueKind.String);
    }

    private static void UpdateTask(string operation)
    {
        if (AdministratorService.IsAdministrator)
        {
            RunTaskCommand(operation);
            return;
        }

        using var process = StartElevatedTaskUpdate(operation);
        process.WaitForExit();
        if (process.ExitCode != 0) throw new IOException($"Task Scheduler (0x{process.ExitCode:X8}).");
    }

    private static Process StartElevatedTaskUpdate(string operation) => Process.Start(new ProcessStartInfo(Executable)
    {
        UseShellExecute = true,
        Verb = "runas",
        Arguments = $"{TaskCommand} {operation} {UserSid}"
    }) ?? throw new InvalidOperationException("Could not start the Task Scheduler update.");

    internal static int RunElevatedTaskUpdate(string[] arguments)
    {
        if (arguments.Length != 4 || arguments[2] is not ("register" or "delete")) return unchecked((int)0x80070057);
        if (!AdministratorService.IsAdministrator || arguments[3] != UserSid) return unchecked((int)0x80070005);
        try { RunTaskCommand(arguments[2]); return 0; }
        catch (Exception ex) { return ex.HResult; }
    }

    private static string RunTaskCommand(string operation)
    {
        // Use Windows PowerShell's Task Scheduler COM interop so the trimmed app does not need built-in COM support.
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0");
        var start = new ProcessStartInfo(Path.Combine(powershell, "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Arguments = "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(TaskScript))
        };
        start.Environment["PSModulePath"] = Path.Combine(powershell, "Modules");
        start.Environment["IDLEGUARD_STARTUP_OPERATION"] = operation;
        start.Environment["IDLEGUARD_STARTUP_SID"] = UserSid;
        start.Environment["IDLEGUARD_STARTUP_EXE"] = Executable;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not connect to Task Scheduler.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            var detail = error.GetAwaiter().GetResult().Trim();
            throw new IOException(string.IsNullOrEmpty(detail) ? $"Task Scheduler (0x{process.ExitCode:X8})." : detail, process.ExitCode);
        }
        return output.GetAwaiter().GetResult().Trim();
    }

    private const string TaskScript = "try {\n" + TaskOperations + "\n} catch {\n"
        + "$cause = $_.Exception.GetBaseException()\n[Console]::Error.WriteLine($cause.Message)\n[Environment]::Exit($cause.HResult)\n}";

    private const string TaskOperations = """
        $ErrorActionPreference = 'Stop'
        $sid = $env:IDLEGUARD_STARTUP_SID
        $operation = $env:IDLEGUARD_STARTUP_OPERATION
        $name = 'IdleGuard.Logon.' + $sid
        $schedule = New-Object -ComObject 'Schedule.Service'
        $schedule.Connect()
        $folder = $schedule.GetFolder('\')
        if ($operation -eq 'register') {
            $definition = $schedule.NewTask(0)
            $definition.RegistrationInfo.Description = 'Launch IdleGuard in the notification area at sign-in.'
            $definition.Principal.UserId = $sid
            $definition.Principal.LogonType = 3 # TASK_LOGON_INTERACTIVE_TOKEN
            $definition.Principal.RunLevel = 1 # TASK_RUNLEVEL_HIGHEST
            $trigger = $definition.Triggers.Create(9) # TASK_TRIGGER_LOGON
            $trigger.UserId = $sid
            $action = $definition.Actions.Create(0) # TASK_ACTION_EXEC
            $action.Path = $env:IDLEGUARD_STARTUP_EXE
            $action.Arguments = '--background'
            $definition.Settings.ExecutionTimeLimit = 'PT0S'
            $definition.Settings.DisallowStartIfOnBatteries = $false
            $definition.Settings.StopIfGoingOnBatteries = $false
            $null = $folder.RegisterTaskDefinition($name, $definition, 6, $sid, $null, 3, $null) # TASK_CREATE_OR_UPDATE
            exit
        }
        try { $task = $folder.GetTask($name) }
        catch {
            if ($_.Exception.GetBaseException().HResult -ne -2147024894) { throw }
            'missing'
            exit
        }
        if ($operation -eq 'delete') { $folder.DeleteTask($name, 0) }
        elseif (-not $task.Enabled) { 'disabled' }
        elseif ($task.Definition.Actions.Item(1).Path -eq $env:IDLEGUARD_STARTUP_EXE) { 'enabled' }
        else { 'enabled-other-path' }
        """;
}
