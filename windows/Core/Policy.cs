namespace MoeOchistka.Core;

/// <summary>Корень, внутри которого можно удалять. Segments: если задан, в пути под корнем должна быть папка с одним из этих имён.</summary>
public sealed record Root(string Path, string[]? Segments = null);

/// <summary>Правила, что программе можно удалять. Чистая логика, проверяется тестами.</summary>
public static class Policy
{
    private const StringComparison Ci = StringComparison.OrdinalIgnoreCase;

    /// <summary>Исполняемые и системные типы файлов: программа никогда не удаляет их сама.</summary>
    public static readonly HashSet<string> ProtectedExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".sys", ".drv", ".ocx", ".scr", ".cpl", ".msi", ".msp", ".msix", ".appx", ".com",
        ".bat", ".cmd", ".ps1", ".vbs", ".lnk", ".efi", ".cat", ".inf", ".mui", ".mum", ".reg", ".ini",
        ".dat", ".pf", ".nls", ".tlb", ".ax", ".mof", ".manifest",
    };

    public static bool IsProtectedFile(string path) => ProtectedExt.Contains(Path.GetExtension(path));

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
            if (full.Length <= 3) return false; // корень диска
            if (IsProtectedFile(full)) return false;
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

    /// <summary>Кэши инструментов разработчика: скачиваются заново при следующей сборке.</summary>
    public static List<string> DevCachePaths()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new List<string>
        {
            Path.Combine(local, "npm-cache"),
            Path.Combine(local, "pip", "Cache"),
            Path.Combine(local, "NuGet", "v3-cache"),
            Path.Combine(local, "NuGet", "plugins-cache"),
            Path.Combine(local, "Yarn", "Cache"),
            Path.Combine(local, "pnpm", "store"),
            Path.Combine(profile, ".gradle", "caches"),
            Path.Combine(profile, ".m2", "repository"),
            Path.Combine(profile, ".cargo", "registry", "cache"),
        };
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
        foreach (var d in DevCachePaths()) Add(d);
        Add(Path.Combine(profile, "Downloads"));
        Add(P(Environment.SpecialFolder.MyDocuments));
        Add(P(Environment.SpecialFolder.DesktopDirectory));
        Add(P(Environment.SpecialFolder.MyPictures));
        Add(P(Environment.SpecialFolder.MyVideos));
        Add(P(Environment.SpecialFolder.MyMusic));

        // Корень разрешён только если он не корень диска и не слишком близко к корню (защита от странных значений TEMP)
        allowed.RemoveAll(r => Norm(r.Path).Length <= 3 || Path.GetPathRoot(Norm(r.Path))!.TrimEnd('\\').Length >= Norm(r.Path).Length
            || Norm(r.Path).Equals(Norm(profile), Ci) || Norm(r.Path).Equals(Norm(local), Ci));

        var forbidden = new List<string>
        {
            Path.Combine(local, "Microsoft", "WindowsApps"),
            Path.Combine(local, "Programs"),
            Path.Combine(local, "Packages"),
            P(Environment.SpecialFolder.ApplicationData),
            P(Environment.SpecialFolder.StartMenu),
            P(Environment.SpecialFolder.Startup),
            Path.Combine(Path.GetPathRoot(P(Environment.SpecialFolder.Windows)) ?? "C:\\", "System Volume Information"),
            Path.Combine(Path.GetPathRoot(P(Environment.SpecialFolder.Windows)) ?? "C:\\", "$Recycle.Bin"),
            Path.Combine(Path.GetPathRoot(P(Environment.SpecialFolder.Windows)) ?? "C:\\", "Recovery"),
            Path.Combine(Path.GetPathRoot(P(Environment.SpecialFolder.Windows)) ?? "C:\\", "Program Files"),
            Path.Combine(Path.GetPathRoot(P(Environment.SpecialFolder.Windows)) ?? "C:\\", "Program Files (x86)"),
            Environment.ProcessPath ?? "",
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
