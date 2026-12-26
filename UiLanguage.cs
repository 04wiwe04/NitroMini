using System.Globalization;

namespace NitroMini;

internal static class UiLanguage
{
    private static volatile bool english;
    internal static bool English { get => english; set => english = value; }
    internal static CultureInfo Culture => CultureInfo.GetCultureInfo(English ? "en-US" : "ru-RU");

    internal static string T(string russian, string english) => English ? english : russian;
}
