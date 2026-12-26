using System.IO;
using Microsoft.Win32;
using static NitroMini.UiLanguage;

namespace NitroMini;

internal static class WindowsStartup
{
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string SettingsKey = @"Software\NitroMini";
    internal const string EntryName = "NitroMini";
    internal const string ExecutableValue = "StartupExe";

    // Keep the path in a separate value to fit Windows' Run command length limit.
    // Request ordinary UAC elevation instead of trusting a user-writable EXE with a permanent elevated task.
    internal static string Command =>
        $"\"{Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe")}\" " +
        "-NoP -NonI -W Hidden -C \"Start-Process (Get-ItemPropertyValue HKCU:\\Software\\NitroMini StartupExe) " +
        "-ArgumentList '--tray' -Verb RunAs\"";

    public static bool IsEnabled()
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        return IsOurEntry(run?.GetValue(EntryName));
    }

    public static void SetEnabled(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        object? current = run.GetValue(EntryName);
        if (enabled)
        {
            if (current != null && !IsOurEntry(current))
                throw new InvalidOperationException(T("Имя NitroMini уже используется в автозагрузке.",
                    "The NitroMini startup entry name is already in use."));
            UpdateExecutable();
            run.SetValue(EntryName, Command, RegistryValueKind.String);
        }
        else if (IsOurEntry(current))
        {
            run.DeleteValue(EntryName, throwOnMissingValue: false);
            using var settings = Registry.CurrentUser.OpenSubKey(SettingsKey, writable: true);
            settings?.DeleteValue(ExecutableValue, throwOnMissingValue: false);
        }
    }

    public static void RefreshExecutable()
    {
        if (IsEnabled()) UpdateExecutable();
    }

    private static void UpdateExecutable()
    {
        string path = Environment.ProcessPath ?? throw new InvalidOperationException("Nitro Mini executable path unavailable.");
        using var settings = Registry.CurrentUser.CreateSubKey(SettingsKey);
        if (!string.Equals(settings.GetValue(ExecutableValue) as string, path, StringComparison.OrdinalIgnoreCase))
            settings.SetValue(ExecutableValue, path, RegistryValueKind.String);
    }

    private static bool IsOurEntry(object? value) =>
        string.Equals(value as string, Command, StringComparison.OrdinalIgnoreCase);
}
