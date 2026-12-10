using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MoeOchistka.Core.Cloud;

public sealed class CloudException : Exception
{
    public string Kind { get; }

    public CloudException(string message, string kind = "error") : base(message) => Kind = kind;
}

public static class Pkce
{
    public static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static (string Verifier, string Challenge) New()
    {
        var v = B64Url(RandomNumberGenerator.GetBytes(64));
        return (v, B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(v))));
    }

    public static string NewState() => B64Url(RandomNumberGenerator.GetBytes(24));
}

/// <summary>Приём ответа Google на адрес 127.0.0.1 на случайном порту. Слушает только свой компьютер и закрывается после первого ответа.</summary>
public sealed class LoopbackReceiver : IDisposable
{
    private readonly TcpListener _l;

    public int Port { get; }

    public string RedirectUri => $"http://127.0.0.1:{Port}/";

    public LoopbackReceiver()
    {
        _l = new TcpListener(IPAddress.Loopback, 0);
        _l.Start(1);
        Port = ((IPEndPoint)_l.LocalEndpoint).Port;
    }

    public static Dictionary<string, string>? ParseRequestLine(string line)
    {
        var parts = line.Split(' ');
        if (parts.Length < 2 || parts[0] != "GET" || !parts[1].StartsWith('/')) return null;
        int q = parts[1].IndexOf('?');
        if (q < 0) return null;
        var res = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in parts[1].Substring(q + 1).Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int e = kv.IndexOf('=');
            var k = Uri.UnescapeDataString((e < 0 ? kv : kv.Substring(0, e)).Replace('+', ' '));
            var v = e < 0 ? "" : Uri.UnescapeDataString(kv.Substring(e + 1).Replace('+', ' '));
            res[k] = v;
        }

        return res;
    }

    public async Task<Dictionary<string, string>> WaitAsync(TimeSpan timeout, CancellationToken ct, string? expectedState = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        while (true)
        {
            using var client = await _l.AcceptTcpClientAsync(cts.Token);
            var stream = client.GetStream();
            var buf = new byte[8192];
            int total = 0;
            string first = "";
            try
            {
                while (total < buf.Length)
                {
                    int n = await stream.ReadAsync(buf.AsMemory(total), cts.Token);
                    if (n <= 0) break;
                    total += n;
                    var text = Encoding.ASCII.GetString(buf, 0, total);
                    int nl = text.IndexOf("\r\n", StringComparison.Ordinal);
                    if (nl >= 0)
                    {
                        first = text.Substring(0, nl);
                        break;
                    }
                }
            }
            catch (IOException)
            {
                continue;
            }

            var query = ParseRequestLine(first);
            bool ours = query != null && (query.ContainsKey("code") || query.ContainsKey("error")) &&
                        (expectedState == null || (query.TryGetValue("state", out var stt) && stt == expectedState));
            byte[] resp;
            if (ours)
            {
                var body = Encoding.UTF8.GetBytes("<html><head><meta charset=\"utf-8\"><title>Моя очистка</title></head><body style=\"font-family:Segoe UI,sans-serif;text-align:center;margin-top:15%\"><h2>Готово</h2><p>Можно закрыть эту вкладку и вернуться в «Мою очистку».</p></body></html>");
                var head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                resp = head.Concat(body).ToArray();
            }
            else resp = Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

            try
            {
                await stream.WriteAsync(resp, cts.Token);
                await stream.FlushAsync(cts.Token);
            }
            catch (IOException)
            {
            }

            if (ours) return query!;
        }
    }

    public void Dispose()
    {
        try
        {
            _l.Stop();
        }
        catch (Exception)
        {
        }
    }
}

public sealed record Tokens(string AccessToken, string? RefreshToken, DateTime ExpiresUtc);

public sealed class OAuthClient
{
    public const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    public const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    public const string RevokeEndpoint = "https://oauth2.googleapis.com/revoke";
    private readonly HttpClient _http;

    public OAuthClient(HttpClient http) => _http = http;

    public static string BuildAuthUrl(string clientId, string redirect, string scope, string challenge, string state) =>
        AuthEndpoint + "?client_id=" + Uri.EscapeDataString(clientId) + "&redirect_uri=" + Uri.EscapeDataString(redirect) +
        "&response_type=code&scope=" + Uri.EscapeDataString(scope) + "&code_challenge=" + challenge +
        "&code_challenge_method=S256&state=" + state + "&access_type=offline&prompt=consent";

    public static Tokens ParseTokens(string json, string? fallbackRefresh)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.TryGetProperty("error", out var err))
        {
            var kind = err.ValueKind == JsonValueKind.String ? err.GetString() ?? "error" : "error";
            var desc = r.TryGetProperty("error_description", out var d) ? d.GetString() : null;
            throw new CloudException(kind == "invalid_grant"
                ? "Доступ к Google Диску истёк или отозван. Подключите Диск заново."
                : "Ответ Google: " + kind + (desc != null ? " (" + desc + ")" : ""), kind);
        }

        var access = r.GetProperty("access_token").GetString() ?? throw new CloudException("Пустой ответ Google.");
        int exp = r.TryGetProperty("expires_in", out var e) ? e.GetInt32() : 3600;
        var refresh = r.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : fallbackRefresh;
        return new Tokens(access, refresh, DateTime.UtcNow.AddSeconds(exp));
    }

    private async Task<string> PostFormAsync(string url, Dictionary<string, string> form, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) };
        using var resp = await _http.SendAsync(req, ct);
        return await resp.Content.ReadAsStringAsync(ct);
    }

    public async Task<Tokens> ExchangeAsync(string clientId, string secret, string code, string verifier, string redirect, CancellationToken ct)
    {
        var json = await PostFormAsync(TokenEndpoint, new()
        {
            ["client_id"] = clientId, ["client_secret"] = secret, ["code"] = code, ["code_verifier"] = verifier,
            ["redirect_uri"] = redirect, ["grant_type"] = "authorization_code",
        }, ct);
        return ParseTokens(json, null);
    }

    public async Task<Tokens> RefreshAsync(string clientId, string secret, string refreshToken, CancellationToken ct)
    {
        var json = await PostFormAsync(TokenEndpoint, new()
        {
            ["client_id"] = clientId, ["client_secret"] = secret, ["refresh_token"] = refreshToken, ["grant_type"] = "refresh_token",
        }, ct);
        return ParseTokens(json, refreshToken);
    }

    public async Task RevokeAsync(string token, CancellationToken ct)
    {
        try
        {
            await PostFormAsync(RevokeEndpoint, new() { ["token"] = token }, ct);
        }
        catch (Exception)
        {
        }
    }
}
