using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using MoeOchistka.Core;

namespace MoeOchistka;

/// <summary>
/// Всё, что трогает реестр и запускает системные средства Windows. Реестр: только раздел текущего пользователя (HKCU),
/// права администратора не нужны. Системные записи (папка Windows) здесь не меняются.
/// </summary>
public static class SystemTools
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRun = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedFolder = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";
    private const string OwnRunName = "Moe_ochistka";
    private const string MenuKey = @"Software\Classes\Directory\shell\MoeOchistkaMap";
    private const string MenuKeyBg = @"Software\Classes\Directory\Background\shell\MoeOchistkaMap";

    public sealed record StartupEntry(string Name, string Command, string Source, bool Enabled, bool CanToggle, bool IsFolder, string FileName);

    private static bool IsSystemCommand(string cmd)
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return cmd.Contains(win, StringComparison.OrdinalIgnoreCase);
    }

    private static bool? ReadApproved(RegistryKey root, string sub, string name)
    {
        try
        {
            using var k = root.OpenSubKey(sub);
            if (k?.GetValue(name) is byte[] b && b.Length > 0) return (b[0] & 1) == 0;
        }
        catch (Exception)
        {
        }

        return null;
    }

    public static List<StartupEntry> ListStartup()
    {
        var res = new List<StartupEntry>();
        void FromRun(RegistryKey hive, RegistryView view, string source)
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive == Registry.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, view);
                using var k = baseKey.OpenSubKey(RunKey);
                if (k == null) return;
                foreach (var name in k.GetValueNames())
                {
                    var cmd = k.GetValue(name)?.ToString() ?? "";
                    var en = ReadApproved(Registry.CurrentUser, ApprovedRun, name) ?? ReadApproved(Registry.LocalMachine, ApprovedRun, name) ?? true;
                    bool can = !IsSystemCommand(cmd) && name != OwnRunName;
                    res.Add(new StartupEntry(name, cmd, source, en, can, false, name));
                }
            }
            catch (Exception)
            {
            }
        }

        FromRun(Registry.CurrentUser, RegistryView.Default, "Пользователь");
        FromRun(Registry.LocalMachine, RegistryView.Registry64, "Все пользователи");
        FromRun(Registry.LocalMachine, RegistryView.Registry32, "Все пользователи (32 бит)");

        foreach (var (dir, src) in new[]
                 {
                     (Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Папка автозагрузки"),
                     (Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "Папка автозагрузки (все)"),
                 })
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    var n = Path.GetFileName(f);
                    if (n.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    var en = ReadApproved(Registry.CurrentUser, ApprovedFolder, n) ?? ReadApproved(Registry.LocalMachine, ApprovedFolder, n) ?? true;
                    res.Add(new StartupEntry(Path.GetFileNameWithoutExtension(n), f, src, en, true, true, n));
                }
            }
            catch (Exception)
            {
            }
        }

        return res.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Включает или выключает запуск через штатный механизм «Диспетчера задач» (StartupApproved). Сами записи не удаляются.</summary>
    public static bool SetStartupEnabled(StartupEntry e, bool enabled)
    {
        if (!e.CanToggle) return false;
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(e.IsFolder ? ApprovedFolder : ApprovedRun);
            var b = new byte[12];
            if (enabled) b[0] = 0x02;
            else
            {
                b[0] = 0x03;
                BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(b, 4);
            }

            k.SetValue(e.FileName, b, RegistryValueKind.Binary);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ---- автозапуск самой программы (значок у часов) ----

    public static bool AutostartOn()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(OwnRunName) != null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static void SetAutostart(bool on)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on)
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe) && !exe.Contains('"')) k.SetValue(OwnRunName, "\"" + exe + "\" --tray");
            }
            else k.DeleteValue(OwnRunName, false);
        }
        catch (Exception)
        {
        }
    }

    // ---- пункт в меню папки ----

    public static bool ContextMenuOn()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(MenuKey);
            return k != null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static void SetContextMenu(bool on)
    {
        try
        {
            if (!on)
            {
                Registry.CurrentUser.DeleteSubKeyTree(MenuKey, false);
                Registry.CurrentUser.DeleteSubKeyTree(MenuKeyBg, false);
                return;
            }

            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe) || exe.Contains('"')) return;
            foreach (var (key, arg) in new[] { (MenuKey, "%1"), (MenuKeyBg, "%V") })
            {
                using var k = Registry.CurrentUser.CreateSubKey(key);
                k.SetValue("", "Что занимает место (Моя очистка)");
                k.SetValue("Icon", "\"" + exe + "\"");
                using var c = k.CreateSubKey("command");
                c.SetValue("", "\"" + exe + "\" --map \"" + arg + "\"");
            }
        }
        catch (Exception)
        {
        }
    }

    // ---- штатные средства Windows ----

    public static void OpenDiskCleanup()
    {
        try
        {
            var exe = Path.Combine(Environment.SystemDirectory, "cleanmgr.exe");
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        }
        catch (Exception)
        {
        }
    }

    public static void OpenStorageSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:storagesense") { UseShellExecute = true });
        }
        catch (Exception)
        {
        }
    }

    public sealed record SystemFolder(string Title, string Path, long? Size);

    /// <summary>Крупные системные папки, которые чистятся только штатной «Очисткой диска». Здесь только размер, ничего не удаляется.</summary>
    public static List<SystemFolder> SystemFolders(CancellationToken ct)
    {
        var drive = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\";
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var list = new[]
        {
            ("Предыдущая установка Windows (Windows.old)", Path.Combine(drive, "Windows.old")),
            ("Файлы обновления Windows ($WINDOWS.~BT)", Path.Combine(drive, "$WINDOWS.~BT")),
            ("Загруженные обновления (SoftwareDistribution)", Path.Combine(win, "SoftwareDistribution", "Download")),
            ("Журналы обслуживания (CBS)", Path.Combine(win, "Logs", "CBS")),
        };
        var res = new List<SystemFolder>();
        foreach (var (t, p) in list)
        {
            if (!Directory.Exists(p)) continue;
            long s = DiskMap.DirSize(p, ct);
            res.Add(new SystemFolder(t, p, s > 0 ? s : null));
        }

        return res;
    }

    // ---- возможные остатки удалённых программ (только список) ----

    private static readonly HashSet<string> KnownFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Packages", "Temp", "Programs", "Publishers", "ConnectedDevicesPlatform", "D3DSCache", "Comms",
        "PeerDistRepub", "Low", "CrashDumps", "VirtualStore", "History", "Application Data", "Moe_ochistka", "SystemApps",
        "Google", "Mozilla", "BraveSoftware", "NVIDIA", "NVIDIA Corporation", "Intel", "AMD", "Adobe", "Packages", "TileDataLayer",
        "Windows", "WindowsApps", "Apple Computer", "Apple", "Discord", "Steam", "Spotify", "Slack", "Zoom", "Teams",
    };

    private static string N(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static HashSet<string> InstalledNames()
    {
        var set = new HashSet<string>();
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var b = RegistryKey.OpenBaseKey(hive, view);
                    using var u = b.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                    if (u == null) continue;
                    foreach (var sn in u.GetSubKeyNames())
                    {
                        using var s = u.OpenSubKey(sn);
                        foreach (var v in new[] { "DisplayName", "Publisher" })
                            if (s?.GetValue(v) is string str && N(str).Length > 2) set.Add(N(str));
                        if (s?.GetValue("InstallLocation") is string loc && loc.Length > 3)
                        {
                            var leaf = N(Path.GetFileName(loc.TrimEnd('\\', '/')));
                            if (leaf.Length > 2) set.Add(leaf);
                        }
                    }
                }
                catch (Exception)
                {
                }
            }

        foreach (var p in Process.GetProcesses())
        {
            try
            {
                var n = N(p.ProcessName);
                if (n.Length > 2) set.Add(n);
            }
            catch (Exception)
            {
            }
        }

        return set;
    }

    public sealed record Leftover(string Name, string Path, long Size, DateTime LastWrite);

    public static List<Leftover> FindLeftovers(CancellationToken ct)
    {
        var installed = InstalledNames();
        var res = new List<Leftover>();
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) })
        {
            try
            {
                foreach (var d in new DirectoryInfo(root).EnumerateDirectories())
                {
                    ct.ThrowIfCancellationRequested();
                    if (d.Attributes.HasFlag(FileAttributes.ReparsePoint) || KnownFolders.Contains(d.Name)) continue;
                    var n = N(d.Name);
                    if (n.Length < 3) continue;
                    if (installed.Any(i => i.Contains(n) || (i.Length >= 4 && n.Contains(i)))) continue;
                    if (DateTime.UtcNow - d.LastWriteTimeUtc < TimeSpan.FromDays(90)) continue;
                    long size = DiskMap.DirSize(d.FullName, ct);
                    if (size >= 20L * 1024 * 1024) res.Add(new Leftover(d.Name, d.FullName, size, d.LastWriteTime));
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

        return res.OrderByDescending(l => l.Size).Take(40).ToList();
    }
}
