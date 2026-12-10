using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace MoeOchistka.Core;

public enum Kind { Junk, Dup, Big }

/// <summary>Delete — удалить файл или папку; Contents — очистить внутри папки; Recycle — в Корзину; EmptyRecycleBin — очистить Корзину.</summary>
public enum Mode { Delete, Contents, Recycle, EmptyRecycleBin }

public sealed class Item
{
    public Item(string path, long size, Mode mode)
    {
        Path = path;
        Size = size;
        Mode = mode;
    }

    public string Path { get; }
    public long Size { get; set; }
    public Mode Mode { get; }
}

public sealed class Group
{
    public Group(string id, string title, string hint, Kind kind, bool safe)
    {
        Id = id;
        Title = title;
        Hint = hint;
        Kind = kind;
        Safe = safe;
    }

    public string Id { get; }
    public string Title { get; }
    public string Hint { get; }
    public Kind Kind { get; }
    public bool Safe { get; }
    public List<Item> Items { get; } = new();
    public long Total => Items.Sum(i => i.Size);
}

public static class Scanner
{
    private const long BigSize = 500L * 1024 * 1024;
    private const long DupMin = 100L * 1024;
    private const long DupMax = 200L * 1024 * 1024;
    private static readonly TimeSpan OldDownloads = TimeSpan.FromDays(90);
    private static readonly TimeSpan OldTemp = TimeSpan.FromDays(1);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct ShQueryRbInfo
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref ShQueryRbInfo info);

    private static long RecycleBinSize()
    {
        try
        {
            var info = new ShQueryRbInfo { cbSize = Marshal.SizeOf<ShQueryRbInfo>() };
            return SHQueryRecycleBin(null, ref info) == 0 ? info.i64Size : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden | FileAttributes.Offline
                           | (FileAttributes)0x400000 /* RecallOnDataAccess (OneDrive) */
                           | (FileAttributes)0x40000 /* RecallOnOpen */,
    };

    public static long DirSize(string dir)
    {
        long s = 0;
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", Walk)) s += f.Length;
        }
        catch (Exception)
        {
        }

        return s;
    }

    /// <summary>Размер папки и самое свежее изменение внутри (время папки само по себе не показывает изменений глубже).</summary>
    private static (long Size, DateTime Newest) DirStats(string dir)
    {
        long s = 0;
        var newest = DateTime.MinValue;
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", Walk))
            {
                s += f.Length;
                if (f.LastWriteTimeUtc > newest) newest = f.LastWriteTimeUtc;
            }
        }
        catch (Exception)
        {
        }

        return (s, newest);
    }

    public static List<Group> Scan(IProgress<int>? progress, CancellationToken ct)
    {
        var temp = new Group("temp", "Временные файлы", "В папке Temp старше суток", Kind.Junk, true);
        var browsers = new Group("browsers", "Кэш браузеров", "Chrome, Edge, Brave, Firefox: восстанавливается сам", Kind.Junk, true);
        var inet = new Group("inet", "Кэш Windows и отчёты о сбоях", "Временные файлы интернета и дампы сбоев", Kind.Junk, true);
        var dev = new Group("dev", "Кэши разработчика", "npm, pip, NuGet, Gradle, Maven, Yarn, pnpm, Cargo: скачаются заново", Kind.Junk, false);
        var recycle = new Group("recycle", "Корзина", "Очистка Корзины необратима: проверьте её", Kind.Junk, false);
        var oldDl = new Group("olddl", "Старые загрузки", "В «Загрузках» дольше 90 дней, уйдут в Корзину", Kind.Junk, false);
        var dup = new Group("dup", "Дубликаты файлов", "Лишние копии, самый старый файл остаётся; уйдут в Корзину", Kind.Dup, false);
        var big = new Group("big", "Большие файлы", "Больше 500 МБ, проверьте вручную; уйдут в Корзину", Kind.Big, false);
        var now = DateTime.UtcNow;
        int count = 0;

        // Temp
        try
        {
            var t = Path.GetTempPath();
            foreach (var e in new DirectoryInfo(t).EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                if (e.Attributes.HasFlag(FileAttributes.ReparsePoint) || e.Attributes.HasFlag(FileAttributes.System) || e.Attributes.HasFlag(FileAttributes.Hidden)) continue;
                if (e is FileInfo f0 && Policy.IsProtectedFile(f0.Name)) continue;
                long size;
                DateTime newest = e.LastWriteTimeUtc;
                if (e is FileInfo fi) size = fi.Length;
                else
                {
                    var st = DirStats(e.FullName);
                    size = st.Size;
                    if (st.Newest > newest) newest = st.Newest;
                }

                if (now - newest < OldTemp) continue;
                if (size > 0) temp.Items.Add(new Item(e.FullName, size, Mode.Delete));
            }
        }
        catch (Exception)
        {
        }

        // Кэш браузеров
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var chromium = new[]
        {
            Path.Combine(local, "Google", "Chrome", "User Data"),
            Path.Combine(local, "Microsoft", "Edge", "User Data"),
            Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data"),
        };
        foreach (var ud in chromium)
        {
            try
            {
                if (!Directory.Exists(ud)) continue;
                foreach (var prof in Directory.EnumerateDirectories(ud))
                {
                    var name = Path.GetFileName(prof);
                    if (name != "Default" && !name.StartsWith("Profile ", StringComparison.Ordinal)) continue;
                    foreach (var sub in new[] { "Cache", "Code Cache", "GPUCache" })
                    {
                        var p = Path.Combine(prof, sub);
                        if (!Directory.Exists(p)) continue;
                        long s = DirSize(p);
                        if (s > 0) browsers.Items.Add(new Item(p, s, Mode.Contents));
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        try
        {
            var ff = Path.Combine(local, "Mozilla", "Firefox", "Profiles");
            if (Directory.Exists(ff))
            {
                foreach (var prof in Directory.EnumerateDirectories(ff))
                {
                    var p = Path.Combine(prof, "cache2");
                    if (!Directory.Exists(p)) continue;
                    long s = DirSize(p);
                    if (s > 0) browsers.Items.Add(new Item(p, s, Mode.Contents));
                }
            }
        }
        catch (Exception)
        {
        }

        // Кэш Windows и отчёты о сбоях
        try
        {
            var inetDir = Path.Combine(local, "Microsoft", "Windows", "INetCache");
            if (Directory.Exists(inetDir))
            {
                foreach (var e in new DirectoryInfo(inetDir).EnumerateFileSystemInfos())
                {
                    if (e.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (e.Name.Equals("Content.Outlook", StringComparison.OrdinalIgnoreCase)) continue; // вложения Outlook не трогаем
                    long size = e is FileInfo fi ? fi.Length : DirSize(e.FullName);
                    if (size > 0) inet.Items.Add(new Item(e.FullName, size, Mode.Delete));
                }
            }

            var dumps = Path.Combine(local, "CrashDumps");
            if (Directory.Exists(dumps))
            {
                foreach (var f in new DirectoryInfo(dumps).EnumerateFiles())
                    if (!f.Attributes.HasFlag(FileAttributes.ReparsePoint)) inet.Items.Add(new Item(f.FullName, f.Length, Mode.Delete));
            }
        }
        catch (Exception)
        {
        }

        // Кэши разработчика
        foreach (var d in Policy.DevCachePaths())
        {
            try
            {
                if (!Directory.Exists(d)) continue;
                ct.ThrowIfCancellationRequested();
                long s = DirSize(d);
                if (s > 0) dev.Items.Add(new Item(d, s, Mode.Contents));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
            }
        }

        // Корзина
        long rb = RecycleBinSize();
        if (rb > 0) recycle.Items.Add(new Item("::recycle", rb, Mode.EmptyRecycleBin));

        // Папки пользователя
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloads = Path.Combine(profile, "Downloads");
        var roots = new[]
        {
            downloads,
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        }.Where(r => !string.IsNullOrEmpty(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var cands = new List<FileInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            try
            {
                foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", Walk))
                {
                    ct.ThrowIfCancellationRequested();
                    if (Policy.IsProtectedFile(f.Name)) continue;
                    if (!seen.Add(f.FullName)) continue;
                    if (++count % 500 == 0) progress?.Report(count);
                    long len = f.Length;
                    if (len >= BigSize) big.Items.Add(new Item(f.FullName, len, Mode.Recycle));
                    if (Policy.IsUnder(f.FullName, downloads) && now - f.LastWriteTimeUtc > OldDownloads)
                        oldDl.Items.Add(new Item(f.FullName, len, Mode.Recycle));
                    if (len >= DupMin && len <= DupMax) cands.Add(f);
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

        // Дубликаты
        long hashed = 0;
        foreach (var bySize in cands.GroupBy(f => f.Length).Where(g => g.Count() > 1))
        {
            ct.ThrowIfCancellationRequested();
            if (hashed > 5L * 1024 * 1024 * 1024) break;
            var byHash = new Dictionary<string, List<FileInfo>>();
            var quick = new Dictionary<string, List<FileInfo>>();
            foreach (var f in bySize)
            {
                var q = QuickHash(f.FullName);
                if (q == null) continue;
                if (!quick.TryGetValue(q, out var ql)) quick[q] = ql = new List<FileInfo>();
                ql.Add(f);
            }

            foreach (var f in quick.Values.Where(l => l.Count > 1).SelectMany(l => l))
            {
                ct.ThrowIfCancellationRequested();
                var h = Hash(f.FullName);
                if (h == null) continue;
                hashed += f.Length;
                if (!byHash.TryGetValue(h, out var l)) byHash[h] = l = new List<FileInfo>();
                l.Add(f);
            }

            foreach (var g in byHash.Values.Where(l => l.Count > 1))
            {
                var ordered = g.OrderBy(f => f.CreationTimeUtc).ThenBy(f => f.FullName.Length).ToList();
                foreach (var f in ordered.Skip(1)) dup.Items.Add(new Item(f.FullName, f.Length, Mode.Recycle));
            }
        }

        big.Items.Sort((a, b) => b.Size.CompareTo(a.Size));
        if (big.Items.Count > 60) big.Items.RemoveRange(60, big.Items.Count - 60);
        return new[] { temp, browsers, inet, dev, recycle, oldDl, dup, big }.Where(g => g.Items.Count > 0).ToList();
    }

    /// <summary>Быстрый отсев: хеш первых 64 КБ. Полный хеш считается только для совпавших.</summary>
    private static string? QuickHash(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buf = new byte[64 * 1024];
            int n = fs.Read(buf, 0, buf.Length);
            return Convert.ToHexString(SHA256.HashData(buf.AsSpan(0, n)));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? Hash(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Convert.ToHexString(SHA256.HashData(fs));
        }
        catch (Exception)
        {
            return null;
        }
    }
}
