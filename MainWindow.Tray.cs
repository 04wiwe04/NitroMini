using System.ComponentModel;
using System.Windows;
using static NitroMini.UiLanguage;
using Forms = System.Windows.Forms;

namespace NitroMini;

public partial class MainWindow
{
    private Forms.NotifyIcon? tray;
    private readonly Forms.ToolStripMenuItem trayOpen = new();
    private readonly Forms.ToolStripMenuItem trayExit = new();
    private readonly Forms.ToolStripMenuItem trayStartup = new();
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
        trayOpen.Text = T("Открыть", "Open");
        trayExit.Text = T("Выход", "Exit");
        trayStartup.Text = T("Запускать вместе с Windows", "Start with Windows");
    }

    private void CreateTray()
    {
        trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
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
            trayStartup.ToolTipText = ex.Message;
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
