using System.IO;
using System.Management;
using Forms = System.Windows.Forms;
using static NitroMini.UiLanguage;

namespace NitroMini;

[Flags]
internal enum FanProfiles { None = 0, Balanced = 2, Turbo = 32 }

internal sealed class AcerWmi : IDisposable
{
    private ManagementObject? gaming;
    private ManagementObject? battery;

    private static ManagementObject Open(string className)
    {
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
        (FanProfiles)mask & (onAc ? FanProfiles.Balanced | FanProfiles.Turbo : FanProfiles.Balanced);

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

    public void SetKeyboard(int color, int brightness)
    {
        byte[] mode = new byte[15];
        mode[2] = (byte)brightness;
        mode[5] = (byte)color;
        mode[6] = (byte)(color >> 8);
        mode[7] = (byte)(color >> 16);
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

    private static bool OnAcPower() =>
        Forms.SystemInformation.PowerStatus.PowerLineStatus == Forms.PowerLineStatus.Online;

    public void Dispose()
    {
        gaming?.Dispose();
        battery?.Dispose();
    }
}

internal readonly record struct KeyboardState(int Brightness, int? Color, bool IsStatic);
internal sealed record KeyboardPreset(byte[] Mode, int[] Colors)
{
    public bool IsValid => Mode is { Length: 15 } && Mode[0] <= 7 && Mode[2] <= 100 &&
        Colors != null && (Mode[0] != 0 || Colors.Length == 4 && Colors.All(color => color is >= 0 and <= 0xFFFFFF));
}
