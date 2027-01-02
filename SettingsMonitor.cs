using System.Diagnostics;
using static NitroMini.UiLanguage;

namespace NitroMini;

internal readonly record struct LiveSettings(ApuState Apu, int? Gpu, int? GpuMaximum,
    int? Fan, bool? Battery, KeyboardState? Keyboard, GpuThermalState? GpuThermal, FanProfiles Profiles, ClockOffset? Offset,
    ProcessorClock? Clock, GpuPowerState Power)
{
    internal bool FanAvailable(int mode) => Fan.HasValue && mode switch
    {
        1 => Profiles.HasFlag(FanProfiles.Balanced),
        5 => Profiles.HasFlag(FanProfiles.Turbo),
        _ => false
    };

    internal bool ClockAvailable => Gpu.HasValue && GpuMaximum is >= Nvidia.MinClock;
    internal SettingsProfile Supported(SettingsProfile p) => p with
    {
        CpuClock = Clock.HasValue && p.CpuClock is >= ProcessorClock.Minimum and <= ProcessorClock.Maximum
            ? p.CpuClock : null,
        CpuPower = Apu.CanRestorePower && p.CpuPower is >= NitroMini.Apu.MinWatts and <= NitroMini.Apu.MaxWatts
            ? p.CpuPower : null,
        GpuPower = p.GpuPower is int watts && Power.Supports(watts) ? watts : null,
        Temperature = Apu.Temperature > 0 ? p.Temperature : null,
        Spl = Apu.Spl > 0 ? p.Spl : null,
        Fpl = Apu.Fpl > 0 ? p.Fpl : null,
        Gpu = ClockAvailable && (p.Gpu == 0 || p.Gpu >= Nvidia.MinClock && p.Gpu <= GpuMaximum) ? p.Gpu : null,
        Offset = p.Offset is int value && Offset?.Supports(value) == true ? value : null,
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
        bool onlyActive = false, RestorePoints? original = null, RestorePoints? restore = null)
    {
        using var acer = new AcerWmi();
        bool readBattery = !onlyActive || target?.Battery != null;
        bool readKeyboard = !onlyActive || target?.Color != null;
        bool readFan = !onlyActive || target?.Fan != null;
        bool readOffset = !onlyActive || target?.Offset != null;
        bool readPower = !onlyActive || target?.GpuPower != null;
        bool readClock = !onlyActive || target?.Gpu != null;
        bool readThermal = !onlyActive || target?.GpuTemperature != null;
        // A failed restore must report the original PawnIO error to the user.
        bool readApu = !onlyActive || target?.HasApuLimits == true;
        using var apu = restore is { Apu: var baseline } && baseline != default
            ? new Apu() : readApu ? TryRead(() => new Apu()) : null;
        using var nvidia = readPower || readClock || readThermal || readOffset ? TryRead(() => new Nvidia()) : null;

        LiveSettings Read() => new(
            apu == null ? default : TryRead(apu.ReadLimits),
            readClock && nvidia != null ? TryRead(nvidia.ReadLimit) : null,
            nvidia?.Maximum,
            readFan ? TryRead<int?>(() => acer.ReadFanProfile()) : null,
            readBattery ? TryRead<bool?>(() => acer.ReadBatteryLimit()) : null,
            readKeyboard ? TryRead<KeyboardState?>(() => acer.ReadKeyboard()) : null,
            readThermal && nvidia != null ? TryRead<GpuThermalState?>(() => nvidia.ReadThermalTarget()) : null,
            readFan ? TryRead(acer.ReadProfiles) : FanProfiles.None,
            readOffset && nvidia != null ? TryRead<ClockOffset?>(() => nvidia.ReadOffset()) : null,
            !onlyActive || target?.CpuClock != null ? TryRead<ProcessorClock?>(() => ProcessorClock.Read()) : null,
            readPower && nvidia != null ? TryRead(nvidia.ReadPower) : default);

        var current = Read();
        List<string> errors = [];
        bool wrote = false;
        void Set(string name, Action apply)
        {
            try { apply(); wrote = true; }
            catch (Exception ex) { errors.Add($"{name} · {ex.Message}"); }
        }

        string unavailable = T("Не удалось прочитать или применить настройку.", "Could not read or apply this setting.");
        if (target != null)
        {
            var supported = current.Supported(target);
            if (force && supported != target) return new(current, [unavailable]);
            target = supported;
        }
        if (target?.CpuClock != null || restore?.Clock != null)
        {
            if (current.Clock is not { } clock || (restore?.Clock ?? original?.Clock)?.Scheme != clock.Scheme)
                errors.Add(T("Вернитесь к исходной схеме питания для изменения лимита CPU.",
                    "Switch back to the original power plan to edit the CPU limit."));
            else
            {
                uint value = restore?.Clock?.MHz ?? (uint)target!.CpuClock!.Value;
                if (clock.MHz != value) Set("CPU", () => clock.Apply(value));
            }
        }
        if (restore?.Apu is { } state && state != default && apu != null)
        {
            if (state.CanRestorePower) Set("CPU", () => apu.SetPower(state));
            else
            {
                foreach (var limit in Enum.GetValues<ApuLimit>())
                {
                    if (state.Get(limit) is not float value) continue;
                    if (current.Apu.Get(limit) is not > 0) errors.Add(unavailable);
                    else Set("CPU", () => apu.Restore(limit, value));
                }
            }
        }
        if (restore?.GpuMilliwatts is int mw)
        {
            if (nvidia == null) errors.Add(unavailable);
            else Set("GPU", () => nvidia.SetPower(mw));
        }
        if (restore?.Keyboard is { } restoreKeyboard)
        {
            if (!current.Keyboard.HasValue) errors.Add(unavailable);
            else Set(T("Подсветка", "Keyboard lighting"), () => acer.RestoreKeyboard(restoreKeyboard));
        }
        if (target == null) return new MonitorResult(wrote && !onlyActive ? Read() : current, errors);

        // Acer fan profiles can reset the APU limits. Recheck them after changing the profile.
        if (target.Fan is int fan && (force || current.Fan != fan))
        {
            Set(T("Вентиляторы", "Fans"), () => acer.SetFanProfile(fan == 5));
            if (wrote && apu != null && target.HasApuLimits)
                current = current with { Apu = TryRead(apu.ReadLimits) };
        }
        if (target.Battery is bool battery && (force || current.Battery != battery))
            Set(T("Батарея", "Battery"), () => acer.SetBatteryLimit(battery));
        if (target.Color is int color && target.Brightness is int brightness &&
            current.Keyboard is { } observed &&
            (force || !observed.IsStatic || observed.Color != color || observed.Brightness != brightness))
            Set(T("Подсветка", "Keyboard lighting"), () => acer.SetKeyboard(color, brightness));

        if (apu != null && target.HasApuLimits)
        {
            void ApplyLimit(ApuLimit limit, string name, int? requested)
            {
                if (requested is int value && NeedsWrite(value, current.Apu.Get(limit), 0.1f, force))
                    Set(name, () => apu.Set(limit, value));
            }
            ApplyLimit(ApuLimit.Temperature, T("Температура APU", "APU temperature"), target.Temperature);
            if (target.CpuPower != null && original?.Apu.CanRestorePower != true) errors.Add(unavailable);
            else if (target.CpuPower is int watts &&
                ApuState.PowerLimits.Any(limit => NeedsWrite(watts, current.Apu.Get(limit), 0.1f, force)))
                Set("CPU", () => apu.SetPower(new(null, watts, watts, watts)));
            ApplyLimit(ApuLimit.Spl, T("Длительный лимит", "Sustained power limit"), target.Spl);
            ApplyLimit(ApuLimit.Fpl, T("Кратковременный лимит", "Short-term power limit"), target.Fpl);
        }
        if (nvidia != null)
        {
            if (target.GpuPower.HasValue && original?.GpuMilliwatts == null) errors.Add(unavailable);
            else if (target.GpuPower is int powerWatts &&
                current.Power.Milliwatts != powerWatts * 1000)
                Set("GPU", () => nvidia.SetPower(powerWatts * 1000));
            if (target.Gpu is int gpu && NeedsWrite(gpu, current.Gpu, 0, force))
                Set("NVIDIA GPU", () => nvidia.Set(gpu));
            if (target.Offset is int offset && current.Offset is { } offsetState && (force || offset != offsetState.Value))
                Set(T("Смещение частоты", "Core clock offset"), () => nvidia.SetOffset(offset));
            if (target.GpuTemperature is int temperature && NeedsWrite(temperature, current.GpuThermal?.Target, 0, force))
                Set(T("Температура GPU", "GPU temperature"), () => nvidia.SetThermalTarget(temperature));
        }
        return new MonitorResult(wrote && !onlyActive ? Read() : current, errors);
    }

    internal static bool NeedsWrite(int target, float? current, float tolerance, bool force) =>
        current is float observed && (force || Math.Abs(observed - target) > tolerance);

    // Nullable readings stay unavailable on failure. ApuState and FanProfiles default to no available controls.
    private static TState? TryRead<TState>(Func<TState> read)
    {
        try { return read(); }
        catch (Exception ex) { Debug.WriteLine(ex.Message); return default; }
    }
}
