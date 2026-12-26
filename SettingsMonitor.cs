using System.Diagnostics;
using System.Management;
using System.Text.Json;
using Microsoft.Win32;
using static NitroMini.UiLanguage;

namespace NitroMini;

internal sealed record SettingsProfile(int? Temperature, int? Stapm, int? Spl, int? Fpl, int? Gpu,
    int? Fan, bool? Battery, int? Color, int? Brightness, int? GpuTemperature = null)
{
    public static SettingsProfile Empty { get; } = new(null, null, null, null, null, null, null, null, null);

    public bool IsEmpty => Temperature == null && Stapm == null && Spl == null && Fpl == null &&
        Gpu == null && Fan == null && Battery == null && Color == null && GpuTemperature == null;

    public bool HasApuLimits => Temperature.HasValue || Stapm.HasValue || Spl.HasValue || Fpl.HasValue;
    public SettingsProfile ActiveOverrides() => Battery == false ? this with { Battery = null } : this;

    public SettingsProfile Validated() => new(
        Temperature is >= 50 and <= 100 ? Temperature : null,
        Wattage(Stapm), Wattage(Spl), Wattage(Fpl),
        Gpu is 0 or >= 400 and <= 4000 ? Gpu : null,
        Fan is 1 or 5 ? Fan : null,
        Battery,
        Color is >= 0 and <= 0xFFFFFF && Brightness is >= 0 and <= 100 ? Color : null,
        Brightness is >= 0 and <= 100 ? Brightness : null,
        GpuTemperature is > 0 and <= 120 ? GpuTemperature : null);

    private static int? Wattage(int? value) => value is >= 5 and <= 80 ? value : null;

    public bool Overrides(ApuLimit limit) => limit switch
    {
        ApuLimit.Temperature => Temperature.HasValue,
        ApuLimit.Stapm => Stapm.HasValue,
        ApuLimit.Spl => Spl.HasValue,
        _ => Fpl.HasValue
    };
}

internal sealed record RestorePoints(ApuState Apu, KeyboardPreset? Keyboard)
{
    public static RestorePoints Empty { get; } = new(default, null);
}

internal sealed record AppSettings(SettingsProfile? Profile, RestorePoints? Original = null, long? BootId = null)
{
    public static AppSettings Read()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\NitroMini");
            if (key?.GetValue("Settings") is string data &&
                JsonSerializer.Deserialize<AppSettings>(data) is { } settings)
            {
                var legacy = settings.Original == null && key.GetValue("RecordedBeforeOverride") is string snapshot
                    ? JsonSerializer.Deserialize<RestorePoints>(snapshot) : null;
                return settings with { Profile = settings.Profile?.Validated(), Original = settings.Original ?? legacy };
            }
        }
        catch (Exception ex) { Debug.WriteLine(ex.Message); }
        return new AppSettings(Profile: null);
    }

    public void Save()
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\NitroMini");
        key.SetValue("Settings", JsonSerializer.Serialize(this), RegistryValueKind.String);
    }

    public static long? ReadBootId()
    {
        using var search = new ManagementObjectSearcher("SELECT LastBootUpTime FROM Win32_OperatingSystem");
        using var rows = search.Get();
        foreach (ManagementObject row in rows)
        {
            using (row)
            {
                if (row["LastBootUpTime"] is string time)
                    return ManagementDateTimeConverter.ToDateTime(time).ToUniversalTime().Ticks;
            }
        }
        return null;
    }
}

internal readonly record struct LiveSettings(ApuState Apu, int? Gpu, int? GpuMaximum,
    int? Fan, bool? Battery, KeyboardState? Keyboard, GpuThermalState? GpuThermal, FanProfiles Profiles = FanProfiles.None)
{
    internal bool FanAvailable(int mode) => Fan.HasValue && mode switch
    {
        1 => Profiles.HasFlag(FanProfiles.Balanced),
        5 => Profiles.HasFlag(FanProfiles.Turbo),
        _ => false
    };

    internal bool ClockAvailable => Gpu.HasValue && GpuMaximum is >= 400;
    internal SettingsProfile Supported(SettingsProfile p) => p with
    {
        Temperature = Apu.Temperature > 0 ? p.Temperature : null,
        Stapm = Apu.Stapm > 0 ? p.Stapm : null,
        Spl = Apu.Spl > 0 ? p.Spl : null,
        Fpl = Apu.Fpl > 0 ? p.Fpl : null,
        Gpu = ClockAvailable && (p.Gpu == 0 || p.Gpu >= 400 && p.Gpu <= GpuMaximum) ? p.Gpu : null,
        GpuTemperature = GpuThermal is { } t && (p.GpuTemperature == 0 ||
            p.GpuTemperature >= t.Minimum && p.GpuTemperature <= t.Maximum) ? p.GpuTemperature : null,
        Fan = p.Fan is int mode && FanAvailable(mode) ? mode : null,
        Battery = Battery.HasValue ? p.Battery : null,
        Color = Keyboard.HasValue ? p.Color : null,
        Brightness = Keyboard.HasValue ? p.Brightness : null
    };
}

internal sealed record MonitorResult(LiveSettings State, List<string> Errors);

internal static class SettingsMonitor
{
    public static MonitorResult Run(SettingsProfile? target = null, bool force = false,
        (ApuLimit Limit, float Value)? restoreApu = null, KeyboardPreset? restoreKeyboard = null, bool onlyActive = false)
    {
        using var acer = new AcerWmi();
        string? apuError = null;
        string? nvidiaError = null;
        using var apu = !onlyActive || target?.HasApuLimits == true ? Open(() => new Apu(), out apuError) : null;
        using var nvidia = !onlyActive || target?.Gpu != null || target?.GpuTemperature != null
            ? Open(() => new Nvidia(), out nvidiaError) : null;
        LiveSettings Read() => new(
            apu == null ? default : ReadValue(apu.ReadLimits).GetValueOrDefault(),
            nvidia != null && (!onlyActive || target?.Gpu != null) ? ReadValue(nvidia.ReadLimit) : null,
            nvidia?.Maximum,
            !onlyActive || target?.Fan != null ? ReadValue(acer.ReadFanProfile) : null,
            !onlyActive || target?.Battery != null ? ReadValue(acer.ReadBatteryLimit) : null,
            !onlyActive || target?.Color != null ? ReadValue(acer.ReadKeyboard) : null,
            nvidia != null && (!onlyActive || target?.GpuTemperature != null) ? ReadValue(nvidia.ReadThermalTarget) : null,
            !onlyActive || target?.Fan != null ? ReadValue(acer.ReadProfiles) ?? FanProfiles.None : FanProfiles.None);

        var current = Read();
        List<string> errors = [];
        bool wrote = false;
        void Set(string name, Action apply)
        {
            try { apply(); wrote = true; }
            catch (Exception ex) { errors.Add($"{name} · {ex.Message}"); }
        }

        string unavailable = T("Функция недоступна на этом устройстве.", "This feature is unavailable on this device.");
        if (target != null)
        {
            var supported = current.Supported(target);
            if (force && supported != target) return new(current, [unavailable]);
            target = supported;
        }
        if (restoreApu is { } originalApu)
        {
            if (apu == null || current.Apu.Get(originalApu.Limit) is not > 0) errors.Add(apuError ?? unavailable);
            else Set("APU", () => apu.Restore(originalApu.Limit, originalApu.Value));
        }
        if (restoreKeyboard != null && !current.Keyboard.HasValue) errors.Add(unavailable);
        else if (restoreKeyboard != null)
            Set(T("Подсветка", "Keyboard lighting"), () => acer.RestoreKeyboard(restoreKeyboard));
        if (target == null) return new MonitorResult(wrote ? Read() : current, errors);

        // Acer fan profiles can reset the APU limits. Recheck them after changing the profile.
        if (target.Fan is int fan && (force || current.Fan != fan))
        {
            Set(T("Вентиляторы", "Fans"), () => acer.SetFanProfile(fan == 5));
            if (wrote && apu != null)
                current = current with { Apu = ReadValue(apu.ReadLimits).GetValueOrDefault() };
        }
        if (target.Battery is bool battery && (force || current.Battery != battery))
            Set(T("Батарея", "Battery"), () => acer.SetBatteryLimit(battery));
        if (target.Color is int color && target.Brightness is int brightness &&
            current.Keyboard is { } observed &&
            (force || !observed.IsStatic || observed.Color != color || observed.Brightness != brightness))
            Set(T("Подсветка", "Keyboard lighting"),
                () => acer.SetKeyboard((byte)color, (byte)(color >> 8), (byte)(color >> 16), brightness));

        (ApuLimit Limit, string Name, int? Target, float? Actual)[] limits =
        [
            (ApuLimit.Temperature, T("Температура APU", "APU temperature"), target.Temperature, current.Apu.Temperature),
            (ApuLimit.Stapm, "STAPM", target.Stapm, current.Apu.Stapm),
            (ApuLimit.Spl, "SPL", target.Spl, current.Apu.Spl),
            (ApuLimit.Fpl, "FPL", target.Fpl, current.Apu.Fpl)
        ];
        foreach (var limit in limits)
        {
            if (limit.Target is not int value || !NeedsWrite(value, limit.Actual, 0.1f, force)) continue;
            if (apu == null) errors.Add($"{limit.Name} · {apuError}");
            else Set(limit.Name, () => apu.Set(limit.Limit, value));
        }
        if (target.Gpu is int gpu && NeedsWrite(gpu, current.Gpu, 0, force))
        {
            if (nvidia == null) errors.Add($"NVIDIA GPU · {nvidiaError}");
            else Set("NVIDIA GPU", () => nvidia.Set(gpu));
        }
        if (target.GpuTemperature is int temperature && NeedsWrite(temperature, current.GpuThermal?.Target, 0, force))
        {
            string name = T("Температура GPU", "GPU temperature");
            if (nvidia == null) errors.Add($"{name} · {nvidiaError}");
            else Set(name, () => nvidia.SetThermalTarget(temperature));
        }
        return new MonitorResult(wrote ? Read() : current, errors);
    }

    internal static bool NeedsWrite(int target, float? current, float tolerance, bool force) =>
        current is float observed && (force || Math.Abs(observed - target) > tolerance);

    private static TDevice? Open<TDevice>(Func<TDevice> open, out string? error) where TDevice : class
    {
        error = null;
        try { return open(); }
        catch (Exception ex) { error = ex.Message; return null; }
    }

    private static TState? ReadValue<TState>(Func<TState> read) where TState : struct
    {
        try { return read(); }
        catch (Exception ex) { Debug.WriteLine(ex.Message); return null; }
    }

    private static int? ReadValue(Func<int?> read)
    {
        try { return read(); }
        catch (Exception ex) { Debug.WriteLine(ex.Message); return null; }
    }
}
