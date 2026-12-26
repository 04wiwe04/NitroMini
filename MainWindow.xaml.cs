using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using static NitroMini.UiLanguage;
using Forms = System.Windows.Forms;

namespace NitroMini;

public partial class MainWindow : Window
{
    private enum Override { None, Gpu, GpuTemperature, Keyboard, Temperature, Stapm, Spl, Fpl }
    private Color color = Color.FromRgb(102, 192, 244);
    private LiveSettings live;
    private AppSettings saved = AppSettings.Read();
    private bool hardwareRead;
    private bool refreshing;
    private Task pendingPoll = Task.CompletedTask;
    private Task pendingChanges = Task.CompletedTask;
    private int queuedChanges;
    private bool batteryChanging;
    private bool closing;
    private bool loaded;
    private bool seeding;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly DispatcherTimer keyboardTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly Dictionary<TextBox, CheckBox> limitFields;
    private Forms.NotifyIcon? tray;
    private Forms.ToolStripMenuItem? trayOpen;
    private Forms.ToolStripMenuItem? trayExit;
    private Forms.ToolStripMenuItem? trayStartup;
    private System.Drawing.Icon? trayIcon;

    public MainWindow()
    {
        InitializeComponent();
        limitFields = new()
        {
            [Temperature] = ChangeTemperature,
            [Stapm] = ChangeStapm,
            [Spl] = ChangeSpl,
            [Fpl] = ChangeFpl,
            [Gpu] = ChangeGpu,
            [GpuTemperature] = ChangeGpuTemperature
        };
        foreach (var (input, check) in limitFields)
        {
            check.Checked += Toggle;
            check.Unchecked += Toggle;
            void Toggle(object sender, RoutedEventArgs e)
            {
                if (loaded) CommitLimit(input, toggled: true);
            }

            input.LostKeyboardFocus += (_, _) => CommitLimit(input);
            input.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                CommitLimit(input, reportErrors: true);
                e.Handled = true;
            };
        }
        Brightness.ValueChanged += (_, _) =>
        {
            if (seeding || ChangeKeyboard.IsChecked != true) return;
            keyboardTimer.Stop();
            keyboardTimer.Start();
        };
        keyboardTimer.Tick += (_, _) =>
        {
            keyboardTimer.Stop();
            CommitKeyboard();
        };
        Settings.IsEnabled = false;
        Model.Text = Hardware.Model;
        UpdateLanguage();
        timer.Tick += (_, _) =>
        {
            if (!refreshing && queuedChanges == 0 && (IsVisible || saved.Profile?.ActiveOverrides() is { IsEmpty: false }))
                pendingPoll = Refresh(maintain: true);
        };
    }

    internal async void Initialize()
    {
        if (!Hardware.IsNitro)
        {
            if (IsVisible) ShowError(T("Для запуска нужен совместимый ноутбук Acer Nitro.",
                "A compatible Acer Nitro laptop is required."));
            Close();
            return;
        }

        loaded = true;
        CreateTray();
        await Refresh();
        if (closing) return;
        await RecordBoot();
        if (closing) return;
        SeedInputs(saved.Profile);
        Settings.IsEnabled = true;
        timer.Start();
        if (saved.Profile?.ActiveOverrides() is { IsEmpty: false })
            pendingPoll = Refresh(maintain: true);
    }

    private void SelectLanguage(object sender, RoutedEventArgs e)
    {
        bool english = sender == EnglishFlag;
        if (English == english) return;
        English = english;
        UpdateLanguage();
    }

    private void UpdateLanguage()
    {
        Language = XmlLanguage.GetLanguage(English ? "en-US" : "ru-RU");
        EnglishFlag.Tag = English ? "Selected" : null;
        RussianFlag.Tag = English ? null : "Selected";
        ApuCurrent.Text = GpuCurrent.Text = T("Сейчас", "Current");
        ApuTarget.Text = GpuTarget.Text = T("Задать", "Target");
        ChangeTemperature.Content = T("Предел температуры", "Temperature limit");
        ChangeSpl.Content = T("SPL · длительный лимит", "SPL · Slow power limit");
        ChangeFpl.Content = T("FPL · краткосрочный лимит", "FPL · Fast power limit");
        ChangeGpu.Content = T("Лимит частоты GPU", "GPU frequency limit");
        ChangeGpuTemperature.Content = T("Целевая температура GPU", "GPU temperature target");
        PowerUnit1.Text = PowerUnit2.Text = PowerUnit3.Text = T("Вт", "W");
        GpuUnit.Text = T("МГц", "MHz");
        BatteryTitle.Text = T("Батарея", "Battery");
        FanTitle.Text = T("Вентиляторы", "Fans");
        Battery.Content = T("Ограничить заряд до 80%", "Limit charging to 80%");
        Balanced.Content = T("Сбалансированный", "Balanced");
        Turbo.Content = T("Турбо", "Turbo");
        Fan.ToolTip = T("Штатный профиль Acer. «Турбо» доступен при питании от сети.",
            "Acer performance profile. Turbo is available on AC power.");
        ChangeKeyboard.Content = T("Подсветка клавиатуры", "Keyboard lighting");
        ColorLabel.Text = T("Цвет", "Color");
        BrightnessLabel.Text = T("Яркость", "Brightness");
        foreach (TextBox input in limitFields.Keys)
            input.ToolTip = T("При включённой галочке новое значение применяется по Enter или при выходе из поля.",
                "When checked, a new value takes effect on Enter or when you leave the field.");
        foreach (var (element, name) in new (UIElement, string)[]
        {
            (Temperature, T("Предел температуры в градусах", "Temperature limit in degrees Celsius")),
            (Stapm, T("STAPM в ваттах", "STAPM in watts")),
            (Spl, T("SPL в ваттах", "SPL in watts")),
            (Fpl, T("FPL в ваттах", "FPL in watts")),
            (Gpu, T("Лимит NVIDIA в мегагерцах", "NVIDIA limit in megahertz")),
            (GpuTemperature, T("Целевая температура GPU в градусах", "GPU target temperature in degrees Celsius")),
            (Battery, T("Ограничение зарядки", "Battery charge limit")),
            (Fan, T("Профиль вентиляторов", "Fan profile")),
            (Brightness, T("Яркость", "Brightness"))
        })
            System.Windows.Automation.AutomationProperties.SetName(element, name);

        UpdateTrayLabels();
        UpdateReadings();
    }

    private void UpdateTrayLabels()
    {
        if (trayOpen != null) trayOpen.Text = T("Открыть", "Open");
        if (trayExit != null) trayExit.Text = T("Выход", "Exit");
        if (trayStartup != null) trayStartup.Text = T("Запускать вместе с Windows", "Start with Windows");
    }

    private int? DisplayedGpuLimit => live.Gpu == 0 ? live.GpuMaximum : live.Gpu;

    private void UpdateReadings()
    {
        if (!hardwareRead) return;
        Gpu.ToolTip = live.ClockAvailable
            ? T($"400–{live.GpuMaximum} МГц. Снимите галочку, чтобы убрать лимит.",
                $"400–{live.GpuMaximum} MHz. Uncheck to remove the limit.")
            : T("Лимит частоты недоступен", "Frequency limit unavailable");

        void EnableLimit(TextBox input, bool supported)
        {
            input.IsEnabled = limitFields[input].IsEnabled = supported;
        }
        EnableLimit(Temperature, live.Apu.Temperature > 0);
        EnableLimit(Stapm, live.Apu.Stapm > 0);
        EnableLimit(Spl, live.Apu.Spl > 0);
        EnableLimit(Fpl, live.Apu.Fpl > 0);
        EnableLimit(Gpu, live.ClockAvailable);
        EnableLimit(GpuTemperature, live.GpuThermal.HasValue);
        Battery.IsEnabled = !batteryChanging && live.Battery.HasValue;
        Balanced.IsEnabled = live.FanAvailable(1);
        Turbo.IsEnabled = live.FanAvailable(5);
        Fan.IsEnabled = live.FanAvailable(1) || live.FanAvailable(5);
        ChangeKeyboard.IsEnabled = KeyboardControls.IsEnabled = live.Keyboard.HasValue;
        FanState.Text = live.Fan switch
        {
            1 => CurrentLabel(T("Сбалансированный", "Balanced")),
            5 => CurrentLabel(T("Турбо", "Turbo")),
            null => T("Состояние недоступно", "Status unavailable"),
            _ => CurrentLabel(T("Другой профиль Acer", "Other Acer profile"))
        };
        BatteryState.Text = live.Battery switch
        {
            true => CurrentLabel(T("Лимит 80% включён", "80% limit enabled")),
            false => CurrentLabel(T("Полная зарядка", "Full charge")),
            null => T("Состояние недоступно", "Status unavailable")
        };
        if (!batteryChanging) ShowCheckedState(Battery, live.Battery);
        TemperatureNow.Text = Current(live.Apu.Temperature, "°C");
        StapmNow.Text = Current(live.Apu.Stapm, T("Вт", "W"));
        SplNow.Text = Current(live.Apu.Spl, T("Вт", "W"));
        FplNow.Text = Current(live.Apu.Fpl, T("Вт", "W"));
        GpuNow.Text = Current(DisplayedGpuLimit, T("МГц", "MHz"));
        GpuNow.ToolTip = live.Gpu == 0 && live.GpuMaximum.HasValue
            ? T("Максимальная частота по данным драйвера. Ручной лимит снят.",
                "Maximum clock reported by the driver. No manual limit is applied.")
            : null;
        GpuTemperatureNow.Text = Current(live.GpuThermal?.Target, "°C");
        GpuTemperature.ToolTip = live.GpuThermal is { } thermal
            ? T($"{thermal.Minimum}–{thermal.Maximum} °C. Штатная цель: {thermal.Default} °C.",
                $"{thermal.Minimum}–{thermal.Maximum} °C. Default target: {thermal.Default} °C.")
            : T("Температурная цель недоступна", "Temperature target unavailable");
        KeyboardNow.Text = live.Keyboard switch
        {
            { Color: int color, Brightness: int brightness } => T(
                $"Сейчас: {Hex(color)}, {brightness}%", $"Current: {Hex(color)}, {brightness}%"),
            { IsStatic: bool isStatic, Brightness: int brightness } => T(
                $"Сейчас: {(isStatic ? "разные цвета" : "другой режим")}, {brightness}%",
                $"Current: {(isStatic ? "mixed colors" : "another mode")}, {brightness}%"),
            _ => T("Состояние недоступно", "Status unavailable")
        };
    }

    private static string Current(float? value, string unit)
    {
        if (!value.HasValue) return T("Нет данных", "Unavailable");
        string number = value.Value.ToString("0.#", CultureInfo.GetCultureInfo(English ? "en-US" : "ru-RU"));
        return $"{number} {unit}";
    }

    private static string CurrentLabel(string value) => T($"Сейчас: {value}", $"Now: {value}");

    private static string Hex(int rgb) => $"#{(byte)rgb:X2}{(byte)(rgb >> 8):X2}{(byte)(rgb >> 16):X2}";


    private async Task RecordBoot()
    {
        try
        {
            long? bootId = await Task.Run(AppSettings.ReadBootId);
            if (!bootId.HasValue || bootId == saved.BootId) return;
            var original = saved.Original ?? RestorePoints.Empty;
            if (saved.BootId.HasValue && saved.Profile is { } profile)
            {
                // Firmware power overrides are volatile. This read precedes restoring the saved profile.
                var previous = original.Apu;
                foreach (var limit in Enum.GetValues<ApuLimit>())
                {
                    if (profile.Overrides(limit) && live.Apu.Get(limit) is float value && value > 0)
                        previous = previous.With(limit, value);
                }
                original = original with { Apu = previous };
            }
            SaveSettings(saved with { BootId = bootId, Original = original });
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
    }

    private async Task<bool> Refresh(bool maintain = false, SettingsProfile? manual = null,
        (ApuLimit Limit, float Value)? restoreApu = null, KeyboardPreset? restoreKeyboard = null)
    {
        if (refreshing || closing) return false;
        refreshing = true;
        bool interactive = manual != null || restoreApu.HasValue || restoreKeyboard != null;
        bool onlyBackground = maintain && !IsVisible && !interactive;
        try
        {
            SettingsProfile? target = manual ?? (maintain ? saved.Profile?.ActiveOverrides() : null);
            var result = await Task.Run(() => SettingsMonitor.Run(target, manual != null, restoreApu, restoreKeyboard, onlyBackground));
            if (!onlyBackground) live = result.State;
            hardwareRead = true;
            if (tray != null)
                tray.Text = result.Errors.Count == 0 ? "Nitro Mini" : T("Nitro Mini — есть ошибки", "Nitro Mini — settings error");
            if (interactive && result.Errors.Count > 0 && !closing)
                ShowError(string.Join(Environment.NewLine, result.Errors));
            return result.Errors.Count == 0;
        }
        catch (Exception ex)
        {
            if (interactive && !closing) ShowError(ex.Message);
            else System.Diagnostics.Debug.WriteLine(ex.Message);
            return false;
        }
        finally
        {
            refreshing = false;
            if (!closing && !onlyBackground) UpdateReadings();
            if (closing && queuedChanges == 0) Close();
        }
    }

    private void SeedInputs(SettingsProfile? profile)
    {
        seeding = true;
        try
        {
            void Seed(TextBox field, CheckBox box, int? savedValue, float? current)
            {
                field.Text = savedValue?.ToString(CultureInfo.InvariantCulture) ??
                    current?.ToString("0", CultureInfo.InvariantCulture) ?? "";
                box.IsChecked = savedValue.HasValue;
            }
            Seed(Temperature, ChangeTemperature, profile?.Temperature, live.Apu.Temperature);
            Seed(Stapm, ChangeStapm, profile?.Stapm, live.Apu.Stapm);
            Seed(Spl, ChangeSpl, profile?.Spl, live.Apu.Spl);
            Seed(Fpl, ChangeFpl, profile?.Fpl, live.Apu.Fpl);
            Seed(Gpu, ChangeGpu, profile?.Gpu, DisplayedGpuLimit);
            Seed(GpuTemperature, ChangeGpuTemperature, profile?.GpuTemperature, live.GpuThermal?.Target);
            Battery.IsChecked = live.Battery;
            Fan.SelectedIndex = FanIndex(profile?.Fan ?? live.Fan);
            ChangeKeyboard.IsChecked = profile?.Color != null;
            Brightness.Value = profile?.Brightness ?? live.Keyboard?.Brightness ?? 100;
            if ((profile?.Color ?? live.Keyboard?.Color) is int rgb)
                SetColor(Color.FromRgb((byte)rgb, (byte)(rgb >> 8), (byte)(rgb >> 16)));
        }
        finally { seeding = false; }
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
                trayStartup.Checked = WindowsStartup.IsEnabled();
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
        try { trayStartup!.Checked = WindowsStartup.IsEnabled(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
    }

    internal async void RestoreFromTray()
    {
        if (closing) return;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        await pendingPoll;
        if (Settings.IsEnabled && queuedChanges == 0 && !refreshing && !closing)
            pendingPoll = Refresh(maintain: true);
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

    private bool SaveSettings(AppSettings updated)
    {
        try
        {
            updated.Save();
            saved = updated;
            return true;
        }
        catch (Exception ex)
        {
            ShowError(T($"Не удалось сохранить профиль. {ex.Message}", $"Could not save the profile. {ex.Message}"));
            return false;
        }
    }

    private sealed class DialogOwner(IntPtr handle) : System.Windows.Forms.IWin32Window
    {
        public IntPtr Handle => handle;
    }

    private void PickColor_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            Color = System.Drawing.Color.FromArgb(color.R, color.G, color.B),
            FullOpen = true
        };
        if (dialog.ShowDialog(new DialogOwner(new WindowInteropHelper(this).Handle)) != System.Windows.Forms.DialogResult.OK)
            return;
        SetColor(Color.FromRgb(dialog.Color.R, dialog.Color.G, dialog.Color.B));
        if (ChangeKeyboard.IsChecked == true) CommitKeyboard();
    }

    private void SetColor(Color selected)
    {
        color = selected;
        Swatch.Background = new SolidColorBrush(color);
    }

    private static int? ReadLimit(CheckBox check, TextBox input, string name, int min, int max)
    {
        if (check.IsChecked != true) return null;
        if (int.TryParse(input.Text, out int value) && value >= min && value <= max)
            return value;
        throw new FormatException(T($"{name} · введи целое число от {min} до {max}.",
            $"{name} · Enter a whole number from {min} to {max}."));
    }

    private void ShowError(string message) => MessageBox.Show(this, message, "Nitro Mini", MessageBoxButton.OK, MessageBoxImage.Warning);

    private void CommitLimit(TextBox input, bool toggled = false, bool reportErrors = false)
    {
        if (seeding || closing || !Settings.IsEnabled) return;
        if (!input.IsEnabled) return;
        CheckBox check = limitFields[input];
        if (!toggled && check.IsChecked != true) return;

        (Override Kind, string Name, int Min, int Max, Func<SettingsProfile, int?> Read,
            Func<SettingsProfile, int?, SettingsProfile> Write) field = input.Name switch
            {
                nameof(Temperature) => (Override.Temperature, T("Температура APU", "APU temperature"), 50, 100,
                    profile => profile.Temperature, (profile, value) => profile with { Temperature = value }),
                nameof(Stapm) => (Override.Stapm, "STAPM", 5, 80, profile => profile.Stapm, (profile, value) => profile with { Stapm = value }),
                nameof(Spl) => (Override.Spl, "SPL", 5, 80, profile => profile.Spl, (profile, value) => profile with { Spl = value }),
                nameof(Fpl) => (Override.Fpl, "FPL", 5, 80, profile => profile.Fpl, (profile, value) => profile with { Fpl = value }),
                nameof(GpuTemperature) => (Override.GpuTemperature, T("Температура GPU", "GPU temperature"),
                    live.GpuThermal?.Minimum ?? 1, live.GpuThermal?.Maximum ?? 120,
                    profile => profile.GpuTemperature, (profile, value) => profile with { GpuTemperature = value }),
                nameof(Gpu) => (Override.Gpu, "NVIDIA GPU", 400, live.GpuMaximum.GetValueOrDefault(), profile => profile.Gpu, (profile, value) => profile with { Gpu = value }),
                _ => throw new ArgumentOutOfRangeException(nameof(input))
            };
        int? previous = field.Read(saved.Profile ?? SettingsProfile.Empty);
        int? desired;
        try
        {
            desired = ReadLimit(check, input, field.Name, field.Min, field.Max);
        }
        catch (FormatException ex)
        {
            if (toggled) ShowCheckedState(check, previous.HasValue);
            if (!toggled && !reportErrors) input.Text = previous?.ToString(CultureInfo.InvariantCulture) ?? "";
            if (toggled || reportErrors)
            {
                ShowError(ex.Message);
                input.Focus();
                input.SelectAll();
            }
            return;
        }

        if (!toggled && desired == previous) return;
        QueueChange(profile => field.Write(profile, desired), desired.HasValue, success =>
        {
            if (!success && check.IsChecked == desired.HasValue)
                ShowCheckedState(check, field.Read(saved.Profile ?? SettingsProfile.Empty).HasValue);
        }, field.Kind);
    }

    private void Battery_Toggled(object sender, RoutedEventArgs e)
    {
        if (!loaded || seeding || closing || !Settings.IsEnabled) return;
        if (!Battery.IsEnabled) return;
        bool enable = Battery.IsChecked == true;
        batteryChanging = true;
        Battery.IsEnabled = false;
        QueueChange(profile => profile with { Battery = enable }, apply: true, _ =>
        {
            batteryChanging = false;
            ShowCheckedState(Battery, live.Battery);
            Battery.IsEnabled = live.Battery.HasValue;
        });
    }

    private void Fan_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!loaded || seeding || closing || !Settings.IsEnabled) return;
        int selected = Fan.SelectedIndex;
        int? fan = selected switch { 0 => 1, 1 => 5, _ => null };
        if (!fan.HasValue || !live.FanAvailable(fan.Value)) return;
        QueueChange(profile => profile with { Fan = fan }, apply: true, success =>
        {
            if (success || Fan.SelectedIndex != selected) return;
            seeding = true;
            Fan.SelectedIndex = FanIndex(saved.Profile?.Fan ?? live.Fan);
            seeding = false;
        });
    }

    private static int FanIndex(int? mode) => mode switch { 1 => 0, 5 => 1, _ => -1 };

    private void Keyboard_Toggled(object sender, RoutedEventArgs e)
    {
        if (loaded) CommitKeyboard();
    }

    private void ShowCheckedState(CheckBox check, bool? value)
    {
        bool wasSeeding = seeding;
        seeding = true;
        try { check.IsChecked = value; }
        finally { seeding = wasSeeding; }
    }

    private void CommitKeyboard()
    {
        keyboardTimer.Stop();
        if (seeding || closing || !Settings.IsEnabled || !ChangeKeyboard.IsEnabled) return;
        bool enabled = ChangeKeyboard.IsChecked == true;
        int? rgb = enabled ? color.R | color.G << 8 | color.B << 16 : null;
        int? brightness = enabled ? (int)Brightness.Value : null;
        QueueChange(profile => profile with { Color = rgb, Brightness = brightness }, enabled, success =>
        {
            if (!success && ChangeKeyboard.IsChecked == enabled)
                ShowCheckedState(ChangeKeyboard, saved.Profile?.Color != null);
        }, Override.Keyboard);
    }

    private void QueueChange(Func<SettingsProfile, SettingsProfile> edit, bool apply, Action<bool> completed,
        Override affected = Override.None)
    {
        queuedChanges++;
        pendingChanges = ProcessChange(pendingChanges, edit, apply, completed, affected);
    }

    private async Task ProcessChange(Task previous, Func<SettingsProfile, SettingsProfile> edit, bool apply,
        Action<bool> completed, Override affected)
    {
        bool success = false;
        try
        {
            await previous;
            await pendingPoll;
            if (closing) return;
            SettingsProfile before = saved.Profile ?? SettingsProfile.Empty;
            SettingsProfile profile = edit(before);
            RestorePoints original = saved.Original ?? RestorePoints.Empty;
            ApuLimit? apuLimit = affected switch
            {
                Override.Temperature => ApuLimit.Temperature,
                Override.Stapm => ApuLimit.Stapm,
                Override.Spl => ApuLimit.Spl,
                Override.Fpl => ApuLimit.Fpl,
                _ => null
            };
            string? missing = null;
            if (apply)
            {
                if (apuLimit is { } limit && !before.Overrides(limit))
                {
                    float? value = await Task.Run(() =>
                    {
                        using var apu = new Apu();
                        return apu.ReadLimits().Get(limit);
                    });
                    if (value is not > 0)
                        throw new InvalidOperationException(T("Не удалось прочитать исходный лимит APU.",
                            "Could not read the original APU limit."));
                    original = original with { Apu = original.Apu.With(limit, value) };
                    if (!SaveSettings(saved with { Original = original })) return;
                }
                if (affected == Override.Keyboard && !before.Color.HasValue)
                {
                    KeyboardPreset baseline = await Task.Run(() =>
                    {
                        using var acer = new AcerWmi();
                        return acer.ReadKeyboardPreset();
                    });
                    original = original with { Keyboard = baseline };
                    if (!SaveSettings(saved with { Original = original })) return;
                }
                if (!await Refresh(manual: edit(SettingsProfile.Empty))) return;
            }
            else if (affected == Override.Gpu)
            {
                if (!await Refresh(manual: SettingsProfile.Empty with { Gpu = 0 })) return;
            }
            else if (affected == Override.GpuTemperature)
            {
                if (!await Refresh(manual: SettingsProfile.Empty with { GpuTemperature = 0 })) return;
            }
            else if (apuLimit is { } limit && before.Overrides(limit))
            {
                if (original.Apu.Get(limit) is float value)
                {
                    if (!await Refresh(restoreApu: (limit, value))) return;
                    original = original with { Apu = original.Apu.With(limit, null) };
                }
                else missing = T("Старая версия не сохранила исходный лимит APU. Перезагрузи ноутбук, чтобы прошивка вернула штатный лимит.",
                    "The previous version did not record the original APU limit. Restart the laptop to restore the firmware limit.");
            }
            else if (affected == Override.Keyboard && before.Color.HasValue)
            {
                if (original.Keyboard is { IsValid: true } baseline)
                {
                    if (!await Refresh(restoreKeyboard: baseline)) return;
                    original = original with { Keyboard = null };
                }
                else missing = T("Старая версия не сохранила прежнюю подсветку. После снятия галочки её можно задать заново.",
                    "The previous version did not record the original lighting. You can set it again after clearing the checkbox.");
            }
            success = SaveSettings(saved with { Profile = profile.IsEmpty ? null : profile, Original = original });
            if (success && missing != null && !closing) ShowError(missing);
        }
        catch (Exception ex)
        {
            if (!closing) ShowError(ex.Message);
        }
        finally
        {
            completed(success);
            queuedChanges--;
            if (closing && queuedChanges == 0 && !refreshing) Close();
        }
    }
}
