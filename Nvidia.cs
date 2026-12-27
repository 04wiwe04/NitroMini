using System.Runtime.InteropServices;
using NvAPIWrapper.GPU;
using NvAPIWrapper.Native;
using NvAPIWrapper.Native.GPU.Structures;
using static NitroMini.UiLanguage;

namespace NitroMini;

internal readonly record struct GpuThermalState(int Target, int Minimum, int Maximum, int Default);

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
