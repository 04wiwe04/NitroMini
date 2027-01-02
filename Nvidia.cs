using System.Runtime.InteropServices;
using NvAPIWrapper.GPU;
using NvAPIWrapper.Native;
using NvAPIWrapper.Native.GPU;
using NvAPIWrapper.Native.GPU.Structures;
using static NitroMini.UiLanguage;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace NitroMini;

internal readonly record struct GpuThermalState(int Target, int Minimum, int Maximum, int Default);

internal readonly record struct ClockOffset(int Value, int Minimum, int Maximum)
{
    public bool Supports(int value) => value >= Minimum && value <= Maximum;
}

internal readonly record struct GpuPowerState(int? Milliwatts, int Minimum, int Maximum, int? Ceiling)
{
    internal bool Supports(int watts) => Milliwatts.HasValue && watts >= Minimum && watts <= Maximum;
}

internal sealed class Nvidia : IDisposable
{
    internal const int MinClock = 400, MaxClock = 4000;

    private readonly IntPtr device;
    private readonly PhysicalGPU physicalGpu;

    public Nvidia()
    {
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
            if (!IsTargetGpu(nvmlName) || !IsTargetGpu(physicalGpu.FullName) ||
                physicalGpu.SystemType != NvAPIWrapper.Native.GPU.SystemType.Laptop)
                throw new NotSupportedException("Expected GeForce RTX 4070 Laptop GPU");

            // Thermal policies may be available even when clock queries are unsupported.
            if (Native.MaxClock(device, 0, out uint maximum) == 0 && maximum is >= MinClock and <= MaxClock)
                Maximum = (int)maximum;
        }
        catch { Native.Shutdown(); throw; }
    }

    internal static bool IsTargetGpu(string name) =>
        name.Trim() is "NVIDIA GeForce RTX 4070 Laptop GPU" or "GeForce RTX 4070 Laptop GPU";

    public int? Maximum { get; }

    public GpuPowerState ReadPower()
    {
        // Dynamic Boost can change the enforced ceiling independently of the requested limit.
        int? ceiling = Native.Ceiling(device, out uint actual) == 0 && actual is > 0 and <= 140000 ? (int)actual : null;
        if (Native.Bounds(device, out uint min, out uint max) != 0 || min == 0 || min > max || max > 140000 ||
            Native.Power(device, out uint value) != 0 || value < min || value > max)
            return new(null, 0, 0, ceiling);
        return new((int)value, (int)((min + 999) / 1000), (int)(max / 1000), ceiling);
    }

    public void SetPower(int milliwatts)
    {
        var before = ReadPower();
        if (before.Milliwatts is not int previous || milliwatts is <= 0 or > 140000 ||
            Native.Bounds(device, out uint min, out uint max) != 0 || milliwatts < min || milliwatts > max)
            throw new InvalidOperationException(T("Лимит GPU недоступен", "GPU power limit unavailable"));
        Validate(Native.SetPower(device, (uint)milliwatts));
        if (ReadPower().Milliwatts == milliwatts) return;
        Validate(Native.SetPower(device, (uint)previous));
        throw new InvalidOperationException(T("Драйвер не подтвердил лимит GPU", "Driver did not confirm the GPU power limit"));
    }

    public int? ReadLimit()
    {
        if (!Maximum.HasValue) return null;
        var locks = GPUApi.GetClockBoostLock(physicalGpu.Handle).ClockBoostLocks;
        if (locks.Length == 0) return 0;
        int value = (int)locks[0].VoltageInMicroV / 1000;
        return value == 0 || value >= MinClock && value <= Maximum ? value : null;
    }

    public void Set(int frequency)
    {
        if (!Maximum.HasValue || frequency != 0 && (frequency < MinClock || frequency > Maximum))
            throw new InvalidOperationException(T($"допустимо {MinClock}–{Maximum} МГц",
                $"enter {MinClock}–{Maximum} MHz"));
        Validate(frequency == 0 ? Native.Reset(device) : Native.Set(device, 0, (uint)frequency));
    }

    private const PerformanceStateId Boost = PerformanceStateId.P0_3DPerformance;

    public ClockOffset ReadOffset()
    {
        var clock = GPUApi.GetPerformanceStates20(physicalGpu.Handle).Clocks[Boost]
            .Single(c => c.DomainId == PublicClockDomain.Graphics);
        var delta = clock.FrequencyDeltaInkHz;
        var range = delta.DeltaRange;
        var offset = new ClockOffset(delta.DeltaValue / 1000, range.Minimum / 1000, range.Maximum / 1000);
        if (!clock.IsEditable || range.Minimum > 0 || range.Maximum < 0 || offset.Minimum == offset.Maximum ||
            delta.DeltaValue % 1000 != 0 || !offset.Supports(offset.Value))
            throw new NotSupportedException(T("Смещение недоступно", "Offset unavailable"));
        return offset;
    }

    public void SetOffset(int value)
    {
        var state = ReadOffset();
        if (!state.Supports(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (state.Value == value) return;
        // Submit only the graphics domain. Leave memory and voltage untouched.
        var core = new PerformanceStates20ClockEntryV1(PublicClockDomain.Graphics,
            new PerformanceStates20ParameterDelta(checked(value * 1000)));
        var p0 = new PerformanceStates20InfoV1.PerformanceState20(Boost, [core], []);
        GPUApi.SetPerformanceStates20(physicalGpu.Handle, new PerformanceStates20InfoV1([p0], 1, 0));
        if (ReadOffset().Value != value)
            throw new InvalidOperationException(T("Драйвер не подтвердил смещение.", "The driver did not confirm the offset."));
    }

    public GpuThermalState ReadThermalTarget() => ReadThermalPolicy().State;

    public void SetThermalTarget(int temperature)
    {
        var (policy, state) = ReadThermalPolicy();
        int target = temperature == 0 ? state.Default : temperature;
        if (target < state.Minimum || target > state.Maximum)
            throw new InvalidOperationException(T($"драйвер поддерживает {state.Minimum}–{state.Maximum} °C",
                $"the driver supports {state.Minimum}–{state.Maximum} °C"));
        if (target == state.Target) return;

        var entry = new PrivateThermalPoliciesStatusV2.ThermalPoliciesStatusEntry(
            policy.PerformanceStateId, policy.Controller, target);
        GPUApi.SetThermalPoliciesStatus(physicalGpu.Handle, new PrivateThermalPoliciesStatusV2([entry]));
        if (ReadThermalTarget().Target != target)
            throw new InvalidOperationException(T("драйвер не подтвердил температурную цель",
                "the driver did not confirm the requested temperature target"));
    }

    private (PrivateThermalPoliciesStatusV2.ThermalPoliciesStatusEntry Policy, GpuThermalState State)
        ReadThermalPolicy()
    {
        string unsupported = T("драйвер не предоставил температурную цель GPU",
            "the driver did not report a GPU temperature target");
        var current = GPUApi.GetThermalPoliciesStatus(physicalGpu.Handle).ThermalPoliciesStatusEntries;
        var available = GPUApi.GetThermalPoliciesInfo(physicalGpu.Handle).ThermalPoliciesInfoEntries;
        // This GPU exposes one policy. Avoid selecting an arbitrary controller if the driver exposes more.
        if (current.Length != 1 || available.Length != 1 || current[0].Controller != available[0].Controller)
            throw new InvalidOperationException(unsupported);
        var info = available[0];
        int actual = current[0].TargetTemperature;
        if (info.MinimumTemperature <= 0 || info.MaximumTemperature > 120 ||
            info.DefaultTemperature < info.MinimumTemperature || info.DefaultTemperature > info.MaximumTemperature ||
            actual < info.MinimumTemperature || actual > info.MaximumTemperature)
            throw new InvalidOperationException(unsupported);
        return (current[0], new GpuThermalState(actual, info.MinimumTemperature,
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
        [DllImport(Dll, EntryPoint = "nvmlInit_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Init();
        [DllImport(Dll, EntryPoint = "nvmlShutdown", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Shutdown();
        [DllImport(Dll, EntryPoint = "nvmlDeviceGetCount_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Count(out uint count);
        [DllImport(Dll, EntryPoint = "nvmlDeviceGetHandleByIndex_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Handle(uint index, out IntPtr device);
        [DllImport(Dll, EntryPoint = "nvmlDeviceGetName", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Name(IntPtr device, [Out] byte[] name, uint size);
        [DllImport(Dll, EntryPoint = "nvmlDeviceGetMaxClockInfo", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int MaxClock(IntPtr device, uint clockType, out uint clock);
        [DllImport(Dll, EntryPoint = "nvmlDeviceSetGpuLockedClocks", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Set(IntPtr device, uint minimum, uint maximum);
        [DllImport(Dll, EntryPoint = "nvmlDeviceResetGpuLockedClocks", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Reset(IntPtr device);
        [DllImport(Dll, EntryPoint = "nvmlDeviceGetPowerManagementLimitConstraints", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Bounds(IntPtr device, out uint minimum, out uint maximum);
        [DllImport(Dll, EntryPoint = "nvmlDeviceGetPowerManagementLimit", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Power(IntPtr device, out uint value);
        [DllImport(Dll, EntryPoint = "nvmlDeviceGetEnforcedPowerLimit", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Ceiling(IntPtr device, out uint value);
        [DllImport(Dll, EntryPoint = "nvmlDeviceSetPowerManagementLimit", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int SetPower(IntPtr device, uint value);
        [DllImport(Dll, EntryPoint = "nvmlErrorString", CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr Error(int status);
    }
}
