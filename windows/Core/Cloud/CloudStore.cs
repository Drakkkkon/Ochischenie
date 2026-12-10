using System.Text.Json;

namespace MoeOchistka.Core.Cloud;

/// <summary>Защита секретов. В программе используется шифрование Windows (DPAPI) для текущей учётной записи.</summary>
public interface ISecretStore
{
    byte[] Protect(byte[] data);

    byte[] Unprotect(byte[] data);
}

public sealed class CloudSecrets
{
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public string? RefreshToken { get; set; }
    public string Scope { get; set; } = CloudRules.ScopeFull;
    public string? Email { get; set; }
}

public sealed class SyncPair
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string LocalPath { get; set; } = "";
    public string RemoteId { get; set; } = "";
    public string RemoteName { get; set; } = "";
    public bool Auto { get; set; }
}

/// <summary>Список пар «папка на компьютере ↔ папка на Диске». Секретов здесь нет.</summary>
public sealed class CloudConfig
{
    public List<SyncPair> Pairs { get; set; } = new();

    public static string Dir => Path.GetDirectoryName(Settings.FilePath)!;

    public static string FilePath => Path.Combine(Dir, "cloud.json");

    public static CloudConfig Load()
    {
        try
        {
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length < 1_000_000)
            {
                var c = JsonSerializer.Deserialize<CloudConfig>(File.ReadAllText(FilePath)) ?? new CloudConfig();
                c.Pairs.RemoveAll(p => string.IsNullOrWhiteSpace(p.LocalPath) || !CloudRules.IsValidId(p.RemoteId));
                return c;
            }
        }
        catch (Exception)
        {
        }

        return new CloudConfig();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception)
        {
        }
    }
}

public static class SecretVault
{
    public static string FilePath => Path.Combine(CloudConfig.Dir, "cloud.dat");

    public static CloudSecrets? Load(ISecretStore store)
    {
        try
        {
            if (!File.Exists(FilePath) || new FileInfo(FilePath).Length > 100_000) return null;
            var raw = store.Unprotect(File.ReadAllBytes(FilePath));
            return JsonSerializer.Deserialize<CloudSecrets>(raw);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static void Save(CloudSecrets s, ISecretStore store)
    {
        Directory.CreateDirectory(CloudConfig.Dir);
        var tmp = FilePath + ".tmp";
        File.WriteAllBytes(tmp, store.Protect(JsonSerializer.SerializeToUtf8Bytes(s)));
        File.Move(tmp, FilePath, true);
    }

    public static void Delete()
    {
        try
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        catch (Exception)
        {
        }
    }
}

/// <summary>Подключение к Google: вход через браузер (PKCE), хранение и обновление токена.</summary>
public sealed class CloudSession
{
    private readonly OAuthClient _oauth;
    private readonly ISecretStore _store;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private CloudSecrets? _secrets;
    private string? _access;
    private DateTime _exp;

    public CloudSession(OAuthClient oauth, ISecretStore store)
    {
        _oauth = oauth;
        _store = store;
        Reload();
    }

    public bool Connected => _secrets?.RefreshToken != null;

    public CloudSecrets? Secrets => _secrets;

    public void Reload()
    {
        _secrets = SecretVault.Load(_store);
        _access = null;
    }

    public async Task<string> GetTokenAsync(bool force, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (!force && _access != null && DateTime.UtcNow < _exp.AddMinutes(-2)) return _access;
            if (_secrets?.RefreshToken == null) throw new CloudException("Google Диск не подключён.", "not_connected");
            var t = await _oauth.RefreshAsync(_secrets.ClientId, _secrets.ClientSecret, _secrets.RefreshToken, ct);
            _access = t.AccessToken;
            _exp = t.ExpiresUtc;
            return _access;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task ConnectAsync(string clientId, string secret, string scope, Func<string, Task> openBrowser, TimeSpan timeout, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(secret)) throw new CloudException("Введите Client ID и Client secret.");
        if (scope != CloudRules.ScopeFull && scope != CloudRules.ScopeFile) throw new CloudException("Недопустимый уровень доступа.");
        var (verifier, challenge) = Pkce.New();
        var state = Pkce.NewState();
        using var rx = new LoopbackReceiver();
        await openBrowser(OAuthClient.BuildAuthUrl(clientId.Trim(), rx.RedirectUri, scope, challenge, state));
        var q = await rx.WaitAsync(timeout, ct, state);
        if (q.TryGetValue("error", out var err)) throw new CloudException("Вход отменён или отклонён: " + err, err);
        if (!q.TryGetValue("state", out var st) || st != state) throw new CloudException("Ответ не совпал с запросом (state). Повторите подключение.");
        if (!q.TryGetValue("code", out var code) || code.Length == 0) throw new CloudException("Google не вернул код.");
        var t = await _oauth.ExchangeAsync(clientId.Trim(), secret.Trim(), code, verifier, rx.RedirectUri, ct);
        if (string.IsNullOrEmpty(t.RefreshToken)) throw new CloudException("Google не выдал постоянный доступ. Повторите подключение.");
        _secrets = new CloudSecrets { ClientId = clientId.Trim(), ClientSecret = secret.Trim(), RefreshToken = t.RefreshToken, Scope = scope };
        _access = t.AccessToken;
        _exp = t.ExpiresUtc;
        SecretVault.Save(_secrets, _store);
    }

    public void SaveEmail(string? email)
    {
        if (_secrets == null) return;
        _secrets.Email = email;
        SecretVault.Save(_secrets, _store);
    }

    public async Task DisconnectAsync(CancellationToken ct)
    {
        var rt = _secrets?.RefreshToken;
        if (rt != null) await _oauth.RevokeAsync(rt, ct);
        SecretVault.Delete();
        _secrets = null;
        _access = null;
    }
}
