namespace MoeOchistka.Core;

/// <summary>Один сектор круговой диаграммы карты диска.</summary>
public sealed record Slice(string Name, MapNode? Node, long Size, int Count, double Percent, double StartDeg, double SweepDeg, int ColorIndex)
{
    public bool IsOther => Node == null;
}

/// <summary>Раскладка круговой диаграммы: крупнейшие объекты по отдельности, мелкие вместе в «Прочее». Чистая логика, проверяется тестами.</summary>
public static class Donut
{
    public const double MaxSweep = 359.9;

    public static List<Slice> Build(IReadOnlyList<MapNode> nodes, int maxSlices = 10)
    {
        var list = nodes.Where(n => n.Size > 0).OrderByDescending(n => n.Size).ToList();
        var res = new List<Slice>();
        long total = list.Sum(n => n.Size);
        if (total <= 0 || maxSlices < 1) return res;
        var top = list.Take(maxSlices).ToList();
        var rest = list.Skip(maxSlices).ToList();
        double start = 0;
        for (int i = 0; i < top.Count; i++)
        {
            double sweep = Math.Min(MaxSweep, 360.0 * top[i].Size / total);
            res.Add(new Slice(top[i].Name, top[i], top[i].Size, 1, 100.0 * top[i].Size / total, start, sweep, i));
            start += sweep;
        }

        if (rest.Count > 0)
        {
            long r = rest.Sum(n => n.Size);
            double sweep = Math.Min(MaxSweep, 360.0 * r / total);
            res.Add(new Slice("Прочее", null, r, rest.Count, 100.0 * r / total, start, sweep, -1));
        }

        return res;
    }
}

/// <summary>Короткие пояснения «что это такое» для частых папок и типов файлов Windows.</summary>
public static class FolderHints
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AppData"] = "Данные программ пользователя: настройки, кэши, профили браузеров. Вручную лучше не чистить.",
        ["Local"] = "Локальные данные программ (кэши, временные файлы). Часть можно чистить во вкладке «Мусор».",
        ["LocalLow"] = "Данные программ с ограниченными правами (например, игры и браузерные компоненты).",
        ["Roaming"] = "Настройки программ, которые следуют за учётной записью.",
        ["Temp"] = "Временные файлы. Безопасно чистятся во вкладке «Мусор».",
        ["Downloads"] = "Загрузки: часто остаются старые установщики и архивы.",
        ["Документы"] = "Ваши документы.",
        ["Documents"] = "Ваши документы.",
        ["Desktop"] = "Рабочий стол.",
        ["Pictures"] = "Изображения.",
        ["Videos"] = "Видео.",
        ["Music"] = "Музыка.",
        ["OneDrive"] = "Папка синхронизации OneDrive: часть файлов может лежать только в облаке.",
        ["Windows"] = "Система Windows. Не трогать.",
        ["Windows.old"] = "Остатки прежней Windows после обновления. Чистится штатной «Очисткой диска».",
        ["Program Files"] = "Установленные программы. Удаляйте их через раздел «Программы».",
        ["Program Files (x86)"] = "Установленные 32-битные программы. Удаляйте через раздел «Программы».",
        ["ProgramData"] = "Общие данные программ и системы.",
        ["Users"] = "Профили пользователей.",
        ["System Volume Information"] = "Точки восстановления и теневые копии. Управляется Windows.",
        ["$Recycle.Bin"] = "Корзина.",
        ["Recovery"] = "Среда восстановления Windows. Не трогать.",
        ["WindowsApps"] = "Приложения из Microsoft Store. Управляется Windows.",
        ["Packages"] = "Данные приложений из Microsoft Store.",
        ["node_modules"] = "Библиотеки проектов JavaScript: восстанавливаются командой npm install.",
        [".gradle"] = "Кэш сборки Gradle (Android и Java): скачивается заново при сборке.",
        [".nuget"] = "Кэш пакетов NuGet (.NET): скачивается заново при сборке.",
        [".cache"] = "Кэш инструментов разработчика.",
        ["steamapps"] = "Игры Steam. Удаляйте через Steam, чтобы он не скачивал их заново.",
        ["Steam"] = "Клиент Steam и его игры.",
        ["Google"] = "Данные программ Google (Chrome, Диск и др.).",
        ["Microsoft"] = "Данные программ Microsoft.",
        ["pagefile.sys"] = "Файл подкачки (виртуальная память). Управляется Windows.",
        ["hiberfil.sys"] = "Файл гибернации. Размером управляет Windows.",
        ["swapfile.sys"] = "Файл подкачки для приложений из Store. Управляется Windows.",
    };

    private static readonly Dictionary<string, string> Exts = new(StringComparer.OrdinalIgnoreCase)
    {
        [".iso"] = "Образ диска.",
        [".zip"] = "Архив.",
        [".rar"] = "Архив.",
        [".7z"] = "Архив.",
        [".mp4"] = "Видео.",
        [".mkv"] = "Видео.",
        [".avi"] = "Видео.",
        [".mov"] = "Видео.",
        [".vhd"] = "Виртуальный диск.",
        [".vhdx"] = "Виртуальный диск.",
        [".vmdk"] = "Виртуальный диск.",
        [".apk"] = "Установочный файл Android.",
        [".msi"] = "Установщик программы.",
        [".exe"] = "Программа или установщик.",
        [".pst"] = "Почтовый архив Outlook.",
        [".ost"] = "Кэш почты Outlook.",
    };

    public static string? Describe(string name, bool isDir)
    {
        if (Names.TryGetValue(name, out var s)) return s;
        if (!isDir && Exts.TryGetValue(System.IO.Path.GetExtension(name), out var e)) return e;
        return null;
    }
}
