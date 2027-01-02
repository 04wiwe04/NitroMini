using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static NitroMini.UiLanguage;

namespace NitroMini;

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
        // The firmware returns pairs of 32-bit floats. The requested fields are in the low word.
        float? Field(int index, int minimum, int maximum)
        {
            float value = BitConverter.UInt32BitsToSingle((uint)table[index]);
            return float.IsFinite(value) && value >= minimum && value <= maximum ? value : null;
        }
        return new ApuState(Field(8, 1, 120), Field(2, 0, 300), Field(1, 0, 300), Field(0, 0, 300));
    }

    internal const int MinTemperature = 50, MaxTemperature = 100;
    internal const int MinWatts = 5, MaxWatts = 80;

    public void Set(ApuLimit limit, int value)
    {
        if (limit == ApuLimit.Temperature ? value is < MinTemperature or > MaxTemperature : value is < MinWatts or > MaxWatts)
            throw new ArgumentOutOfRangeException(nameof(value));
        SetFirmwareLimit(limit, value);
    }

    public void Restore(ApuLimit limit, float value)
    {
        if (!float.IsFinite(value) || (limit == ApuLimit.Temperature ? value is < 1 or > 100 : value is <= 0 or > 150))
            throw new InvalidDataException(T("недопустимое исходное значение APU", "invalid original APU limit"));
        SetFirmwareLimit(limit, value);
    }

    public void SetPower(ApuState target)
    {
        var before = ReadLimits();
        if (!before.CanRestorePower || !target.CanRestorePower)
            throw new InvalidDataException(T("Нет исходных лимитов мощности", "Missing original power limits"));

        var changed = new Stack<ApuLimit>();
        try
        {
            foreach (var limit in ApuState.PowerLimits)
            {
                float value = target.Get(limit)!.Value;
                if (Math.Abs(before.Get(limit)!.Value - value) < 0.001f) continue;
                changed.Push(limit);
                Restore(limit, value);
            }
            var after = ReadLimits();
            if (ApuState.PowerLimits.Any(limit => after.Get(limit) is not float value ||
                Math.Abs(value - target.Get(limit)!.Value) > 0.1f))
                throw new InvalidOperationException(T("SMU не подтвердил лимиты", "SMU did not confirm the limits"));
        }
        catch (Exception error)
        {
            List<Exception> failures = [error];
            foreach (var limit in changed)
            {
                try { Restore(limit, before.Get(limit)!.Value); }
                catch (Exception ex) { failures.Add(ex); }
            }
            if (failures.Count > 1)
                throw new AggregateException(T("Не удалось вернуть все лимиты", "Could not roll back all limits"), failures);
            throw;
        }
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

internal enum ApuLimit { Temperature, Spl, Fpl, Stapm }

internal readonly record struct ApuState(float? Temperature, float? Spl, float? Fpl, float? Stapm = null)
{
    public static readonly ApuLimit[] PowerLimits = [ApuLimit.Spl, ApuLimit.Fpl, ApuLimit.Stapm];
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanRestorePower => Spl is > 0 and <= 150 && Fpl is > 0 and <= 150 && Stapm is > 0 and <= 150;

    public float? Get(ApuLimit limit) => limit switch
    {
        ApuLimit.Temperature => Temperature,
        ApuLimit.Spl => Spl,
        ApuLimit.Fpl => Fpl,
        ApuLimit.Stapm => Stapm,
        _ => throw new ArgumentOutOfRangeException(nameof(limit))
    };

    public ApuState Capture(ApuState current, SettingsProfile before, bool temperature)
    {
        if (temperature && current.Temperature is > 0 and <= 100)
            return this with { Temperature = current.Temperature };

        // Preserve the original value for each limit already overridden by an older profile.
        var power = new ApuState(Temperature, before.Spl.HasValue ? Spl : current.Spl,
            before.Fpl.HasValue ? Fpl : current.Fpl, current.Stapm);
        if (!temperature && power.CanRestorePower) return power;
        throw new InvalidOperationException(T("Не удалось прочитать исходные лимиты CPU.",
            "Could not read the original CPU limits."));
    }
}
