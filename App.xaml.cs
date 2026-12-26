using System.Windows;
using System.Security.Principal;

namespace NitroMini;

public partial class App : Application
{
    private Mutex? instance;
    private EventWaitHandle? showWindow;
    private RegisteredWaitHandle? listener;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        using var identity = WindowsIdentity.GetCurrent();
        string id = identity.User!.Value;
        instance = new Mutex(true, $@"Local\NitroMini.Instance.{id}", out bool first);
        showWindow = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\NitroMini.Show.{id}");
        bool background = e.Args.Contains("--tray");
        if (!first)
        {
            if (!background) showWindow.Set();
            Shutdown();
            return;
        }
        UiLanguage.English = e.Args.Contains("--en");
        var window = new MainWindow();
        MainWindow = window;
        if (!background) window.Show();
        listener = ThreadPool.RegisterWaitForSingleObject(showWindow,
            (_, _) => Dispatcher.BeginInvoke(window.RestoreFromTray), null, Timeout.Infinite, false);
        window.Initialize();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        listener?.Unregister(null);
        showWindow?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
