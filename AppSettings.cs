using System.Diagnostics;
using System.Management;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace NitroMini;

internal sealed record SettingsProfile(int? Temperature, int? Spl, int? Fpl, int? Gpu,
    int? Fan, bool? Battery, int? Color, int? Brightness, int? GpuTemperature = null, int? Offset = null,
    int? CpuClock = null, int? CpuPower = null, int? GpuPower = null)
{
    public static SettingsProfile Empty { get; } = new(null, null, null, null, null, null, null, null);

    [JsonIgnore]
    public bool IsEmpty => !HasApuLimits && CpuClock == null && GpuPower == null &&
        Gpu == null && Offset == null && Fan == null && Battery == null && Color == null && GpuTemperature == null;

    [JsonIgnore]
    public bool HasApuLimits => Temperature.HasValue || CpuPower.HasValue || Spl.HasValue || Fpl.HasValue;
    public SettingsProfile ActiveOverrides() => Battery == false ? this with { Battery = null } : this;

    public SettingsProfile Validated() => new(
        Temperature is >= Apu.MinTemperature and <= Apu.MaxTemperature ? Temperature : null,
        Wattage(CpuPower) == null ? Wattage(Spl) : null, Wattage(CpuPower) == null ? Wattage(Fpl) : null,
        Gpu is >= Nvidia.MinClock and <= Nvidia.MaxClock ? Gpu : null,
        Fan is 1 or 5 ? Fan : null,
        Battery,
        Color is >= 0 and <= 0xFFFFFF && Brightness is >= 0 and <= 100 ? Color : null,
        Brightness is >= 0 and <= 100 ? Brightness : null,
        GpuTemperature is > 0 and <= 120 ? GpuTemperature : null, Offset,
        CpuClock is >= ProcessorClock.Minimum and <= ProcessorClock.Maximum ? CpuClock : null,
        Wattage(CpuPower), GpuPower is > 0 and <= 140 ? GpuPower : null);

    private static int? Wattage(int? value) => value is >= Apu.MinWatts and <= Apu.MaxWatts ? value : null;
}

internal sealed record RestorePoints(ApuState Apu, KeyboardPreset? Keyboard, int? Offset = null,
    ProcessorClock? Clock = null, int? GpuMilliwatts = null)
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
        using var row = rows.Cast<ManagementObject>().FirstOrDefault();
        return row?["LastBootUpTime"] is string time
            ? ManagementDateTimeConverter.ToDateTime(time).ToUniversalTime().Ticks : null;
    }
}
