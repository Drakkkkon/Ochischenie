using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace MoeOchistka.Core.Cloud;

public sealed record LocalFile(string Rel, string FullPath, long Size);

public sealed record RemoteFile(string Rel, string Id, long? Size, string? Md5, bool Native);

public sealed class CompareResult
{
    /// <summary>Файл есть на Диске и совпадает (размер и MD5).</summary>
    public List<LocalFile> Same { get; } = new();

    /// <summary>Файла нет на Диске.</summary>
    public List<LocalFile> Missing { get; } = new();

    /// <summary>Файл с таким именем есть, но содержимое другое.</summary>
    public List<(LocalFile Local, RemoteFile Remote)> Different { get; } = new();

    /// <summary>Есть на Диске, но нет на компьютере (включая документы Google).</summary>
    public List<RemoteFile> CloudOnly { get; } = new();
}

public sealed record LocalScan(List<LocalFile> Files, int Skipped);

/// <summary>Правила и сверка для выгрузки на Google Диск. Чистая логика, проверяется тестами. Ничего не удаляет и не заменяет.</summary>
public static partial class CloudRules
{
    public const string ScopeFull = "https://www.googleapis.com/auth/drive";
    public const string ScopeFile = "https://www.googleapis.com/auth/drive.file";
    public const string FolderMime = "application/vnd.google-apps.folder";
    private const StringComparison Ci = StringComparison.OrdinalIgnoreCase;

    private static readonly Regex IdRe = new(@"^[A-Za-z0-9_-]{10,100}$", RegexOptions.Compiled);

    public static bool IsValidId(string? id) => id != null && IdRe.IsMatch(id);

    /// <summary>Достаёт идентификатор папки из ссылки Google Диска или из самого идентификатора. «root» не принимается: выгружать можно только в отдельную папку.</summary>
    public static string? ParseFolderId(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var s = input.Trim();
        if (IsValidId(s)) return s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return null;
        if (!u.Host.Equals("drive.google.com", Ci)) return null;
        var m = Regex.Match(u.AbsolutePath, @"/folders/([A-Za-z0-9_-]+)");
        if (m.Success && IsValidId(m.Groups[1].Value)) return m.Groups[1].Value;
        var q = Regex.Match(u.Query, @"[?&]id=([A-Za-z0-9_-]+)");
        if (q.Success && IsValidId(q.Groups[1].Value)) return q.Groups[1].Value;
        return null;
    }

    public static string FolderUrl(string id) => "https://drive.google.com/drive/folders/" + id;

    // ---------- какие папки и файлы можно выгружать ----------

    public static (List<string> Exact, List<string> Trees) ForbiddenLocal()
    {
        string P(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var profile = P(Environment.SpecialFolder.UserProfile);
        var exact = new List<string> { profile };
        var trees = new List<string>
        {
            P(Environment.SpecialFolder.Windows), P(Environment.SpecialFolder.ProgramFiles), P(Environment.SpecialFolder.ProgramFilesX86),
            P(Environment.SpecialFolder.CommonApplicationData), P(Environment.SpecialFolder.LocalApplicationData),
            P(Environment.SpecialFolder.ApplicationData), P(Environment.SpecialFolder.System),
        };
        if (!string.IsNullOrEmpty(profile))
            foreach (var s in new[] { "AppData", ".ssh", ".aws", ".gnupg", ".kube", ".docker", ".azure" })
                trees.Add(Path.Combine(profile, s));
        var root = Path.GetPathRoot(P(Environment.SpecialFolder.Windows)) ?? "C:\\";
        trees.Add(Path.Combine(root, "System Volume Information"));
        trees.Add(Path.Combine(root, "$Recycle.Bin"));
        exact.RemoveAll(string.IsNullOrEmpty);
        trees.RemoveAll(string.IsNullOrEmpty);
        return (exact, trees);
    }

    /// <summary>Почему папку нельзя выгружать (null, если можно). Блокируются системные папки, профиль целиком, AppData и ключи.</summary>
    public static string? LocalFolderProblem(string path, IReadOnlyList<string>? exact = null, IReadOnlyList<string>? trees = null)
    {
        if (exact == null || trees == null)
        {
            var d = ForbiddenLocal();
            exact ??= d.Exact;
            trees ??= d.Trees;
        }

        string full;
        try
        {
            if (string.IsNullOrWhiteSpace(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return "Сетевые и пустые пути не поддерживаются.";
            full = Policy.Norm(path);
        }
        catch (Exception)
        {
            return "Некорректный путь.";
        }

        if (full.Length <= 3) return "Корень диска выгружать нельзя: выберите папку.";
        foreach (var e in exact)
            if (Policy.Norm(e).Equals(full, Ci)) return "Папку пользователя целиком выгружать нельзя: в ней настройки и данные программ. Выберите конкретную папку (Документы, Изображения и т. п.).";
        foreach (var t in trees)
        {
            var n = Policy.Norm(t);
            if (full.Equals(n, Ci) || Policy.IsUnder(full, n)) return "Системные папки, AppData и папки с ключами выгружать нельзя.";
        }

        return null;
    }

    private static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase) { "desktop.ini", "Thumbs.db", ".DS_Store" };
    private static readonly HashSet<string> SkipExt = new(StringComparer.OrdinalIgnoreCase) { ".tmp", ".temp", ".crdownload", ".part", ".partial", ".download", ".lock" };

    /// <summary>Временные, скрытые, системные файлы и ссылки не выгружаются.</summary>
    public static bool ShouldSkip(string name, FileAttributes attrs)
    {
        const FileAttributes bad = FileAttributes.System | FileAttributes.ReparsePoint | FileAttributes.Temporary | FileAttributes.Offline | FileAttributes.Hidden;
        if ((attrs & bad) != 0) return true;
        if (name.StartsWith("~$", StringComparison.Ordinal)) return true;
        return SkipNames.Contains(name) || SkipExt.Contains(Path.GetExtension(name));
    }

    public static string RelKey(string rel) => rel.Replace('\\', '/').Trim('/');

    public static LocalScan EnumerateLocal(string root, CancellationToken ct)
    {
        var files = new List<LocalFile>();
        int skipped = 0;
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden,
        };
        foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", opts))
        {
            ct.ThrowIfCancellationRequested();
            if (ShouldSkip(f.Name, f.Attributes))
            {
                skipped++;
                continue;
            }

            files.Add(new LocalFile(RelKey(Path.GetRelativePath(root, f.FullName)), f.FullName, f.Length));
        }

        return new LocalScan(files, skipped);
    }

    public static string LocalMd5(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        return Convert.ToHexString(MD5.HashData(fs)).ToLowerInvariant();
    }

    /// <summary>
    /// Сверка по относительным путям: размер, затем MD5 (если Диск её отдаёт). Совпадение имён без учёта регистра, как в Windows.
    /// Ничего не меняет: только раскладывает файлы по группам.
    /// </summary>
    public static CompareResult Compare(IEnumerable<LocalFile> local, IEnumerable<RemoteFile> remote, Func<LocalFile, string> md5, CancellationToken ct = default, IProgress<int>? progress = null)
    {
        var map = new Dictionary<string, List<RemoteFile>>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in remote)
        {
            if (!map.TryGetValue(r.Rel, out var l)) map[r.Rel] = l = new List<RemoteFile>();
            l.Add(r);
        }

        var res = new CompareResult();
        var localRels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int n = 0;
        foreach (var lf in local)
        {
            ct.ThrowIfCancellationRequested();
            localRels.Add(lf.Rel);
            progress?.Report(++n);
            var cands = map.TryGetValue(lf.Rel, out var c) ? c.Where(x => !x.Native).ToList() : new List<RemoteFile>();
            if (cands.Count == 0)
            {
                res.Missing.Add(lf);
                continue;
            }

            string? h = null;
            bool same = cands.Any(x =>
            {
                if (x.Size.HasValue && x.Size.Value != lf.Size) return false;
                if (string.IsNullOrEmpty(x.Md5)) return true;
                h ??= md5(lf);
                return string.Equals(x.Md5, h, StringComparison.OrdinalIgnoreCase);
            });
            if (same) res.Same.Add(lf);
            else res.Different.Add((lf, cands[0]));
        }

        foreach (var r in remote)
            if (!localRels.Contains(r.Rel)) res.CloudOnly.Add(r);
        return res;
    }
}
