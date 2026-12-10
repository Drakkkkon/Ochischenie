using System.IO;
using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using MoeOchistka.Core.Cloud;

namespace MoeOchistka;

/// <summary>Шифрование секретов средствами Windows (DPAPI), доступно только этой учётной записи.</summary>
public sealed class DpapiStore : ISecretStore
{
    private static readonly byte[] Entropy = System.Text.Encoding.UTF8.GetBytes("Moe_ochistka.cloud.v1");

    public byte[] Protect(byte[] data) => ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] data) => ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
}

/// <summary>Общие объекты облака на время работы программы.</summary>
public static class CloudHost
{
    private static readonly object Gate = new();
    private static HttpClient? _http;
    private static CloudSession? _session;
    private static DriveClient? _drive;
    private static SyncEngine? _engine;
    private static readonly List<AutoSync> Auto = new();

    public static string LastLog { get; private set; } = "";

    public static event Action? LogChanged;

    public static HttpClient Http => _http ??= new HttpClient { Timeout = TimeSpan.FromMinutes(5) };

    public static CloudSession Session => _session ??= new CloudSession(new OAuthClient(Http), new DpapiStore());

    public static DriveClient Drive => _drive ??= new DriveClient(Http, Session.GetTokenAsync);

    public static SyncEngine Engine => _engine ??= new SyncEngine(Drive);

    public static void Log(string s)
    {
        LastLog = DateTime.Now.ToString("HH:mm") + "  " + s;
        LogChanged?.Invoke();
    }

    /// <summary>Открывает только страницу входа Google в браузере по умолчанию.</summary>
    public static Task OpenBrowser(string url)
    {
        if (!url.StartsWith(OAuthClient.AuthEndpoint + "?", StringComparison.Ordinal)) throw new CloudException("Недопустимый адрес входа.");
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return Task.CompletedTask;
    }

    public static void OpenConsole() =>
        Process.Start(new ProcessStartInfo("https://console.cloud.google.com/apis/credentials") { UseShellExecute = true });

    public static void OpenDriveFolder(string id)
    {
        if (!CloudRules.IsValidId(id)) return;
        Process.Start(new ProcessStartInfo(CloudRules.FolderUrl(id)) { UseShellExecute = true });
    }

    /// <summary>Запускает слежение за папками с включённой автозагрузкой. Вызывается при старте и после изменения списка.</summary>
    public static void RestartAuto()
    {
        lock (Gate)
        {
            foreach (var a in Auto) a.Dispose();
            Auto.Clear();
            if (!Session.Connected) return;
            foreach (var p in CloudConfig.Load().Pairs.Where(p => p.Auto))
            {
                if (CloudRules.LocalFolderProblem(p.LocalPath) != null || !Directory.Exists(p.LocalPath)) continue;
                try
                {
                    var a = new AutoSync(p, Engine, Log);
                    Auto.Add(a);
                    a.Start();
                }
                catch (Exception e)
                {
                    Log("Автозагрузка не запущена: " + e.Message);
                }
            }
        }
    }

    public static void StopAuto()
    {
        lock (Gate)
        {
            foreach (var a in Auto) a.Dispose();
            Auto.Clear();
        }
    }

    public static int AutoCount
    {
        get
        {
            lock (Gate) return Auto.Count;
        }
    }
}
