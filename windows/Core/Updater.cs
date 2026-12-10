using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace MoeOchistka.Core;

/// <summary>Обновление по воздуху: релизы Windows-версии лежат в репозитории с тегом win-vX.Y.Z (помечены как предварительные, чтобы не мешать Android).</summary>
public static class Updater
{
    public const string Repo = "Drakkkkon/Ochischenie";
    public const string TagPrefix = "win-v";

    public sealed record Info(Version Version, string Url, long Size, string Sha256);

    public static bool HostOk(Uri u) =>
        u.Scheme == Uri.UriSchemeHttps &&
        (u.Host == "github.com" || u.Host == "api.github.com" || u.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    private static HttpClient NewClient()
    {
        var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 })
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MoeOchistka", "1"));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    public static Info? ParseLatest(string json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            var tag = rel.GetProperty("tag_name").GetString() ?? "";
            if (!tag.StartsWith(TagPrefix, StringComparison.Ordinal)) continue;
            if (rel.TryGetProperty("draft", out var d) && d.GetBoolean()) continue;
            if (!Version.TryParse(tag.Substring(TagPrefix.Length), out var v)) continue;
            if (v <= current) return null;
            foreach (var a in rel.GetProperty("assets").EnumerateArray())
            {
                var name = a.GetProperty("name").GetString() ?? "";
                if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                var digest = a.TryGetProperty("digest", out var dg) ? dg.GetString() ?? "" : "";
                if (!digest.StartsWith("sha256:", StringComparison.Ordinal)) return null; // без контрольной суммы не обновляем
                var url = a.GetProperty("browser_download_url").GetString() ?? "";
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !HostOk(uri)) return null;
                return new Info(v, url, a.GetProperty("size").GetInt64(), digest.Substring(7));
            }

            return null;
        }

        return null;
    }

    public static async Task<Info?> CheckAsync(Version current)
    {
        using var c = NewClient();
        var json = await c.GetStringAsync($"https://api.github.com/repos/{Repo}/releases?per_page=30");
        return ParseLatest(json, current);
    }

    public static async Task<string> DownloadAsync(Info info, IProgress<int>? progress)
    {
        using var c = NewClient();
        using var resp = await c.GetAsync(info.Url, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();
        var final = resp.RequestMessage?.RequestUri;
        if (final == null || !HostOk(final)) throw new SecurityException2("перенаправление на недопустимый адрес");
        var path = Path.Combine(Path.GetTempPath(), "Moe_ochistka_update.exe");
        long total = resp.Content.Headers.ContentLength ?? info.Size;
        long done = 0;
        int last = -1;
        using (var ins = await resp.Content.ReadAsStreamAsync())
        using (var outs = File.Create(path))
        using (var sha = SHA256.Create())
        {
            var buf = new byte[81920];
            int n;
            while ((n = await ins.ReadAsync(buf)) > 0)
            {
                if (done + n > 300L * 1024 * 1024) throw new SecurityException2("файл слишком большой");
                await outs.WriteAsync(buf.AsMemory(0, n));
                sha.TransformBlock(buf, 0, n, null, 0);
                done += n;
                int p = total > 0 ? (int)(done * 100 / total) : 0;
                if (p != last)
                {
                    last = p;
                    progress?.Report(p);
                }
            }

            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            var got = Convert.ToHexString(sha.Hash!);
            if (!got.Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                outs.Close();
                File.Delete(path);
                throw new SecurityException2("контрольная сумма не совпала");
            }
        }

        return path;
    }

    private static bool SafePath(string p) => p.IndexOfAny(new[] { '"', '%', '&', '^', '|', '<', '>', '\n', '\r' }) < 0;

    /// <summary>Заменяет запущенный exe новым и запускает его. Вызывающий должен сразу закрыть приложение.</summary>
    public static void Apply(string newExe)
    {
        var cur = Environment.ProcessPath ?? throw new InvalidOperationException();
        if (!SafePath(cur) || !SafePath(newExe)) throw new SecurityException2("недопустимые символы в пути");
        var bat = Path.Combine(Path.GetTempPath(), "moe_ochistka_update.bat");
        File.WriteAllText(bat, "@echo off\r\nset n=0\r\n:r\r\ntimeout /t 1 /nobreak >nul\r\n" +
            $"move /y \"{newExe}\" \"{cur}\" >nul 2>&1\r\n" +
            "if not errorlevel 1 goto ok\r\nset /a n+=1\r\nif %n% LSS 15 goto r\r\n:ok\r\n" +
            $"start \"\" \"{cur}\"\r\ndel \"%~f0\"\r\n");
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{bat}\"") { CreateNoWindow = true, UseShellExecute = false });
    }
}

public sealed class SecurityException2 : Exception
{
    public SecurityException2(string message) : base(message) { }
}
