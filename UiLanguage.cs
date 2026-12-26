namespace NitroMini;

internal static class UiLanguage
{
    internal static volatile bool English;

    internal static string T(string russian, string english) => English ? english : russian;
}
