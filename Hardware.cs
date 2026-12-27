using System.Management;
using Microsoft.Win32;

namespace NitroMini;

internal static class Hardware
{
    private const string Bios = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS";
    private const string Cpu = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0";
    public const string Model = "Nitro AN16-41";

    internal static bool MatchesPlatform(string manufacturer, string product, string processor, int signature) =>
        manufacturer.Trim().Equals("Acer", StringComparison.OrdinalIgnoreCase) &&
        product.Trim().Equals(Model, StringComparison.OrdinalIgnoreCase) &&
        processor.Trim().Equals("AMD Ryzen 7 7840HS w/ Radeon 780M Graphics", StringComparison.OrdinalIgnoreCase) &&
        (signature & 0x0FFF0FF0) == 0x00A70F40; // Phoenix family 19h, model 74h, any stepping.

    public static bool CheckConfiguration()
    {
        static string Read(string key, string name) => Registry.GetValue(key, name, null) as string ?? "";
        if (!MatchesPlatform(Read(Bios, "SystemManufacturer"), Read(Bios, "SystemProductName"),
            Read(Cpu, "ProcessorNameString"), System.Runtime.Intrinsics.X86.X86Base.CpuId(1, 0).Eax))
            return false;

        // Identify the built-in RTX 4070 even if its driver is temporarily unavailable.
        using var search = new ManagementObjectSearcher(
            "SELECT DeviceID FROM Win32_PnPEntity WHERE Present = TRUE AND DeviceID LIKE 'PCI%VEN_10DE&DEV_2860&SUBSYS_16791025&%'");
        using var devices = search.Get();
        return devices.Count == 1;
    }
}
