using System.ComponentModel;
using System.Runtime.InteropServices;
using static NitroMini.UiLanguage;

namespace NitroMini;

// PROCFREQMAX is persistent and belongs to a specific plan. Leave battery policy untouched.
internal readonly record struct ProcessorClock(Guid Scheme, uint MHz)
{
    internal const int Minimum = 400, Maximum = 5100;
    private static readonly Guid Processor = new("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid Frequency = new("75b0ae3f-bce0-45a7-8c89-c9611c25e100");

    internal static ProcessorClock Read()
    {
        Check(PowerGetActiveScheme(0, out var pointer));
        Guid scheme;
        try { scheme = Marshal.PtrToStructure<Guid>(pointer); }
        finally { Marshal.FreeHGlobal(pointer); }
        Check(PowerReadACValueIndex(0, in scheme, in Processor, in Frequency, out var value));
        return new(scheme, value);
    }

    internal void Apply(uint value)
    {
        Guid scheme = Scheme;
        if (Read() != this) throw new InvalidOperationException(T("Схема питания изменилась", "Power plan changed"));
        Check(PowerWriteACValueIndex(0, in scheme, in Processor, in Frequency, value));
        try
        {
            if (Read().Scheme == scheme) Check(PowerSetActiveScheme(0, in scheme));
            if (Read() != new ProcessorClock(scheme, value))
                throw new InvalidOperationException(T("Не удалось подтвердить лимит CPU", "Could not verify CPU limit"));
        }
        catch
        {
            Check(PowerWriteACValueIndex(0, in scheme, in Processor, in Frequency, MHz));
            if (Read().Scheme == scheme) Check(PowerSetActiveScheme(0, in scheme));
            throw;
        }
    }

    private static void Check(uint code)
    {
        if (code != 0) throw new Win32Exception((int)code);
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(nint root, out nint scheme);
    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(nint root, in Guid scheme, in Guid group, in Guid setting, out uint value);
    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(nint root, in Guid scheme, in Guid group, in Guid setting, uint value);
    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(nint root, in Guid scheme);
}
