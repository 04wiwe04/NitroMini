using System.ComponentModel;
using System.Windows;
using static NitroMini.UiLanguage;
using Forms = System.Windows.Forms;

namespace NitroMini;

public partial class MainWindow
{
    private Forms.NotifyIcon? tray;
    private Forms.ToolStripMenuItem? trayOpen;
    private Forms.ToolStripMenuItem? trayExit;
    private Forms.ToolStripMenuItem? trayStartup;
    private System.Drawing.Icon? trayIcon;

    private bool settingsError;

    private void UpdateTrayStatus(bool error)
    {
        settingsError = error;
        if (tray != null)
            tray.Text = error ? T("Nitro Mini — есть ошибки", "Nitro Mini — settings error") : "Nitro Mini";
    }

    private void UpdateTrayLabels()
    {
        UpdateTrayStatus(settingsError);
        if (trayOpen != null) trayOpen.Text = T("Открыть", "Open");
        if (trayExit != null) trayExit.Text = T("Выход", "Exit");
        if (trayStartup != null) trayStartup.Text = T("Запускать вместе с Windows", "Start with Windows");
    }

    private void CreateTray()
    {
        trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        trayOpen = new Forms.ToolStripMenuItem();
        trayExit = new Forms.ToolStripMenuItem();
        trayStartup = new Forms.ToolStripMenuItem();
        trayOpen.Click += (_, _) => RestoreFromTray();
        trayExit.Click += (_, _) =>
        {
            closing = true;
            timer.Stop();
            keyboardTimer.Stop();
            if (refreshing || queuedChanges != 0) Hide();
            else Close();
        };
        trayStartup.Click += (_, _) =>
        {
            try
            {
                WindowsStartup.SetEnabled(!WindowsStartup.IsEnabled());
                ReadStartupSetting();
            }
            catch (Exception ex)
            {
                ShowError(T($"Не удалось изменить автозагрузку. {ex.Message}", $"Could not change startup settings. {ex.Message}"));
            }
        };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.AddRange([trayOpen, trayStartup, trayExit]);
        menu.Opening += (_, _) => ReadStartupSetting();
        try { WindowsStartup.RefreshExecutable(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
        ReadStartupSetting();
        tray = new Forms.NotifyIcon
        {
            Icon = trayIcon ?? System.Drawing.SystemIcons.Application,
            ContextMenuStrip = menu,
            Text = "Nitro Mini",
            Visible = true
        };
        tray.DoubleClick += (_, _) => RestoreFromTray();
        UpdateTrayLabels();
    }

    private void ReadStartupSetting()
    {
        if (trayStartup == null) return;
        try
        {
            trayStartup.Checked = WindowsStartup.IsEnabled();
            trayStartup.Enabled = true;
            trayStartup.ToolTipText = "";
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            trayStartup.CheckState = Forms.CheckState.Indeterminate;
            trayStartup.Enabled = false;
            trayStartup.ToolTipText = T("Не удалось проверить автозапуск.", "Could not check the startup setting.");
        }
    }

    internal async void RestoreFromTray()
    {
        if (closing) return;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        await pendingPoll;
        PollSettings();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (tray == null || closing) return;
        e.Cancel = true;
        Hide();
    }

    protected override void OnClosed(EventArgs e)
    {
        timer.Stop();
        keyboardTimer.Stop();
        tray?.ContextMenuStrip?.Dispose();
        tray?.Dispose();
        trayIcon?.Dispose();
        base.OnClosed(e);
        Application.Current.Shutdown();
    }
}
