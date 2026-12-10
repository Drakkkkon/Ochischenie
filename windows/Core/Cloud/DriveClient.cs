using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MoeOchistka.Core.Cloud;

/// <summary>Минимальный клиент Google Drive v3. Только чтение, создание папок и загрузка новых файлов: методов удаления и замены здесь нет намеренно.</summary>
public sealed class DriveClient
{
    private const string Api = "https://www.googleapis.com/drive/v3/";
    private const string Upload = "https://www.googleapis.com/upload/drive/v3/files";
    public const int ChunkSize = 8 * 1024 * 1024;
    public const long SimpleLimit = 5L * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly Func<bool, CancellationToken, Task<string>> _token;
    private readonly Func<int, TimeSpan> _delay;

    public DriveClient(HttpClient http, Func<bool, CancellationToken, Task<string>> token, Func<int, TimeSpan>? delay = null)
    {
        _http = http;
        _token = token;
        _delay = delay ?? (a => TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, a))));
    }

    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> make, CancellationToken ct)
    {
        bool refreshed = false;
        for (int attempt = 0; ; attempt++)
        {
            var tok = await _token(refreshed, ct);
            using var req = make();
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tok);
            HttpResponseMessage resp;
            try
            {
                resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (HttpRequestException) when (attempt < 4)
            {
                await Task.Delay(_delay(attempt), ct);
                continue;
            }

            if (resp.StatusCode == HttpStatusCode.Unauthorized && !refreshed)
            {
                refreshed = true;
                resp.Dispose();
                continue;
            }

            if ((resp.StatusCode == (HttpStatusCode)429 || (int)resp.StatusCode >= 500) && attempt < 4)
            {
                resp.Dispose();
                await Task.Delay(_delay(attempt), ct);
                continue;
            }

            if (!resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync(ct);
                var status = resp.StatusCode;
                resp.Dispose();
                throw MapError(status, body);
            }

            return resp;
        }
    }

    public static CloudException MapError(HttpStatusCode status, string body)
    {
        string reason = "";
        try
        {
            using var d = JsonDocument.Parse(body);
            if (d.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("errors", out var arr) && arr.GetArrayLength() > 0)
                reason = arr[0].TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "";
        }
        catch (Exception)
        {
        }

        return reason switch
        {
            "storageQuotaExceeded" => new CloudException("На Google Диске закончилось место.", "quota"),
            "rateLimitExceeded" or "userRateLimitExceeded" => new CloudException("Google просит сделать паузу (лимит запросов).", "rate"),
            "insufficientFilePermissions" or "forbidden" => new CloudException("Нет прав на эту папку Диска.", "forbidden"),
            _ => status switch
            {
                HttpStatusCode.NotFound => new CloudException("Папка на Диске не найдена (или нет доступа к ней).", "notfound"),
                HttpStatusCode.Forbidden => new CloudException("Доступ запрещён" + (reason.Length > 0 ? " (" + reason + ")" : "") + ".", "forbidden"),
                HttpStatusCode.Unauthorized => new CloudException("Доступ к Диску истёк. Подключите Диск заново.", "invalid_grant"),
                _ => new CloudException("Ошибка Google Диска " + (int)status + (reason.Length > 0 ? " (" + reason + ")" : "") + ".", "http"),
            },
        };
    }

    public async Task<(string Id, string Name, bool IsFolder)> GetFolderAsync(string id, CancellationToken ct)
    {
        if (!CloudRules.IsValidId(id)) throw new CloudException("Некорректный идентификатор папки.");
        using var r = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, Api + "files/" + id + "?fields=id,name,mimeType&supportsAllDrives=true"), ct);
        using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
        var e = d.RootElement;
        return (e.GetProperty("id").GetString()!, e.GetProperty("name").GetString() ?? "", e.GetProperty("mimeType").GetString() == CloudRules.FolderMime);
    }

    public async Task<string?> UserEmailAsync(CancellationToken ct)
    {
        try
        {
            using var r = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, Api + "about?fields=user(emailAddress)"), ct);
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            return d.RootElement.GetProperty("user").GetProperty("emailAddress").GetString();
        }
        catch (CloudException)
        {
            return null;
        }
    }

    private sealed record Item(string Id, string Name, string Mime, long? Size, string? Md5);

    private async Task<List<Item>> ListChildrenAsync(string folderId, CancellationToken ct)
    {
        var res = new List<Item>();
        string? page = null;
        do
        {
            var q = Uri.EscapeDataString($"'{folderId}' in parents and trashed=false");
            var url = Api + "files?q=" + q + "&fields=" + Uri.EscapeDataString("nextPageToken,files(id,name,mimeType,size,md5Checksum)") +
                      "&pageSize=1000&supportsAllDrives=true&includeItemsFromAllDrives=true" + (page != null ? "&pageToken=" + Uri.EscapeDataString(page) : "");
            using var r = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), ct);
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            foreach (var f in d.RootElement.GetProperty("files").EnumerateArray())
            {
                long? size = f.TryGetProperty("size", out var s) && long.TryParse(s.GetString(), out var sv) ? sv : null;
                res.Add(new Item(f.GetProperty("id").GetString()!, f.GetProperty("name").GetString() ?? "", f.GetProperty("mimeType").GetString() ?? "",
                    size, f.TryGetProperty("md5Checksum", out var m) ? m.GetString() : null));
            }

            page = d.RootElement.TryGetProperty("nextPageToken", out var np) ? np.GetString() : null;
        } while (page != null);

        return res;
    }

    /// <summary>Обход дерева Диска в ширину. Возвращает файлы с относительными путями и идентификаторы папок.</summary>
    public async Task<(List<RemoteFile> Files, Dictionary<string, string> Folders)> ListTreeAsync(string rootId, IProgress<string>? progress, CancellationToken ct, int maxFiles = 200_000)
    {
        var files = new List<RemoteFile>();
        var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [""] = rootId };
        var queue = new Queue<(string Id, string Rel)>();
        queue.Enqueue((rootId, ""));
        var seen = new HashSet<string> { rootId };
        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (id, rel) = queue.Dequeue();
            progress?.Report(rel.Length == 0 ? "/" : rel);
            foreach (var it in await ListChildrenAsync(id, ct))
            {
                var path = rel.Length == 0 ? it.Name : rel + "/" + it.Name;
                if (it.Mime == CloudRules.FolderMime)
                {
                    if (seen.Add(it.Id))
                    {
                        folders.TryAdd(path, it.Id);
                        queue.Enqueue((it.Id, path));
                    }
                }
                else
                {
                    files.Add(new RemoteFile(path, it.Id, it.Size, it.Md5, it.Mime.StartsWith("application/vnd.google-apps.", StringComparison.Ordinal)));
                    if (files.Count > maxFiles) throw new CloudException("В папке на Диске слишком много файлов для сверки.");
                }
            }
        }

        return (files, folders);
    }

    public async Task<string> CreateFolderAsync(string name, string parentId, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(new { name, mimeType = CloudRules.FolderMime, parents = new[] { parentId } });
        using var r = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, Api + "files?fields=id&supportsAllDrives=true")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        }, ct);
        using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
        return d.RootElement.GetProperty("id").GetString()!;
    }

    /// <summary>Загружает НОВЫЙ файл в папку. Существующие файлы не трогаются.</summary>
    public async Task<string> UploadNewAsync(string localPath, string name, string parentId, IProgress<long>? progress, CancellationToken ct)
    {
        var fi = new FileInfo(localPath);
        if (!fi.Exists) throw new CloudException("Файл исчез: " + name, "gone");
        var meta = JsonSerializer.Serialize(new { name, parents = new[] { parentId } });
        if (fi.Length <= SimpleLimit)
        {
            var bytes = await File.ReadAllBytesAsync(localPath, ct);
            using var r = await SendAsync(() =>
            {
                var mp = new MultipartContent("related", "moe" + Guid.NewGuid().ToString("N"));
                mp.Add(new StringContent(meta, Encoding.UTF8, "application/json"));
                var part = new ByteArrayContent(bytes);
                part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                mp.Add(part);
                return new HttpRequestMessage(HttpMethod.Post, Upload + "?uploadType=multipart&fields=id&supportsAllDrives=true") { Content = mp };
            }, ct);
            progress?.Report(bytes.Length);
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            return d.RootElement.GetProperty("id").GetString()!;
        }

        string session;
        using (var r = await SendAsync(() =>
               {
                   var m = new HttpRequestMessage(HttpMethod.Post, Upload + "?uploadType=resumable&fields=id&supportsAllDrives=true")
                   {
                       Content = new StringContent(meta, Encoding.UTF8, "application/json"),
                   };
                   m.Headers.Add("X-Upload-Content-Length", fi.Length.ToString());
                   return m;
               }, ct))
        {
            session = r.Headers.Location?.ToString() ?? throw new CloudException("Google не вернул адрес загрузки.");
        }

        if (!IsAllowedSession(session)) throw new CloudException("Недопустимый адрес загрузки.");
        long total = fi.Length, sent = 0;
        var buf = new byte[ChunkSize];
        await using var fs = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        while (sent < total)
        {
            ct.ThrowIfCancellationRequested();
            fs.Position = sent;
            int n = 0;
            while (n < buf.Length && sent + n < total)
            {
                int k = await fs.ReadAsync(buf.AsMemory(n, (int)Math.Min(buf.Length - n, total - sent - n)), ct);
                if (k <= 0) break;
                n += k;
            }

            if (n == 0) throw new CloudException("Файл изменился во время загрузки: " + name, "changed");
            var chunk = buf.AsMemory(0, n).ToArray();
            long from = sent;
            var tok = await _token(false, ct);
            using var req = new HttpRequestMessage(HttpMethod.Put, session) { Content = new ByteArrayContent(chunk) };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tok);
            req.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, from + n - 1, total);
            using var resp = await _http.SendAsync(req, ct);
            if ((int)resp.StatusCode == 308)
            {
                sent += n;
                progress?.Report(sent);
                continue;
            }

            if (resp.IsSuccessStatusCode)
            {
                progress?.Report(total);
                using var d = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                return d.RootElement.GetProperty("id").GetString()!;
            }

            throw MapError(resp.StatusCode, await resp.Content.ReadAsStringAsync(ct));
        }

        throw new CloudException("Загрузка не завершилась: " + name);
    }

    public static bool IsAllowedSession(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
        (u.Host.Equals("googleapis.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".googleapis.com", StringComparison.OrdinalIgnoreCase));
}
