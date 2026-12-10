using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using MoeOchistka.Core;

namespace MoeOchistka;

/// <summary>
/// Список установленных программ и запуск штатного деинсталлятора. Реестр здесь только читается (разделы Uninstall),
/// программа сама ничего не стирает: удаление делает деинсталлятор самой программы, и только после согласия пользователя.
/// </summary>
public static class Programs
{
    private const string Key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private static readonly (RegistryHive Hive, RegistryView View, string Source)[] Hives =
    {
        (RegistryHive.LocalMachine, RegistryView.Registry64, "Все пользователи"),
        (RegistryHive.LocalMachine, RegistryView.Registry32, "Все пользователи (32 бит)"),
        (RegistryHive.CurrentUser, RegistryView.Default, "Текущий пользователь"),
    };

    public sealed class Item
    {
        public required ProgramEntry Entry { get; init; }
        public required ProgramVerdict Verdict { get; init; }
        public string? Dir { get; set; }
        public long? Size { get; set; }
        public bool Exact { get; set; }
        public bool SizeDone { get; set; }
        public bool Removable => Verdict.Class == ProgramClass.Removable;
    }

    private static string? Str(RegistryKey k, string name) => k.GetValue(name) as string;

    private static bool Dword(RegistryKey k, string name) => k.GetValue(name) is int i && i == 1;

    public static (List<Item> Items, int Hidden) Read()
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var items = new List<Item>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int hidden = 0;
        var broad = TooBroad();
        var roots = InstallRoots();
        foreach (var (hive, view, source) in Hives)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var root = baseKey.OpenSubKey(Key);
                if (root == null) continue;
                foreach (var sub in root.GetSubKeyNames())
                {
                    try
                    {
                        using var k = root.OpenSubKey(sub);
                        if (k == null) continue;
                        long? est = k.GetValue("EstimatedSize") is int kb && kb > 0 ? kb * 1024L : null;
                        var e = new ProgramEntry(
                            $"{(int)hive}|{(int)view}|{sub}", (Str(k, "DisplayName") ?? "").Trim(), Str(k, "DisplayVersion") ?? "",
                            Str(k, "Publisher") ?? "", Str(k, "InstallLocation"), Str(k, "DisplayIcon"), Str(k, "UninstallString"),
                            est, Str(k, "InstallDate"), Dword(k, "SystemComponent"), Dword(k, "NoRemove"),
                            Str(k, "ParentKeyName") ?? Str(k, "ParentDisplayName"), Str(k, "ReleaseType"), source);
                        var verdict = ProgramRules.Classify(e, win);
                        if (verdict.Class == ProgramClass.Hidden)
                        {
                            hidden++;
                            continue;
                        }

                        if (!seen.Add(e.Name + "|" + e.Version + "|" + e.Publisher)) continue;
                        items.Add(new Item
                        {
                            Entry = e,
                            Verdict = verdict,
                            Dir = ProgramRules.InstallDir(e, broad, roots, Directory.Exists),
                        });
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        return (items, hidden);
    }

    private static List<string> TooBroad()
    {
        string P(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var local = P(Environment.SpecialFolder.LocalApplicationData);
        return new List<string>
        {
            P(Environment.SpecialFolder.Windows), P(Environment.SpecialFolder.System), P(Environment.SpecialFolder.ProgramFiles),
            P(Environment.SpecialFolder.ProgramFilesX86), P(Environment.SpecialFolder.CommonApplicationData),
            P(Environment.SpecialFolder.UserProfile), local, P(Environment.SpecialFolder.ApplicationData),
            Path.Combine(local, "Programs"), P(Environment.SpecialFolder.DesktopDirectory), P(Environment.SpecialFolder.MyDocuments),
            Path.Combine(P(Environment.SpecialFolder.UserProfile), "Downloads"),
        };
    }

    private static List<string> InstallRoots() => new()
    {
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
    };

    /// <summary>Считает реальный размер папок установки (файлы на диске), а где папка неизвестна, берёт оценку установщика.</summary>
    public static void ComputeSizes(IReadOnlyList<Item> items, Action<Item> onDone, CancellationToken ct)
    {
        try
        {
            Parallel.ForEach(items, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, it =>
            {
                long? size = null;
                bool exact = false;
                if (it.Dir != null)
                {
                    try
                    {
                        var s = ProgramRules.FolderSize(it.Dir, ct);
                        if (s > 0)
                        {
                            size = s;
                            exact = true;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                    }
                }

                if (size == null && it.Entry.EstimatedBytes > 0) size = it.Entry.EstimatedBytes;
                it.Size = size;
                it.Exact = exact;
                it.SizeDone = true;
                onDone(it);
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (AggregateException)
        {
        }
    }

    private static RegistryKey? OpenEntry(ProgramEntry e)
    {
        var p = e.Id.Split('|', 3);
        if (p.Length != 3 || !int.TryParse(p[0], out var h) || !int.TryParse(p[1], out var v)) return null;
        using var baseKey = RegistryKey.OpenBaseKey((RegistryHive)h, (RegistryView)v);
        return baseKey.OpenSubKey(Key + "\\" + p[2]);
    }

    public static bool StillInstalled(ProgramEntry e)
    {
        try
        {
            using var k = OpenEntry(e);
            return k != null;
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>
    /// Запускает штатный деинсталлятор (с его окном, не тихо). Перед запуском правила проверяются заново.
    /// Возвращает null при успехе, иначе текст ошибки.
    /// </summary>
    public static string? Launch(Item it)
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (ProgramRules.Classify(it.Entry, win).Class != ProgramClass.Removable) return "Эту программу удалять нельзя.";
        string? uninstall;
        try
        {
            using var k = OpenEntry(it.Entry);
            if (k == null) return "Программа уже удалена.";
            uninstall = k.GetValue("UninstallString") as string;
        }
        catch (Exception)
        {
            return "Не удалось прочитать данные программы.";
        }

        var cmd = ProgramRules.ParseUninstall(uninstall, win);
        if (cmd == null) return "У программы нет безопасного штатного деинсталлятора.";
        if (!File.Exists(cmd.File)) return "Файл деинсталлятора не найден: " + cmd.File;
        try
        {
            var psi = new ProcessStartInfo(cmd.File, cmd.Arguments) { UseShellExecute = true };
            var dir = Path.GetDirectoryName(cmd.File);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) psi.WorkingDirectory = dir;
            Process.Start(psi);
            return null;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            return "Запуск отменён в окне контроля учётных записей.";
        }
        catch (Exception)
        {
            return "Не удалось запустить деинсталлятор.";
        }
    }
}
