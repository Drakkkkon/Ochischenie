using System.Runtime.InteropServices;
using Microsoft.VisualBasic.FileIO;

namespace MoeOchistka.Core;

public sealed record CleanResult(int Count, long Bytes, HashSet<string> Gone, int Skipped);

public static class Cleaner
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);

    private const uint NoConfirmation = 0x1, NoProgressUi = 0x2, NoSound = 0x4;

    private static bool IsSystemOrHidden(string path)
    {
        try
        {
            var a = File.GetAttributes(path);
            return a.HasFlag(FileAttributes.System) || (a.HasFlag(FileAttributes.Hidden) && !a.HasFlag(FileAttributes.Directory));
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static bool IsLink(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>Есть ли ссылка (junction/symlink) среди папок между разрешённым корнем и объектом: тогда путь может вести в другое место.</summary>
    private static bool LinkInChain(string path, IReadOnlyList<Root> allowed)
    {
        var full = Policy.Norm(path);
        var root = allowed.Where(r => Policy.IsUnder(full, r.Path)).OrderByDescending(r => r.Path.Length).FirstOrDefault();
        if (root == null) return true;
        var stop = Policy.Norm(root.Path);
        var dir = Path.GetDirectoryName(full);
        while (!string.IsNullOrEmpty(dir) && dir.Length > stop.Length)
        {
            try
            {
                if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint)) return true;
            }
            catch (Exception)
            {
                return true;
            }

            dir = Path.GetDirectoryName(dir);
        }

        return false;
    }

    /// <summary>Удаляет без перехода по ссылкам (ссылка удаляется сама, а не то, на что она указывает).</summary>
    private static void DeleteTree(string path)
    {
        try
        {
            var attr = File.GetAttributes(path);
            if (attr.HasFlag(FileAttributes.System)) return;
            if (attr.HasFlag(FileAttributes.ReparsePoint))
            {
                if (attr.HasFlag(FileAttributes.Directory)) Directory.Delete(path, false);
                else File.Delete(path);
                return;
            }

            if (attr.HasFlag(FileAttributes.Directory))
            {
                foreach (var c in Directory.EnumerateFileSystemEntries(path)) DeleteTree(c);
                Directory.Delete(path, false);
            }
            else
            {
                if (attr.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        catch (Exception)
        {
            // занятые файлы пропускаем
        }
    }

    /// <summary>Перезаписывает файл случайными данными один раз и удаляет. На SSD и облачных дисках это не гарантирует стирание.</summary>
    public static void Wipe(string path)
    {
        var attr = File.GetAttributes(path);
        if (attr.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(path, FileAttributes.Normal);
        long len = new FileInfo(path).Length;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            var buf = new byte[1024 * 1024];
            long left = len;
            while (left > 0)
            {
                System.Security.Cryptography.RandomNumberGenerator.Fill(buf);
                int n = (int)Math.Min(buf.Length, left);
                fs.Write(buf, 0, n);
                left -= n;
            }

            fs.Flush(true);
        }

        File.Delete(path);
    }

    public static CleanResult Run(IEnumerable<Item> items, IReadOnlyList<Root> allowed, IReadOnlyList<string> forbidden, IProgress<(int Done, int Total, string Current)>? progress = null, bool wipe = false)
    {
        var list = items.ToList();
        int idx = 0;
        int n = 0, skipped = 0;
        long bytes = 0;
        var gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in list)
        {
            progress?.Report((idx++, list.Count, it.Path));
            if (it.Mode == Mode.EmptyRecycleBin)
            {
                try
                {
                    if (SHEmptyRecycleBin(IntPtr.Zero, null, NoConfirmation | NoProgressUi | NoSound) == 0)
                    {
                        n++;
                        bytes += it.Size;
                        gone.Add(it.Path);
                    }
                    else skipped++;
                }
                catch (Exception)
                {
                    skipped++;
                }

                continue;
            }

            if (!Policy.CanDelete(it.Path, allowed, forbidden) || IsLink(it.Path) || LinkInChain(it.Path, allowed) || IsSystemOrHidden(it.Path))
            {
                skipped++;
                continue;
            }

            try
            {
                switch (it.Mode)
                {
                    case Mode.Recycle when wipe && File.Exists(it.Path):
                        Wipe(it.Path);
                        break;
                    case Mode.Recycle:
                        if (File.Exists(it.Path))
                            FileSystem.DeleteFile(it.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                        else if (Directory.Exists(it.Path))
                            FileSystem.DeleteDirectory(it.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                        break;
                    case Mode.Contents:
                        if (Directory.Exists(it.Path))
                            foreach (var c in Directory.EnumerateFileSystemEntries(it.Path)) DeleteTree(c);
                        break;
                    default:
                        DeleteTree(it.Path);
                        break;
                }

                if (it.Mode == Mode.Contents || !(File.Exists(it.Path) || Directory.Exists(it.Path)))
                {
                    n++;
                    bytes += it.Size;
                    gone.Add(it.Path);
                }
                else skipped++;
            }
            catch (Exception)
            {
                skipped++;
            }
        }

        return new CleanResult(n, bytes, gone, skipped);
    }
}
