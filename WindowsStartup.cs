using System.IO;
using System.Security.Principal;
using static NitroMini.UiLanguage;

namespace NitroMini;

internal static class WindowsStartup
{
    private const string Name = "Nitro Mini";
    private const int LogonTrigger = 9, Execute = 0, InteractiveToken = 3, Highest = 1;
    private const int Create = 2, Update = 4, NoPrincipalAce = 16;
    private static readonly string User = CurrentUser();
    private static string Source => $"NitroMini/Logon/{User}";

    private static string CurrentUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User!.Value;
    }

    private static dynamic Connect()
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        service.Connect();
        return service;
    }

    private static dynamic? Find(dynamic folder)
    {
        try
        {
            dynamic task = folder.GetTask(Name);
            if (task.Definition.RegistrationInfo.Source != Source)
                throw new InvalidOperationException(T("Имя задания Nitro Mini уже занято.",
                    "The Nitro Mini task name is already in use."));
            return task;
        }
        catch (Exception ex) when (ex.HResult == unchecked((int)0x80070002)) { return null; }
    }

    public static bool IsEnabled()
    {
        dynamic? task = Find(Connect().GetFolder(@"\"));
        return task is not null && (bool)task.Enabled;
    }

    public static void SetEnabled(bool enabled)
    {
        dynamic service = Connect();
        dynamic folder = service.GetFolder(@"\");
        dynamic? existing = Find(folder);
        if (!enabled)
        {
            if (existing is not null) folder.DeleteTask(Name, 0);
            return;
        }

        string path = Environment.ProcessPath ?? throw new InvalidOperationException();
        dynamic definition = BuildTask(service, path);
        folder.RegisterTaskDefinition(Name, definition, (existing is null ? Create : Update) | NoPrincipalAce,
            User, null, InteractiveToken, "D:P(A;;FA;;;SY)(A;;FA;;;BA)");
    }

    private static dynamic BuildTask(dynamic service, string path)
    {
        dynamic task = service.NewTask(0);
        task.RegistrationInfo.Source = Source;
        task.RegistrationInfo.Description = "Start Nitro Mini in the system tray at sign-in.";
        task.Principal.UserId = User;
        task.Principal.LogonType = InteractiveToken;
        task.Principal.RunLevel = Highest;
        task.Triggers.Create(LogonTrigger).UserId = User;
        task.Settings.DisallowStartIfOnBatteries = false;
        task.Settings.StopIfGoingOnBatteries = false;
        task.Settings.ExecutionTimeLimit = "PT0S";
        dynamic action = task.Actions.Create(Execute);
        action.Path = path;
        action.WorkingDirectory = Path.GetDirectoryName(path);
        action.Arguments = "--tray";
        return task;
    }
}
