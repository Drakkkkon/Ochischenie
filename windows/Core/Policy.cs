namespace MoeOchistka.Core;

/// <summary>Корень, внутри которого можно удалять. Segments: если задан, в пути под корнем должна быть папка с одним из этих имён.</summary>
public sealed record Root(string Path, string[]? Segments = null);

/// <summary>Правила, что программе можно удалять. Чистая логика, проверяется тестами.</summary>
public static class Policy
{
    private const StringComparison Ci = StringComparison.OrdinalIgnoreCase;

    public static string Norm(string p) =>
        Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    public static bool IsUnder(string full, string root)
    {
        var r = Norm(root);
        return full.Length > r.Length && full.StartsWith(r, Ci) && full[r.Length] == Path.DirectorySeparatorChar;
    }

    /// <summary>
    /// Можно ли удалять путь. Сам корень разрешённой папки не удаляется (только то, что внутри),
    /// системные папки (forbidden и всё внутри них) запрещены всегда.
    /// </summary>
    public static bool CanDelete(string path, IReadOnlyList<Root> allowed, IReadOnlyList<string> forbidden)
    {
        string full;
        try
        {
            if (string.IsNullOrWhiteSpace(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            full = Norm(path);
        }
        catch (Exception)
        {
            return false;
        }

        foreach (var f in forbidden)
        {
            var n = Norm(f);
            if (full.Equals(n, Ci) || IsUnder(full, n)) return false;
        }

        foreach (var r in allowed)
        {
            if (!IsUnder(full, r.Path)) continue;
            if (r.Segments == null) return true;
            var rel = full.Substring(Norm(r.Path).Length + 1);
            var parts = rel.Split(Path.DirectorySeparatorChar);
            if (parts.Any(s => r.Segments.Contains(s, StringComparer.OrdinalIgnoreCase))) return true;
        }

        return false;
    }

    public static (List<Root> Allowed, List<string> Forbidden) Defaults()
    {
        string P(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var profile = P(Environment.SpecialFolder.UserProfile);
        var local = P(Environment.SpecialFolder.LocalApplicationData);
        var allowed = new List<Root>();
        void Add(string path, string[]? seg = null)
        {
            if (!string.IsNullOrEmpty(path)) allowed.Add(new Root(path, seg));
        }

        Add(Path.GetTempPath());
        Add(Path.Combine(local, "Microsoft", "Windows", "INetCache"));
        Add(Path.Combine(local, "CrashDumps"));
        var cacheNames = new[] { "Cache", "Code Cache", "GPUCache", "GrShaderCache", "ShaderCache" };
        Add(Path.Combine(local, "Google", "Chrome", "User Data"), cacheNames);
        Add(Path.Combine(local, "Microsoft", "Edge", "User Data"), cacheNames);
        Add(Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data"), cacheNames);
        Add(Path.Combine(local, "Mozilla", "Firefox", "Profiles"), new[] { "cache2" });
        Add(Path.Combine(profile, "Downloads"));
        Add(P(Environment.SpecialFolder.MyDocuments));
        Add(P(Environment.SpecialFolder.DesktopDirectory));
        Add(P(Environment.SpecialFolder.MyPictures));
        Add(P(Environment.SpecialFolder.MyVideos));
        Add(P(Environment.SpecialFolder.MyMusic));

        var forbidden = new List<string>
        {
            P(Environment.SpecialFolder.Windows),
            P(Environment.SpecialFolder.ProgramFiles),
            P(Environment.SpecialFolder.ProgramFilesX86),
            P(Environment.SpecialFolder.CommonApplicationData),
            P(Environment.SpecialFolder.System),
        };
        forbidden.RemoveAll(string.IsNullOrEmpty);
        return (allowed, forbidden);
    }
}
