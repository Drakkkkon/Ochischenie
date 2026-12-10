using System.Text.RegularExpressions;

namespace MoeOchistka.Core;

/// <summary>Запись об установленной программе из раздела «Установка и удаление программ» (только чтение).</summary>
public sealed record ProgramEntry(
    string Id, string Name, string Version, string Publisher, string? InstallLocation, string? DisplayIcon,
    string? UninstallString, long? EstimatedBytes, string? InstallDate, bool SystemComponent, bool NoRemove,
    string? ParentKey, string? ReleaseType, string Source);

public enum ProgramClass
{
    /// <summary>Можно предложить удалить (через штатный деинсталлятор и только с согласия).</summary>
    Removable,

    /// <summary>Показывается, но удалять нельзя: системная часть, драйвер, библиотека и т. п.</summary>
    Protected,

    /// <summary>Не показывается вовсе (обновления, системные компоненты).</summary>
    Hidden,
}

public sealed record ProgramVerdict(ProgramClass Class, string Reason);

public sealed record UninstallCommand(string File, string Arguments);

/// <summary>Правила для раздела «Программы». Чистая логика, проверяется тестами. Сама программа ничего не удаляет: только запускает штатный деинсталлятор.</summary>
public static class ProgramRules
{
    private const StringComparison Ci = StringComparison.OrdinalIgnoreCase;

    private static readonly string[] ProtectedWords =
    {
        "visual c++", "redistributable", ".net", "webview2", "windows driver", "driver", "драйвер", "chipset",
        "firmware", "microsoft update health", "windows subsystem", "microsoft edge", "directx", "vulkan runtime",
        "windows software development kit", "windows sdk",
    };

    private static readonly string[] UpdateTypes =
    {
        "security update", "update rollup", "hotfix", "service pack", "update", "critical update",
    };

    private static readonly Regex GuidRe = new(@"\{[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\}", RegexOptions.Compiled);
    private static readonly Regex UpdateName = new(@"^(KB\d{6,}|Security Update for|Update for|Hotfix for|Обновление для)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static ProgramVerdict Classify(ProgramEntry e, string windowsDir)
    {
        if (string.IsNullOrWhiteSpace(e.Name)) return new(ProgramClass.Hidden, "без названия");
        if (e.SystemComponent) return new(ProgramClass.Hidden, "системный компонент");
        if (!string.IsNullOrEmpty(e.ParentKey)) return new(ProgramClass.Hidden, "обновление другой программы");
        if (!string.IsNullOrEmpty(e.ReleaseType) && UpdateTypes.Contains(e.ReleaseType!.Trim(), StringComparer.OrdinalIgnoreCase))
            return new(ProgramClass.Hidden, "обновление");
        if (UpdateName.IsMatch(e.Name)) return new(ProgramClass.Hidden, "обновление");

        if (e.NoRemove) return new(ProgramClass.Protected, "установщик запрещает удаление");
        foreach (var w in ProtectedWords)
            if (e.Name.Contains(w, Ci)) return new(ProgramClass.Protected, "системная библиотека, драйвер или компонент Windows");
        if (e.Publisher.Contains("Microsoft", Ci) && e.Name.StartsWith("Windows ", Ci))
            return new(ProgramClass.Protected, "компонент Windows");
        if (!string.IsNullOrWhiteSpace(windowsDir) && e.InstallLocation != null && IsUnderDir(e.InstallLocation, windowsDir))
            return new(ProgramClass.Protected, "установлено в папку Windows");

        var cmd = ParseUninstall(e.UninstallString, windowsDir);
        if (cmd == null) return new(ProgramClass.Protected, "нет безопасного штатного деинсталлятора");
        if (!IsMsi(cmd) && !string.IsNullOrWhiteSpace(windowsDir) && IsUnderDir(cmd.File, windowsDir))
            return new(ProgramClass.Protected, "деинсталлятор — часть Windows");
        return new(ProgramClass.Removable, "");
    }

    private static bool IsMsi(UninstallCommand c) => Path.GetFileName(c.File).Equals("msiexec.exe", Ci);

    private static bool IsUnderDir(string path, string dir)
    {
        try
        {
            var p = Path.GetFullPath(path.Trim().Trim('"'));
            var d = Path.GetFullPath(dir).TrimEnd('\\', '/');
            return p.Equals(d, Ci) || p.StartsWith(d + Path.DirectorySeparatorChar, Ci) || p.StartsWith(d + "\\", Ci);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Разбирает строку удаления из реестра в «файл + аргументы» без участия командной оболочки.
    /// Для Windows Installer принимается только вид «msiexec /I или /X {GUID}», он приводится к «/x {GUID}».
    /// </summary>
    public static UninstallCommand? ParseUninstall(string? raw, string windowsDir)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var cmd = Environment.ExpandEnvironmentVariables(raw.Trim());
        string file, args;
        if (cmd[0] == '"')
        {
            int q = cmd.IndexOf('"', 1);
            if (q < 0) return null;
            file = cmd.Substring(1, q - 1);
            args = cmd.Substring(q + 1).Trim();
        }
        else
        {
            int ix = cmd.IndexOf(".exe", Ci);
            if (ix < 0) return null;
            file = cmd.Substring(0, ix + 4);
            args = cmd.Substring(ix + 4).Trim();
        }

        if (file.Length == 0 || file.IndexOfAny(new[] { '<', '>', '|', '\n', '\r', '\0' }) >= 0) return null;
        if (!file.EndsWith(".exe", Ci)) return null;
        var name = Path.GetFileName(file.Replace('\\', '/'));
        if (name.Equals("msiexec.exe", Ci))
        {
            var m = Regex.Match(args, @"^/[IiXx]\s*(\{[^}]+\})\s*$");
            if (!m.Success || !GuidRe.IsMatch(m.Groups[1].Value)) return null;
            var sys = string.IsNullOrWhiteSpace(windowsDir) ? "msiexec.exe" : Path.Combine(windowsDir, "System32", "msiexec.exe");
            return new UninstallCommand(sys, "/x " + m.Groups[1].Value);
        }

        if (name.Equals("cmd.exe", Ci) || name.Equals("powershell.exe", Ci) || name.Equals("pwsh.exe", Ci) ||
            name.Equals("wscript.exe", Ci) || name.Equals("cscript.exe", Ci) || name.Equals("mshta.exe", Ci) ||
            name.Equals("rundll32.exe", Ci) || name.Equals("regsvr32.exe", Ci))
            return null; // универсальные интерпретаторы как деинсталлятор не принимаются

        return new UninstallCommand(file, args);
    }

    private static string Norm(string p) => Policy.Norm(p);

    /// <summary>
    /// Папка установки для подсчёта реального размера. Берётся InstallLocation; если его нет, то папка файла значка или деинсталлятора,
    /// но только внутри Program Files / LocalAppData\Programs и не сам корень. Слишком общие папки (диск, Windows, профиль) не принимаются.
    /// </summary>
    public static string? InstallDir(ProgramEntry e, IReadOnlyList<string> tooBroad, IReadOnlyList<string> installRoots, Func<string, bool> dirExists)
    {
        bool Broad(string full)
        {
            if (full.Length <= 3) return true;
            foreach (var b in tooBroad)
            {
                if (string.IsNullOrWhiteSpace(b)) continue;
                try
                {
                    if (Norm(full).Equals(Norm(b), Ci)) return true;
                }
                catch (Exception)
                {
                }
            }

            return false;
        }

        string? Clean(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = Environment.ExpandEnvironmentVariables(s.Trim().Trim('"'));
            try
            {
                if (s.StartsWith(@"\\", StringComparison.Ordinal)) return null;
                return Norm(s);
            }
            catch (Exception)
            {
                return null;
            }
        }

        var loc = Clean(e.InstallLocation);
        if (loc != null && !Broad(loc) && dirExists(loc)) return loc;

        foreach (var src in new[] { e.DisplayIcon, e.UninstallString })
        {
            var s = src;
            if (string.IsNullOrWhiteSpace(s)) continue;
            s = s.Trim();
            string? exe = null;
            if (s[0] == '"')
            {
                int q = s.IndexOf('"', 1);
                if (q > 1) exe = s.Substring(1, q - 1);
            }
            else
            {
                int ix = s.IndexOf(".exe", Ci);
                if (ix >= 0) exe = s.Substring(0, ix + 4);
                else
                {
                    int c = s.LastIndexOf(',');
                    exe = c > 0 ? s.Substring(0, c) : s;
                }
            }

            var full = Clean(exe);
            if (full == null || Path.GetFileName(full).Equals("msiexec.exe", Ci)) continue;
            var dir = Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(dir) || Broad(dir) || !dirExists(dir)) continue;
            foreach (var r in installRoots)
            {
                if (string.IsNullOrWhiteSpace(r)) continue;
                if (Policy.IsUnder(Norm(dir), r)) return Norm(dir);
            }
        }

        return null;
    }

    /// <summary>Размер всех файлов папки установки (ссылки не открываются).</summary>
    public static long FolderSize(string dir, CancellationToken ct) => DiskMap.DirSize(dir, ct);
}
