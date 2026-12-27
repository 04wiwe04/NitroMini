using System.Windows;
using System.Security.Principal;

namespace NitroMini;

public partial class App : Application
{
    private Mutex? instance;
    private EventWaitHandle? showWindow;
    private RegisteredWaitHandle? listener;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        using var identity = WindowsIdentity.GetCurrent();
        string id = identity.User!.Value;
        instance = new Mutex(true, $@"Local\NitroMini.Instance.{id}", out bool first);
        showWindow = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\NitroMini.Show.{id}");
        bool background = e.Args is ["--tray"];
        if (!first)
        {
            if (!background) showWindow.Set();
            Shutdown();
            return;
        }
        try
        {
            if (!Hardware.CheckConfiguration())
            {
                if (!background) MessageBox.Show(UiLanguage.T(
                    "Требуется Acer Nitro AN16-41 с Ryzen 7 7840HS и RTX 4070 Laptop.",
                    "Requires an Acer Nitro AN16-41 with Ryzen 7 7840HS and RTX 4070 Laptop."), "Nitro Mini");
                Shutdown();
                return;
            }
        }
        catch (Exception error) when (error is System.Management.ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            if (!background) MessageBox.Show(error.Message, "Nitro Mini");
            Shutdown();
            return;
        }
        var window = new MainWindow();
        MainWindow = window;
        if (!background) window.Show();
        listener = ThreadPool.RegisterWaitForSingleObject(showWindow,
            (_, _) => Dispatcher.BeginInvoke(window.RestoreFromTray), null, Timeout.Infinite, false);
        await window.InitializeAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        listener?.Unregister(null);
        showWindow?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
