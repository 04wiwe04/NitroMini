using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using static NitroMini.UiLanguage;

namespace NitroMini;

public partial class MainWindow : Window
{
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
    private sealed record LimitField(CheckBox Check, Func<SettingsProfile, int?> Read,
        Func<SettingsProfile, int?, SettingsProfile> Write);

    private readonly Dictionary<TextBox, LimitField> limitFields;

    public MainWindow()
    {
        InitializeComponent();
        limitFields = new()
        {
            [Temperature] = new(ChangeTemperature, p => p.Temperature, (p, v) => p with { Temperature = v }),
            [CpuClock] = new(ChangeCpuClock, p => p.CpuClock, (p, v) => p with { CpuClock = v }),
            [CpuPower] = new(ChangeCpuPower, p => p.CpuPower ?? p.Spl ?? p.Fpl,
                (p, v) => p with { CpuPower = v, Spl = null, Fpl = null }),
            [GpuPower] = new(ChangeGpuPower, p => p.GpuPower, (p, v) => p with { GpuPower = v }),
            [Gpu] = new(ChangeGpu, p => p.Gpu, (p, v) => p with { Gpu = v }),
            [Offset] = new(ChangeOffset, p => p.Offset, (p, v) => p with { Offset = v }),
            [GpuTemperature] = new(ChangeGpuTemperature, p => p.GpuTemperature, (p, v) => p with { GpuTemperature = v })
        };
        foreach (var (input, field) in limitFields)
        {
            var check = field.Check;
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
        ApplyLanguage();
        timer.Tick += (_, _) => PollSettings();
    }

    private void PollSettings()
    {
        if (closing || refreshing || queuedChanges != 0 || !Settings.IsEnabled) return;
        if (IsVisible || saved.Profile?.ActiveOverrides() is { IsEmpty: false })
            pendingPoll = Refresh(maintain: true);
    }

    internal async Task InitializeAsync()
    {
        loaded = true;
        CreateTray();
        await Refresh();
        if (closing) return;
        await RecordBoot();
        if (closing) return;
        SeedInputs(saved.Profile);
        Settings.IsEnabled = true;
        timer.Start();
        if (saved.Profile?.ActiveOverrides() is { IsEmpty: false }) pendingPoll = Refresh(maintain: true);
    }

    private void SelectLanguage(object sender, RoutedEventArgs e)
    {
        bool english = sender == EnglishFlag;
        if (English == english) return;
        English = english;
        ApplyLanguage();
    }

    private void ApplyLanguage()
    {
        Language = XmlLanguage.GetLanguage(Culture.IetfLanguageTag);
        EnglishFlag.Tag = English ? "Selected" : null;
        RussianFlag.Tag = English ? null : "Selected";
        ApuCurrent.Text = GpuCurrent.Text = T("Сейчас", "Current");
        ApuTarget.Text = GpuTarget.Text = T("Задать", "Target");
        ChangeTemperature.Content = ChangeGpuTemperature.Content = T("Лимит температуры", "Temperature limit");
        ChangeCpuPower.Content = ChangeGpuPower.Content = T("Лимит мощности", "Power limit");
        ChangeCpuClock.Content = ChangeGpu.Content = T("Лимит частоты", "Clock limit");
        ChangeOffset.Content = T("Смещение частоты", "Core clock offset");
        CpuPowerUnit.Text = GpuPowerUnit.Text = T("Вт", "W");
        CpuClockUnit.Text = OffsetUnit.Text = GpuUnit.Text = T("МГц", "MHz");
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
        foreach (var (input, field) in limitFields)
        {
            input.ToolTip = T("При включённой галочке новое значение применяется по Enter или при выходе из поля.",
                "When checked, a new value takes effect on Enter or when you leave the field.");
            string unit = input == Temperature || input == GpuTemperature ? "°C" : input == CpuPower || input == GpuPower ? CpuPowerUnit.Text : GpuUnit.Text;
            AutomationProperties.SetName(input, $"{field.Check.Content}, {unit}");
        }
        AutomationProperties.SetName(Battery, T("Ограничение зарядки", "Battery charge limit"));
        AutomationProperties.SetName(Fan, T("Профиль вентиляторов", "Fan profile"));
        AutomationProperties.SetName(Brightness, BrightnessLabel.Text);
        UpdateTrayLabels();
        UpdateReadings();
    }

    private int? DisplayedGpuLimit => live.Gpu == 0 ? live.GpuMaximum : live.Gpu;

    private void UpdateReadings()
    {
        if (!hardwareRead) return;
        Gpu.ToolTip = live.ClockAvailable
            ? T($"{Nvidia.MinClock}–{live.GpuMaximum} МГц. Снимите галочку, чтобы убрать лимит.",
                $"{Nvidia.MinClock}–{live.GpuMaximum} MHz. Uncheck to remove the limit.")
            : T("Лимит частоты недоступен", "Frequency limit unavailable");

        foreach (var (input, field) in limitFields)
            input.IsEnabled = field.Check.IsEnabled = CurrentLimit(field).HasValue;
        Battery.IsEnabled = !batteryChanging && live.Battery.HasValue;
        bool balanced = live.FanAvailable(1), turbo = live.FanAvailable(5);
        Balanced.IsEnabled = balanced;
        Turbo.IsEnabled = turbo;
        Fan.IsEnabled = balanced || turbo;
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
        CpuClockNow.Text = live.Clock?.MHz == 0 ? T("Без лимита", "Unlimited") : Current(live.Clock?.MHz, CpuClockUnit.Text);
        CpuClock.ToolTip = T("400–5100 МГц. Только от сети, в текущей схеме питания.",
            "400–5100 MHz. AC power only, in the active power plan.");
        if (saved.Profile?.CpuClock != null && saved.Original?.Clock?.Scheme != live.Clock?.Scheme)
            CpuClock.ToolTip = ChangeCpuClock.ToolTip = T("Лимит приостановлен. Вернитесь к исходной схеме питания.",
                "Limit paused. Switch back to the original power plan.");
        else ChangeCpuClock.ToolTip = CpuClock.ToolTip;
        var apu = live.Apu;
        CpuPowerNow.Text = apu.CanRestorePower && (apu.Spl != apu.Fpl || apu.Spl != apu.Stapm)
            ? T("Разные", "Mixed") : Current(apu.Spl, CpuPowerUnit.Text);
        CpuPower.ToolTip = CpuPowerNow.ToolTip = $"STAPM: {Current(apu.Stapm, CpuPowerUnit.Text)} · SPL: {Current(apu.Spl, CpuPowerUnit.Text)} · FPL: {Current(apu.Fpl, CpuPowerUnit.Text)}";
        if (saved.Profile is { CpuPower: null } legacy && (legacy.Spl != null || legacy.Fpl != null))
            CpuPower.ToolTip += T("\nСтарые лимиты сохранены. Enter объединит все три.",
                "\nLegacy limits retained. Press Enter to combine all three.");
        var power = live.Power;
        GpuPowerNow.Text = Current((power.Milliwatts ?? power.Ceiling) / 1000f, GpuPowerUnit.Text);
        GpuPower.ToolTip = ChangeGpuPower.ToolTip = GpuPowerNow.ToolTip = power.Milliwatts.HasValue
            ? $"{power.Minimum}–{power.Maximum} {GpuPowerUnit.Text}"
            : T("Драйвер не сообщает ручной лимит. Показан доступный потолок мощности.",
                "The driver does not report a manual limit. Showing the available power ceiling.");
        ToolTipService.SetShowOnDisabled(GpuPower, true);
        ToolTipService.SetShowOnDisabled(ChangeGpuPower, true);
        GpuNow.Text = Current(DisplayedGpuLimit, T("МГц", "MHz"));
        GpuNow.ToolTip = live.Gpu == 0 && live.GpuMaximum.HasValue
            ? T("Максимальная частота по данным драйвера. Ручной лимит снят.",
                "Maximum clock reported by the driver. No manual limit is applied.")
            : null;
        OffsetNow.Text = Current(live.Offset?.Value, T("МГц", "MHz"));
        Offset.ToolTip = live.Offset is { } range ? $"{range.Minimum}…{range.Maximum} {OffsetUnit.Text}" :
            T("Смещение недоступно", "Offset unavailable");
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
        return $"{value.Value.ToString("0.#", Culture)} {unit}";
    }

    private static string CurrentLabel(string value) => T($"Сейчас: {value}", $"Current: {value}");

    private static string Hex(int rgb) => $"#{(byte)rgb:X2}{(byte)(rgb >> 8):X2}{(byte)(rgb >> 16):X2}";

    private async Task RecordBoot()
    {
        try
        {
            long? bootId = await Task.Run(AppSettings.ReadBootId);
            if (closing || !bootId.HasValue || bootId == saved.BootId) return;
            var original = saved.Original ?? RestorePoints.Empty;
            if (saved.BootId.HasValue && saved.Profile is { } profile)
            {
                // Firmware power overrides are volatile. This read precedes restoring the saved profile.
                var previous = original.Apu;
                if (profile.Temperature.HasValue) previous = previous with { Temperature = live.Apu.Temperature };
                if (profile.CpuPower.HasValue || profile.Spl.HasValue) previous = previous with { Spl = live.Apu.Spl };
                if (profile.CpuPower.HasValue || profile.Fpl.HasValue) previous = previous with { Fpl = live.Apu.Fpl };
                if (profile.CpuPower.HasValue) previous = previous with { Stapm = live.Apu.Stapm };
                if (profile.GpuPower.HasValue) original = original with { GpuMilliwatts = live.Power.Milliwatts };
                original = original with { Apu = previous };
                if (profile.Offset.HasValue && live.Offset is { } offset) original = original with { Offset = offset.Value };
            }
            SaveSettings(saved with { BootId = bootId, Original = original });
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.Message); }
    }

    private async Task<bool> Refresh(bool maintain = false, SettingsProfile? manual = null,
        RestorePoints? restore = null)
    {
        if (refreshing || closing) return false;
        refreshing = true;
        bool interactive = restore != null || manual != null;
        bool onlyBackground = maintain && !IsVisible && !interactive;
        try
        {
            SettingsProfile? target = manual ?? (maintain ? saved.Profile?.ActiveOverrides() : null);
            // A driver may have been unavailable at boot. Capture its limits before the first write.
            if (maintain && target != null && saved.Original is { } original)
            {
                if (target.GpuPower.HasValue && original.GpuMilliwatts == null)
                {
                    if (live.Power.Milliwatts is int mw) original = original with { GpuMilliwatts = mw };
                    else onlyBackground = false;
                }
                if (target.CpuPower.HasValue && !original.Apu.CanRestorePower)
                {
                    if (live.Apu.CanRestorePower)
                        original = original with { Apu = live.Apu with { Temperature = original.Apu.Temperature } };
                    else onlyBackground = false;
                }
                if (original != saved.Original && !SaveSettings(saved with { Original = original })) return false;
            }
            var result = await Task.Run(() => SettingsMonitor.Run(target, manual != null, onlyBackground, saved.Original, restore));
            if (!onlyBackground) live = result.State;
            hardwareRead = true;
            UpdateTrayStatus(result.Errors.Count != 0);
            if (interactive && result.Errors.Count > 0 && !closing)
                ShowError(string.Join(Environment.NewLine, result.Errors));
            return result.Errors.Count == 0;
        }
        catch (Exception ex)
        {
            UpdateTrayStatus(true);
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

    private float? CurrentLimit(LimitField field)
    {
        if (field.Check == ChangeTemperature) return live.Apu.Temperature;
        if (field.Check == ChangeCpuClock) return live.Clock?.MHz == 0 ? ProcessorClock.Maximum : live.Clock?.MHz;
        if (field.Check == ChangeCpuPower)
            return live.Apu.CanRestorePower ? live.Apu.Spl : null;
        if (field.Check == ChangeGpuPower) return live.Power.Milliwatts / 1000f;
        if (field.Check == ChangeOffset) return live.Offset?.Value;
        if (field.Check == ChangeGpuTemperature) return live.GpuThermal?.Target;
        return live.ClockAvailable ? DisplayedGpuLimit : null;
    }

    private void SeedInputs(SettingsProfile? profile)
    {
        seeding = true;
        try
        {
            foreach (var (input, field) in limitFields)
            {
                int? value = field.Read(profile ?? SettingsProfile.Empty);
                input.Text = (value ?? CurrentLimit(field))?.ToString("0", CultureInfo.InvariantCulture) ?? "";
                field.Check.IsChecked = value.HasValue;
            }
            Battery.IsChecked = live.Battery;
            Fan.SelectedIndex = FanIndex(profile?.Fan ?? live.Fan);
            ChangeKeyboard.IsChecked = profile?.Color != null;
            Brightness.Value = profile?.Brightness ?? live.Keyboard?.Brightness ?? 100;
            if ((profile?.Color ?? live.Keyboard?.Color) is int rgb)
                SetColor(Color.FromRgb((byte)rgb, (byte)(rgb >> 8), (byte)(rgb >> 16)));
        }
        finally { seeding = false; }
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

    private void ShowError(string message) => MessageBox.Show(this, message, "Nitro Mini", MessageBoxButton.OK, MessageBoxImage.Warning);

    private void CommitLimit(TextBox input, bool toggled = false, bool reportErrors = false)
    {
        if (seeding || closing || !Settings.IsEnabled || !input.IsEnabled) return;
        var field = limitFields[input];
        var check = field.Check;
        if (!toggled && check.IsChecked != true) return;

        var (min, max) = input switch
        {
            _ when input == Temperature => (Apu.MinTemperature, Apu.MaxTemperature),
            _ when input == GpuTemperature => (live.GpuThermal!.Value.Minimum, live.GpuThermal.Value.Maximum),
            _ when input == CpuClock => (ProcessorClock.Minimum, ProcessorClock.Maximum),
            _ when input == GpuPower => (live.Power.Minimum, live.Power.Maximum),
            _ when input == Offset => (live.Offset!.Value.Minimum, live.Offset.Value.Maximum),
            _ when input == Gpu => (Nvidia.MinClock, live.GpuMaximum.GetValueOrDefault()),
            _ => (Apu.MinWatts, Apu.MaxWatts)
        };
        int? previous = field.Read(saved.Profile ?? SettingsProfile.Empty);
        int? desired = null;
        if (check.IsChecked == true)
        {
            if (int.TryParse(input.Text, out int value) && value >= min && value <= max) desired = value;
            else
            {
                if (toggled) ShowCheckedState(check, previous.HasValue);
                if (!toggled && !reportErrors) input.Text = previous?.ToString(CultureInfo.InvariantCulture) ?? "";
                else
                {
                    ShowError(T($"{check.Content} · введи целое число от {min} до {max}.",
                        $"{check.Content} · Enter a whole number from {min} to {max}."));
                    input.Focus();
                    input.SelectAll();
                }
                return;
            }
        }
        if (!toggled && desired == previous &&
            !(reportErrors && input == CpuPower && saved.Profile?.CpuPower == null)) return;
        QueueChange(profile => field.Write(profile, desired), desired.HasValue, success =>
        {
            if (!success && check.IsChecked == desired.HasValue)
                ShowCheckedState(check, field.Read(saved.Profile ?? SettingsProfile.Empty).HasValue);
        }, field);
    }

    private void Battery_Toggled(object sender, RoutedEventArgs e)
    {
        if (!loaded || seeding || closing || !Settings.IsEnabled || !Battery.IsEnabled) return;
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
        });
    }
}
