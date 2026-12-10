using System.Globalization;

namespace MoeOchistka.Core;

public static class Format
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>Размер в стиле Проводника Windows (1 КБ = 1024 байта).</summary>
    public static string Size(long bytes)
    {
        double v = bytes;
        if (bytes >= 1L << 30) return string.Format(Ru, "{0:0.0} ГБ", v / (1L << 30));
        if (bytes >= 1L << 20) return string.Format(Ru, "{0:0} МБ", v / (1L << 20));
        if (bytes >= 1L << 10) return string.Format(Ru, "{0:0} КБ", v / (1L << 10));
        return bytes + " Б";
    }
}
