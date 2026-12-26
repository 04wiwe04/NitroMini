using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using NvAPIWrapper.GPU;
using NvAPIWrapper.Native;
using NvAPIWrapper.Native.GPU.Structures;
using static NitroMini.UiLanguage;

namespace NitroMini;

internal static class Hardware
{
    private const string Bios = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS";
    public static string Model { get; } = (Registry.GetValue(Bios, "SystemProductName", "") as string ?? "").Trim();
    public static bool IsNitro { get; } = MatchesLaptop(
        Registry.GetValue(Bios, "SystemManufacturer", "") as string, Model);

    // Check Acer notebook product codes, including Nitro V and Nitro Lite.
    internal static bool MatchesLaptop(string? manufacturer, string product) =>
        string.Equals(manufacturer?.Trim(), "Acer", StringComparison.OrdinalIgnoreCase) &&
        System.Text.RegularExpressions.Regex.IsMatch(product.Trim(),
            @"^(?:Acer\s+)?(?:Nitro(?:\s+(?:V|Lite))?(?:\s+\d{1,2})?\s+)?(?:ANV?[0-9]{2,3}|NL[0-9]{2,3})[A-Z]*-[A-Z0-9]+(?:[-_ ].*)?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal static bool PhoenixSignature(string vendor, int signature)
    {
        int family = ((signature >> 8) & 15) + ((signature >> 20) & 255);
        int model = ((signature >> 12) & 0xF0) | ((signature >> 4) & 15);
        return vendor == "AuthenticAMD" && family == 0x19 && model is 0x74 or 0x75;
    }

    public static bool IsPhoenix => IsNitro && System.Runtime.Intrinsics.X86.X86Base.IsSupported &&
        PhoenixSignature(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
            "VendorIdentifier", "") as string ?? "", System.Runtime.Intrinsics.X86.X86Base.CpuId(1, 0).Eax);
}

[Flags]
internal enum FanProfiles { None = 0, Balanced = 2, Turbo = 32 }

internal sealed class AcerWmi : IDisposable
{
    private ManagementObject? gaming;
    private ManagementObject? battery;

    private static ManagementObject Open(string className)
    {
        if (!Hardware.IsNitro)
            throw new InvalidOperationException(T("требуется ноутбук Acer Nitro", "an Acer Nitro laptop is required"));

        using var search = new ManagementObjectSearcher(@"root\WMI", $"SELECT * FROM {className}");
        using var instances = search.Get();
        using var cursor = instances.GetEnumerator();
        if (!cursor.MoveNext())
            throw new InvalidOperationException(T($"интерфейс {className} недоступен", $"{className} is unavailable"));
        return (ManagementObject)cursor.Current;
    }

    private static ManagementBaseObject Invoke(ManagementObject instance, string method,
        params (string Name, object Value)[] arguments)
    {
        using var input = instance.GetMethodParameters(method);
        foreach (var (name, value) in arguments)
            input[name] = value;
        return instance.InvokeMethod(method, input, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(4) })
            ?? throw new InvalidOperationException(T($"нет ответа от {method}", $"no response from {method}"));
    }

    private ManagementBaseObject Gaming(string method, object value) =>
        Invoke(gaming ??= Open("AcerGamingFunction"), method, ("gmInput", value));

    private ulong GamingReply(string method, object value)
    {
        using var output = Gaming(method, value);
        return Convert.ToUInt64(output["gmOutput"] ??
            throw new InvalidOperationException(T($"нет статуса {method}", $"no status from {method}")));
    }

    private static void CheckStatus(ulong status, string method)
    {
        if (status != 0)
            throw new InvalidOperationException(T($"{method} вернул код 0x{status:X}", $"{method} returned code 0x{status:X}"));
    }

    private static void RequireMethod(ManagementObject instance, string method)
    {
        using var parameters = instance.GetMethodParameters(method);
        if (parameters == null) throw new NotSupportedException(method);
    }

    public FanProfiles ReadProfiles()
    {
        RequireMethod(gaming ??= Open("AcerGamingFunction"), "SetGamingMiscSetting");
        ulong supported = GamingReply("GetGamingMiscSetting", 0x0Au);
        CheckStatus(supported & 0xFF, "Acer");
        return DecodeProfiles(supported >> 8, OnAcPower());
    }

    internal static FanProfiles DecodeProfiles(ulong mask, bool onAc) =>
        (FanProfiles)(mask & (onAc ? 0x22UL : 0x02UL));

    public int ReadFanProfile()
    {
        ulong answer = GamingReply("GetGamingMiscSetting", 0x0Bu);
        CheckStatus(answer & 0xFF, "Acer");
        return (int)((answer >> 8) & 0xFF);
    }

    public void SetFanProfile(bool turbo)
    {
        if (turbo && !OnAcPower())
            throw new InvalidOperationException(T("для «Турбо» подключи питание", "connect AC power to use Turbo"));

        var required = turbo ? FanProfiles.Turbo : FanProfiles.Balanced;
        if (!ReadProfiles().HasFlag(required))
            throw new InvalidOperationException(T("профиль недоступен при текущем питании", "this profile is unavailable on the current power source"));

        ulong target = turbo ? 5u : 1u;
        CheckStatus(GamingReply("SetGamingMiscSetting", (target << 8) | 0x0Bu), "Acer");
        Thread.Sleep(180);
        if ((ulong)ReadFanProfile() != target)
            throw new InvalidOperationException(T("прошивка не подтвердила выбранный профиль", "firmware did not confirm the requested profile"));
    }

    public bool ReadBatteryLimit()
    {
        RequireMethod(battery ??= Open("BatteryControl"), "SetBatteryHealthControl");
        using var output = Invoke(battery, "GetBatteryHealthControlStatus",
            ("uBatteryNo", (byte)1), ("uFunctionQuery", (byte)1), ("uReserved", new byte[2]));
        if (output["uReturn"] is not byte[] { Length: > 0 } status || status.Any(value => value != 0) ||
            (Convert.ToByte(output["uFunctionList"]) & 1) == 0 ||
            output["uFunctionStatus"] is not byte[] { Length: > 0 } state)
            throw new InvalidOperationException(T("прошивка не сообщила состояние лимита 80%", "firmware did not report the 80% limit state"));
        return (state[0] & 1) != 0;
    }

    public void SetBatteryLimit(bool enabled)
    {
        using var output = Invoke(battery ??= Open("BatteryControl"), "SetBatteryHealthControl",
            ("uBatteryNo", (byte)1), ("uFunctionMask", (byte)1), ("uFunctionStatus", (byte)(enabled ? 1 : 0)),
            ("uReservedIn", new byte[5]));
        CheckStatus(Convert.ToUInt64(output["uReturn"] ??
            throw new InvalidOperationException(T("нет статуса BatteryControl", "no status from BatteryControl"))), "BatteryControl");
        if (ReadBatteryLimit() != enabled)
            throw new InvalidOperationException(T("прошивка вернула другое состояние лимита", "firmware reported a different charge limit state"));
    }

    public void SetKeyboard(byte red, byte green, byte blue, int brightness)
    {
        int color = red | green << 8 | blue << 16;
        byte[] mode = new byte[15];
        mode[2] = (byte)brightness;
        mode[5] = red;
        mode[6] = green;
        mode[7] = blue;
        RestoreKeyboard(new KeyboardPreset(mode, [color, color, color, color]));
    }

    private static readonly uint[] KeyboardZones = [1, 2, 4, 8];

    public void RestoreKeyboard(KeyboardPreset preset)
    {
        if (!preset.IsValid) throw new InvalidDataException(T("недопустимый профиль подсветки", "invalid keyboard profile"));
        GamingReply("GetGamingSysInfo", 0u);
        // The Windows WMI schema expects a 12-byte input for the zone-enable call.
        byte[] enable = new byte[12];
        enable[0] = 8;
        enable[5] = 0x0F;
        CheckStatus(GamingReply("SetGamingLED", enable), T("включение подсветки", "enable lighting"));
        byte[] packet = new byte[16];
        preset.Mode.CopyTo(packet, 0);
        packet[3] = packet[0] == 3 ? (byte)8 : (byte)0;
        packet[9] = 1;
        void SetMode() => CheckStatus(GamingReply("SetGamingKBBacklight", packet), T("режим подсветки", "lighting mode"));

        bool split = packet[0] == 0 && preset.Colors.Any(color => color != preset.Colors[0]);
        if (split) SetMode();
        if (packet[0] == 0)
        {
            for (int i = 0; i < KeyboardZones.Length; i++)
            {
                uint command = ((uint)preset.Colors[i] << 8) | KeyboardZones[i];
                CheckStatus(GamingReply("SetGamingRgbKb", command), T("RGB клавиатуры", "keyboard RGB"));
                Thread.Sleep(45);
            }
        }
        if (!split) SetMode();
        Thread.Sleep(300);
        var actual = ReadKeyboardPreset();
        if (actual.Mode[0] != packet[0] || actual.Mode[2] != packet[2] ||
            (packet[0] == 0 && !actual.Colors.SequenceEqual(preset.Colors)))
            throw new InvalidOperationException(T("прошивка не подтвердила параметры подсветки",
                "firmware did not confirm the requested lighting settings"));
    }

    public KeyboardState ReadKeyboard()
    {
        var preset = ReadKeyboardPreset();
        int? uniform = preset.Mode[0] == 0 && preset.Colors.All(color => color == preset.Colors[0])
            ? preset.Colors[0] : null;
        return new KeyboardState(preset.Mode[2], uniform, preset.Mode[0] == 0);
    }

    public KeyboardPreset ReadKeyboardPreset()
    {
        gaming ??= Open("AcerGamingFunction");
        RequireMethod(gaming, "SetGamingLED");
        RequireMethod(gaming, "SetGamingKBBacklight");
        RequireMethod(gaming, "SetGamingRgbKb");
        using var settings = Gaming("GetGamingKBBacklight", 1u);
        CheckStatus(Convert.ToByte(settings["gmReturn"] ?? throw new InvalidDataException("Missing keyboard status")), T("чтение яркости", "read brightness"));
        if (settings["gmOutput"] is not byte[] { Length: 15 } observed || observed[0] > 7 || observed[2] > 100)
            throw new InvalidDataException(T("неполное состояние подсветки", "invalid keyboard lighting state"));
        // Even effects mode must support individual zone reads before enabling RGB writes.
        int[] colors = KeyboardZones.Select(zone =>
        {
            ulong reply = GamingReply("GetGamingRgbKb", zone);
            CheckStatus(reply & 0xFF, T("чтение цвета", "read color"));
            return (int)((reply >> 8) & 0xFFFFFF);
        }).ToArray();
        return new KeyboardPreset(observed, observed[0] == 0 ? colors : []);
    }

    internal static bool OnAcPower() => GetSystemPowerStatus(out var state) && state.AcLineStatus == 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    public void Dispose()
    {
        gaming?.Dispose();
        battery?.Dispose();
    }
}

internal sealed class Apu : IDisposable
{
    private readonly SafeFileHandle handle;
    private static string LibraryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO", "PawnIOLib.dll");
    private static readonly Lazy<IntPtr> Library = new(() => NativeLibrary.Load(LibraryPath));
    private static T Function<T>(string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(Library.Value, name));

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int Open(out SafeFileHandle handle);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int Load(SafeFileHandle handle, byte[] module, nuint count);
    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Ansi)]
    private delegate int Execute(SafeFileHandle handle, string function, ulong[] input, nuint inCount,
        [Out] ulong[] output, nuint outCount, out nuint written);

    private readonly Execute execute;
    private readonly record struct Mailbox(uint Message, uint Response, uint Argument);
    private static readonly Mailbox Mp1 = new(0x03B10528, 0x03B10578, 0x03B10998);
    private static readonly Mailbox Rsmu = new(0x03B10A20, 0x03B10A80, 0x03B10A88);

    public Apu()
    {
        if (!Hardware.IsPhoenix)
            throw new InvalidOperationException(T("несовместимый контроллер APU", "unsupported APU controller"));
        if (!File.Exists(LibraryPath))
            throw new InvalidOperationException(T("не найдена библиотека установленного PawnIO", "the PawnIO library was not found"));

        execute = Function<Execute>("pawnio_execute");
        var load = Function<Load>("pawnio_load");
        int status = Function<Open>("pawnio_open")(out handle);
        try
        {
            Check(status, T("открытие", "open"));
            using var source = typeof(Apu).Assembly.GetManifestResourceStream("NitroMini.RyzenSMU.bin")!;
            var module = new byte[(int)source.Length];
            source.ReadExactly(module);
            Check(load(handle, module, (nuint)module.Length), T("загрузка модуля RyzenSMU", "load RyzenSMU module"));
        }
        catch
        {
            handle?.Dispose();
            throw;
        }
    }

    private static void Check(int status, string step)
    {
        if (status != 0)
            throw new InvalidOperationException($"PawnIO, {step} (0x{status:X8})");
    }

    private uint Read(uint register)
    {
        ulong[] output = new ulong[1];
        Check(execute(handle, "ioctl_read_smu_register", [register], 1, output, 1, out nuint written), T("чтение SMU", "read SMU"));
        if (written != 1)
            throw new InvalidOperationException(T("PawnIO вернул неполный ответ SMU", "PawnIO returned an incomplete SMU response"));
        return (uint)output[0];
    }

    private void Write(uint register, uint value) => Check(execute(handle, "ioctl_write_smu_register",
        [register, value], 2, [], 0, out _), T("запись SMU", "write SMU"));

    private uint Wait(uint register)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            uint response = Read(register);
            if (response != 0) return response;
            Thread.Sleep(1);
        } while (timer.ElapsedMilliseconds < 250);
        throw new TimeoutException(T("SMU не ответил", "SMU did not respond"));
    }

    private uint Send(Mailbox mailbox, uint command, uint value)
    {
        Wait(mailbox.Response);
        Write(mailbox.Response, 0);
        for (uint index = 0; index < 6; index++)
            Write(mailbox.Argument + 4 * index, index == 0 ? value : 0);
        Write(mailbox.Message, command);
        return Wait(mailbox.Response);
    }

    public ApuState ReadLimits()
    {
        using var lease = AcquirePci();
        ulong[] tableInfo = new ulong[2];
        Check(execute(handle, "ioctl_resolve_pm_table", [], 0, tableInfo, 2, out nuint infoCount), "PM table version");
        if (infoCount != 2 || tableInfo[0] is < 0x004C0003 or > 0x004C0009)
            throw new InvalidDataException($"Unsupported Phoenix PM table 0x{tableInfo[0]:X}");
        // Phoenix uses argument zero for the RSMU table transfer.
        uint status = Send(Rsmu, 0x65, 0);
        for (int attempt = 0; attempt < 2 && status == 0xFD; attempt++)
        {
            Thread.Sleep(attempt == 0 ? 10 : 100);
            status = Send(Rsmu, 0x65, 0);
        }
        if (status != 1) throw new InvalidOperationException($"Phoenix PM table refresh: 0x{status:X}");
        ulong[] table = new ulong[9];
        Check(execute(handle, "ioctl_read_pm_table", [], 0, table, (nuint)table.Length, out nuint words), "PM table read");
        if (words < (nuint)table.Length) throw new InvalidDataException("Incomplete Phoenix PM table");
        // The firmware returns pairs of 32-bit floats. All four requested fields are in the low word.
        float? Field(int index, int minimum, int maximum)
        {
            float value = BitConverter.UInt32BitsToSingle((uint)table[index]);
            return float.IsFinite(value) && value >= minimum && value <= maximum ? value : null;
        }
        return new ApuState(Field(8, 1, 120), Field(0, 0, 300), Field(2, 0, 300), Field(1, 0, 300));
    }

    public void Set(ApuLimit limit, int value)
    {
        if (limit == ApuLimit.Temperature ? value is < 50 or > 100 : value is < 5 or > 80)
            throw new ArgumentOutOfRangeException(nameof(value));
        SetFirmwareLimit(limit, value);
    }

    public void Restore(ApuLimit limit, float value)
    {
        if (!float.IsFinite(value) || (limit == ApuLimit.Temperature ? value is < 1 or > 100 : value is <= 0 or > 150))
            throw new InvalidDataException(T("недопустимое исходное значение APU", "invalid original APU limit"));
        SetFirmwareLimit(limit, value);
    }

    private void SetFirmwareLimit(ApuLimit limit, float value)
    {
        var (mp1, rsmu) = limit switch
        {
            ApuLimit.Temperature => (0x19u, 0u),
            ApuLimit.Stapm => (0x14u, 0x31u),
            ApuLimit.Spl => (0x16u, 0x33u),
            ApuLimit.Fpl => (0x15u, 0x32u),
            _ => throw new ArgumentOutOfRangeException(nameof(limit))
        };
        bool temperature = limit == ApuLimit.Temperature;
        uint argument = (uint)Math.Round(temperature ? value : value * 1000);
        using var lease = AcquirePci();
        uint status = SendWithFallback(mp1, rsmu, argument);
        if (status != 1)
            throw new InvalidOperationException(T($"SMU вернул код 0x{status:X}", $"SMU returned code 0x{status:X}"));
        if (temperature)
        {
            uint second = SendWithFallback(0x63, 0x37, argument);
            if (second != 1)
                throw new InvalidOperationException(T($"Tctl принял {value} °C, cHTC вернул код 0x{second:X}",
                    $"Tctl accepted {value} °C, cHTC returned code 0x{second:X}"));
        }
    }

    private static PciLease AcquirePci()
    {
        var mutex = new Mutex(false, @"Global\Access_PCI");
        try
        {
            if (mutex.WaitOne(1200)) return new PciLease(mutex);
        }
        catch (AbandonedMutexException) { return new PciLease(mutex); }
        catch { mutex.Dispose(); throw; }
        mutex.Dispose();
        throw new TimeoutException(T("интерфейс SMU занят другой программой", "another application is using the SMU interface"));
    }

    private sealed class PciLease(Mutex mutex) : IDisposable
    {
        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }

    private uint SendWithFallback(uint mp1, uint rsmu, uint value)
    {
        uint status = Send(Mp1, mp1, value);
        return rsmu != 0 && (status is 0xFE or 0xFD) ? Send(Rsmu, rsmu, value) : status;
    }

    public void Dispose() => handle.Dispose();
}

internal enum ApuLimit { Temperature, Stapm, Spl, Fpl }

internal readonly record struct ApuState(float? Temperature, float? Stapm, float? Spl, float? Fpl)
{
    public float? Get(ApuLimit limit) => limit switch
    {
        ApuLimit.Temperature => Temperature,
        ApuLimit.Stapm => Stapm,
        ApuLimit.Spl => Spl,
        _ => Fpl
    };

    public ApuState With(ApuLimit limit, float? value) => limit switch
    {
        ApuLimit.Temperature => this with { Temperature = value },
        ApuLimit.Stapm => this with { Stapm = value },
        ApuLimit.Spl => this with { Spl = value },
        _ => this with { Fpl = value }
    };
}
internal readonly record struct KeyboardState(int Brightness, int? Color, bool IsStatic);
internal sealed record KeyboardPreset(byte[] Mode, int[] Colors)
{
    public bool IsValid => Mode is { Length: 15 } && Mode[0] <= 7 && Mode[2] <= 100 &&
        Colors != null && (Mode[0] != 0 || Colors.Length == 4 && Colors.All(color => color is >= 0 and <= 0xFFFFFF));
}

internal readonly record struct GpuThermalState(int Target, int Minimum, int Maximum, int Default);

internal sealed class Nvidia : IDisposable
{
    private readonly IntPtr device;
    private readonly PhysicalGPU physicalGpu;

    public Nvidia()
    {
        if (!Hardware.IsNitro) throw new NotSupportedException();
        Validate(Native.Init());
        try
        {
            Validate(Native.Count(out uint count));
            var candidates = PhysicalGPU.GetPhysicalGPUs();
            // Never assume that the two driver APIs enumerate adapters in the same order.
            if (count != 1 || candidates.Length != 1) throw new NotSupportedException("Ambiguous GPU selection");
            physicalGpu = candidates[0];
            Validate(Native.Handle(0, out device));
            byte[] name = new byte[128];
            Validate(Native.Name(device, name, (uint)name.Length));
            string nvmlName = System.Text.Encoding.ASCII.GetString(name).TrimEnd('\0');
            if (!SameMobileGpu(nvmlName, physicalGpu.FullName,
                physicalGpu.SystemType == NvAPIWrapper.Native.GPU.SystemType.Laptop))
                throw new NotSupportedException("No matching mobile NVIDIA GPU");

            // Thermal policies may be available even when clock queries are unsupported.
            if (Native.MaxClock(device, 0, out uint maximum) == 0 && maximum is >= 400 and <= 4000)
                Maximum = (int)maximum;
        }
        catch { Native.Shutdown(); throw; }
    }

    internal static bool SameMobileGpu(string first, string second, bool laptop)
    {
        static string Normalize(string name) => name.Replace("NVIDIA ", "", StringComparison.OrdinalIgnoreCase).Trim();
        return laptop && !string.IsNullOrWhiteSpace(first) &&
            Normalize(first).Equals(Normalize(second), StringComparison.OrdinalIgnoreCase);
    }

    public int? Maximum { get; }

    public int? ReadLimit()
    {
        if (!Maximum.HasValue) return null;
        var gpu = physicalGpu;
        var locks = GPUApi.GetClockBoostLock(gpu.Handle).ClockBoostLocks;
        if (locks.Length == 0) return 0;
        int value = (int)locks[0].VoltageInMicroV / 1000;
        return value == 0 || value >= 400 && value <= Maximum ? value : null;
    }

    public void Set(int frequency)
    {
        if (!Maximum.HasValue || frequency != 0 && (frequency < 400 || frequency > Maximum))
            throw new InvalidOperationException(T($"допустимо 400–{Maximum} МГц или 0 для сброса",
                $"enter 400–{Maximum} MHz or 0 to reset"));
        Validate(frequency == 0 ? Native.Reset(device) : Native.Set(device, 0, (uint)frequency));
    }

    public GpuThermalState ReadThermalTarget() => ReadThermalPolicy().State;

    public void SetThermalTarget(int temperature)
    {
        var (gpu, policy, state) = ReadThermalPolicy();
        int target = temperature == 0 ? state.Default : temperature;
        if (target < state.Minimum || target > state.Maximum)
            throw new InvalidOperationException(T($"драйвер поддерживает {state.Minimum}–{state.Maximum} °C",
                $"the driver supports {state.Minimum}–{state.Maximum} °C"));
        if (target == state.Target) return;

        var entry = new PrivateThermalPoliciesStatusV2.ThermalPoliciesStatusEntry(
            policy.PerformanceStateId, policy.Controller, target);
        GPUApi.SetThermalPoliciesStatus(gpu.Handle, new PrivateThermalPoliciesStatusV2([entry]));
        if (ReadThermalTarget().Target != target)
            throw new InvalidOperationException(T("драйвер не подтвердил температурную цель",
                "the driver did not confirm the requested temperature target"));
    }

    private (PhysicalGPU Gpu, PrivateThermalPoliciesStatusV2.ThermalPoliciesStatusEntry Policy, GpuThermalState State)
        ReadThermalPolicy()
    {
        string unsupported = T("драйвер не предоставил температурную цель GPU",
            "the driver did not report a GPU temperature target");
        var gpu = physicalGpu;
        var current = GPUApi.GetThermalPoliciesStatus(gpu.Handle).ThermalPoliciesStatusEntries;
        var available = GPUApi.GetThermalPoliciesInfo(gpu.Handle).ThermalPoliciesInfoEntries;
        // This GPU exposes one policy. Avoid selecting an arbitrary controller if the driver exposes more.
        if (current.Length != 1 || available.Length != 1 || current[0].Controller != available[0].Controller)
            throw new InvalidOperationException(unsupported);
        var info = available[0];
        int actual = current[0].TargetTemperature;
        if (info.MinimumTemperature <= 0 || info.MaximumTemperature > 120 ||
            info.DefaultTemperature < info.MinimumTemperature || info.DefaultTemperature > info.MaximumTemperature ||
            actual < info.MinimumTemperature || actual > info.MaximumTemperature)
            throw new InvalidOperationException(unsupported);
        return (gpu, current[0], new GpuThermalState(actual, info.MinimumTemperature,
            info.MaximumTemperature, info.DefaultTemperature));
    }

    private static void Validate(int status)
    {
        if (status == 0) return;
        string? message = Marshal.PtrToStringAnsi(Native.Error(status));
        throw new InvalidOperationException($"NVML {status} — {message}");
    }

    public void Dispose() => Native.Shutdown();

    private static class Native
    {
        private const string Dll = "nvml.dll";
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Dll, EntryPoint = "nvmlInit_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Init();
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Dll, EntryPoint = "nvmlShutdown", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Shutdown();
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Dll, EntryPoint = "nvmlDeviceGetCount_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Count(out uint count);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Dll, EntryPoint = "nvmlDeviceGetHandleByIndex_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Handle(uint index, out IntPtr device);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Dll, EntryPoint = "nvmlDeviceGetName", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Name(IntPtr device, [Out] byte[] name, uint size);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Dll, EntryPoint = "nvmlDeviceGetMaxClockInfo", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int MaxClock(IntPtr device, uint clockType, out uint clock);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Dll, EntryPoint = "nvmlDeviceSetGpuLockedClocks", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Set(IntPtr device, uint minimum, uint maximum);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Dll, EntryPoint = "nvmlDeviceResetGpuLockedClocks", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Reset(IntPtr device);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport(Dll, EntryPoint = "nvmlErrorString", CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr Error(int status);
    }
}
