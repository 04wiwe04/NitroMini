using System.IO;
using System.Security.AccessControl;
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
        if (!IsProtected(path))
            throw new InvalidOperationException(T(
                @"Скопируйте NitroMini.exe в папку Program Files\Nitro Mini с правами администратора. Запустите копию оттуда и включите автозапуск.",
                @"Copy NitroMini.exe to Program Files\Nitro Mini as an administrator. Run that copy and enable startup."));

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

    // An elevated logon task must never point to a replaceable portable executable.
    private static bool IsProtected(string path)
    {
        var root = new DirectoryInfo(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        var file = new FileInfo(path);
        if (!file.Exists || path.Contains('%') ||
            !file.FullName.StartsWith(root.FullName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            !IsProtectedItem(file, file.GetAccessControl())) return false;

        for (var dir = file.Directory; dir != null; dir = dir.Parent)
        {
            if (!IsProtectedItem(dir, dir.GetAccessControl())) return false;
            if (dir.FullName.Equals(root.FullName, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static bool IsProtectedItem(FileSystemInfo item, FileSystemSecurity acl)
    {
        static bool Trusted(IdentityReference? id) => id?.Value is
            "S-1-5-18" or "S-1-5-32-544" or // SYSTEM and Administrators
            "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464"; // TrustedInstaller

        if (new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(), 0).DiscretionaryAcl == null) return false;
        if (item.Attributes.HasFlag(FileAttributes.ReparsePoint) || !Trusted(acl.GetOwner(typeof(SecurityIdentifier))))
            return false;
        const FileSystemRights modify = FileSystemRights.Write | FileSystemRights.Delete |
            FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (rule.AccessControlType == AccessControlType.Allow &&
                !rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly) &&
                (rule.FileSystemRights & modify) != 0 && !Trusted(rule.IdentityReference))
                return false;
        return true;
    }
}
