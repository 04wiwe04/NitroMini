using System.Diagnostics;
using System.Management;
using System.Text.Json;
using Microsoft.Win32;

namespace NitroMini;

internal sealed record SettingsProfile(int? Temperature, int? Stapm, int? Spl, int? Fpl, int? Gpu,
    int? Fan, bool? Battery, int? Color, int? Brightness, int? GpuTemperature = null)
{
    public static SettingsProfile Empty { get; } = new(null, null, null, null, null, null, null, null, null);

    public bool IsEmpty => !HasApuLimits &&
        Gpu == null && Fan == null && Battery == null && Color == null && GpuTemperature == null;

    public bool HasApuLimits => Temperature.HasValue || Stapm.HasValue || Spl.HasValue || Fpl.HasValue;
    public SettingsProfile ActiveOverrides() => Battery == false ? this with { Battery = null } : this;

    public SettingsProfile Validated() => new(
        Temperature is >= Apu.MinTemperature and <= Apu.MaxTemperature ? Temperature : null,
        Wattage(Stapm), Wattage(Spl), Wattage(Fpl),
        Gpu is >= Nvidia.MinClock and <= Nvidia.MaxClock ? Gpu : null,
        Fan is 1 or 5 ? Fan : null,
        Battery,
        Color is >= 0 and <= 0xFFFFFF && Brightness is >= 0 and <= 100 ? Color : null,
        Brightness is >= 0 and <= 100 ? Brightness : null,
        GpuTemperature is > 0 and <= 120 ? GpuTemperature : null);

    private static int? Wattage(int? value) => value is >= Apu.MinWatts and <= Apu.MaxWatts ? value : null;

    public bool Overrides(ApuLimit limit) => limit switch
    {
        ApuLimit.Temperature => Temperature.HasValue,
        ApuLimit.Stapm => Stapm.HasValue,
        ApuLimit.Spl => Spl.HasValue,
        ApuLimit.Fpl => Fpl.HasValue,
        _ => throw new ArgumentOutOfRangeException(nameof(limit))
    };
}

internal sealed record RestorePoints(ApuState Apu, KeyboardPreset? Keyboard)
{
    public static RestorePoints Empty { get; } = new(default, null);
}

internal sealed record AppSettings(SettingsProfile? Profile, RestorePoints? Original = null, long? BootId = null)
{
    private const string RegistryPath = @"Software\NitroMini";

    public static AppSettings Read()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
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
        using var key = Registry.CurrentUser.CreateSubKey(RegistryPath);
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
