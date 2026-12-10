using System.Net;
using System.Text;
using MoeOchistka.Core.Cloud;
using Xunit;

namespace MoeOchistka.Tests;

public class CloudTests
{
    private const string Id = "1AbCdEfGhIjKlMnOpQrStUvWxYz012345";

    [Theory]
    [InlineData("https://drive.google.com/drive/folders/" + Id, Id)]
    [InlineData("https://drive.google.com/drive/u/0/folders/" + Id + "?usp=sharing", Id)]
    [InlineData("https://drive.google.com/open?id=" + Id, Id)]
    [InlineData(Id, Id)]
    [InlineData("root", null)]
    [InlineData("http://drive.google.com/drive/folders/" + Id, null)]
    [InlineData("https://evil.example.com/drive/folders/" + Id, null)]
    [InlineData("", null)]
    [InlineData("../../x", null)]
    public void ParseFolderId(string input, string? expected) => Assert.Equal(expected, CloudRules.ParseFolderId(input));

    [Fact]
    public void LocalFolderRules()
    {
        var root = Path.Combine(Path.GetTempPath(), "moe_cloud_rules");
        var exact = new[] { Path.Combine(root, "profile") };
        var trees = new[] { Path.Combine(root, "windows"), Path.Combine(root, "profile", "AppData") };
        Assert.Null(CloudRules.LocalFolderProblem(Path.Combine(root, "profile", "Docs"), exact, trees));
        Assert.NotNull(CloudRules.LocalFolderProblem(Path.Combine(root, "profile"), exact, trees));
        Assert.NotNull(CloudRules.LocalFolderProblem(Path.Combine(root, "windows", "system32"), exact, trees));
        Assert.NotNull(CloudRules.LocalFolderProblem(Path.Combine(root, "profile", "AppData", "Local"), exact, trees));
        Assert.NotNull(CloudRules.LocalFolderProblem("", exact, trees));
        Assert.NotNull(CloudRules.LocalFolderProblem(@"\\server\share\x", exact, trees));
    }

    [Theory]
    [InlineData("a.txt", FileAttributes.Normal, false)]
    [InlineData("~$doc.docx", FileAttributes.Normal, true)]
    [InlineData("x.crdownload", FileAttributes.Normal, true)]
    [InlineData("desktop.ini", FileAttributes.Normal, true)]
    [InlineData("a.txt", FileAttributes.Hidden, true)]
    [InlineData("a.txt", FileAttributes.ReparsePoint, true)]
    public void ShouldSkip(string name, FileAttributes a, bool skip) => Assert.Equal(skip, CloudRules.ShouldSkip(name, a));

    [Fact]
    public void CompareGroupsFiles()
    {
        var l = new List<LocalFile>
        {
            new("same.txt", "/s", 3), new("missing.txt", "/m", 5), new("diff.txt", "/d", 7), new("Case.TXT", "/c", 1), new("sizeDiff.bin", "/z", 10),
        };
        var r = new List<RemoteFile>
        {
            new("same.txt", "1", 3, "h-s", false), new("diff.txt", "2", 7, "other", false), new("case.txt", "3", 1, null, false),
            new("sizeDiff.bin", "4", 99, "x", false), new("only.txt", "5", 1, "q", false), new("doc", "6", null, null, true),
        };
        var res = CloudRules.Compare(l, r, f => f.Rel == "same.txt" ? "h-s" : "h-" + f.Rel);
        Assert.Equal(new[] { "same.txt", "Case.TXT" }, res.Same.Select(x => x.Rel).ToArray());
        Assert.Equal(new[] { "missing.txt" }, res.Missing.Select(x => x.Rel).ToArray());
        Assert.Equal(new[] { "diff.txt", "sizeDiff.bin" }, res.Different.Select(x => x.Local.Rel).ToArray());
        Assert.Equal(new[] { "only.txt", "doc" }, res.CloudOnly.Select(x => x.Rel).ToArray());
    }

    [Fact]
    public void NativeDocDoesNotCountAsSame()
    {
        var res = CloudRules.Compare(new[] { new LocalFile("a", "/a", 1) }, new[] { new RemoteFile("a", "1", null, null, true) }, _ => "");
        Assert.Single(res.Missing);
    }

    [Fact]
    public void EnumerateLocalSkipsJunk()
    {
        var dir = Directory.CreateTempSubdirectory("moe_cloud_");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir.FullName, "sub"));
            File.WriteAllText(Path.Combine(dir.FullName, "a.txt"), "x");
            File.WriteAllText(Path.Combine(dir.FullName, "sub", "b.txt"), "yy");
            File.WriteAllText(Path.Combine(dir.FullName, "~$t.docx"), "z");
            File.WriteAllText(Path.Combine(dir.FullName, "p.part"), "z");
            var scan = CloudRules.EnumerateLocal(dir.FullName, CancellationToken.None);
            Assert.Equal(new[] { "a.txt", "sub/b.txt" }, scan.Files.Select(f => f.Rel).OrderBy(x => x).ToArray());
            Assert.Equal(2, scan.Skipped);
            Assert.Equal(32, CloudRules.LocalMd5(Path.Combine(dir.FullName, "a.txt")).Length);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void PkceChallengeMatchesVerifier()
    {
        var (v, c) = Pkce.New();
        Assert.True(v.Length >= 43);
        Assert.Equal(c, Pkce.B64Url(System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(v))));
        Assert.DoesNotContain('=', c);
        Assert.NotEqual(Pkce.NewState(), Pkce.NewState());
    }

    [Fact]
    public void AuthUrlHasPkceAndState()
    {
        var u = OAuthClient.BuildAuthUrl("cid", "http://127.0.0.1:5000/", CloudRules.ScopeFull, "chal", "st");
        Assert.StartsWith("https://accounts.google.com/", u);
        Assert.Contains("code_challenge_method=S256", u);
        Assert.Contains("state=st", u);
        Assert.Contains("redirect_uri=http%3A%2F%2F127.0.0.1%3A5000%2F", u);
    }

    [Fact]
    public void ParseRequestLine()
    {
        var q = LoopbackReceiver.ParseRequestLine("GET /?state=abc&code=4%2F0AX HTTP/1.1")!;
        Assert.Equal("abc", q["state"]);
        Assert.Equal("4/0AX", q["code"]);
        Assert.Null(LoopbackReceiver.ParseRequestLine("POST / HTTP/1.1"));
        Assert.Null(LoopbackReceiver.ParseRequestLine("GET /favicon.ico HTTP/1.1"));
    }

    [Fact]
    public async Task LoopbackReceivesCodeAndIgnoresOtherRequests()
    {
        using var rx = new LoopbackReceiver();
        var wait = rx.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        using var http = new HttpClient();
        var junk = await http.GetAsync(rx.RedirectUri + "favicon.ico");
        Assert.Equal(HttpStatusCode.NotFound, junk.StatusCode);
        var ok = await http.GetAsync(rx.RedirectUri + "?code=XYZ&state=S");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var q = await wait;
        Assert.Equal("XYZ", q["code"]);
        Assert.Equal("S", q["state"]);
    }

    [Fact]
    public async Task LoopbackIgnoresForeignStateAndKeepsWaiting()
    {
        using var rx = new LoopbackReceiver();
        var wait = rx.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None, "GOOD");
        using var http = new HttpClient();
        var bad = await http.GetAsync(rx.RedirectUri + "?code=EVIL&state=BAD");
        Assert.Equal(HttpStatusCode.NotFound, bad.StatusCode);
        Assert.False(wait.IsCompleted);
        await http.GetAsync(rx.RedirectUri + "?code=OK&state=GOOD");
        Assert.Equal("OK", (await wait)["code"]);
    }

    [Fact]
    public void TokenParsing()
    {
        var t = OAuthClient.ParseTokens("{\"access_token\":\"a\",\"expires_in\":100}", "old");
        Assert.Equal("a", t.AccessToken);
        Assert.Equal("old", t.RefreshToken);
        var e = Assert.Throws<CloudException>(() => OAuthClient.ParseTokens("{\"error\":\"invalid_grant\"}", null));
        Assert.Equal("invalid_grant", e.Kind);
    }

    [Theory]
    [InlineData("https://www.googleapis.com/upload/drive/v3/files?upload_id=1", true)]
    [InlineData("https://evil.example.com/upload", false)]
    [InlineData("http://www.googleapis.com/x", false)]
    [InlineData("https://googleapis.com.evil.com/x", false)]
    public void UploadSessionHostCheck(string url, bool ok) => Assert.Equal(ok, DriveClient.IsAllowedSession(url));

    [Fact]
    public void QuotaMapsToStop()
    {
        var e = DriveClient.MapError(HttpStatusCode.Forbidden, "{\"error\":{\"errors\":[{\"reason\":\"storageQuotaExceeded\"}]}}");
        Assert.Equal("quota", e.Kind);
    }

    private sealed class Fake : HttpMessageHandler
    {
        public List<(HttpMethod M, string Url)> Calls { get; } = new();
        public int Fail503;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Calls.Add((req.Method, req.RequestUri!.ToString()));
            var url = req.RequestUri.ToString();
            if (Fail503 > 0 && url.Contains("uploadType=multipart"))
            {
                Fail503--;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{}") });
            }

            HttpResponseMessage J(string s) => new(HttpStatusCode.OK) { Content = new StringContent(s, Encoding.UTF8, "application/json") };
            if (url.Contains("/files?q=")) return Task.FromResult(J("{\"files\":[{\"id\":\"f1\",\"name\":\"a.txt\",\"mimeType\":\"text/plain\",\"size\":\"1\",\"md5Checksum\":\"abc\"}," +
                                                                  "{\"id\":\"d1\",\"name\":\"sub\",\"mimeType\":\"application/vnd.google-apps.folder\"}]}"));
            if (url.Contains("uploadType=multipart") || url.Contains("files?fields=id")) return Task.FromResult(J("{\"id\":\"new1\"}"));
            return Task.FromResult(J("{}"));
        }
    }

    [Fact]
    public async Task ListTreeAndUploadNeverDelete()
    {
        var h = new Fake { Fail503 = 1 };
        var drive = new DriveClient(new HttpClient(h), (_, _) => Task.FromResult("tok"), _ => TimeSpan.Zero);
        var (files, folders) = await drive.ListTreeAsync(Id, null, CancellationToken.None);
        Assert.Contains(files, f => f.Rel == "a.txt");
        Assert.Contains(folders, f => f.Key == "sub");

        var dir = Directory.CreateTempSubdirectory("moe_cloud_up_");
        try
        {
            var p = Path.Combine(dir.FullName, "n.txt");
            File.WriteAllText(p, "hello");
            var id = await drive.UploadNewAsync(p, "n.txt", Id, null, CancellationToken.None);
            Assert.Equal("new1", id);
            Assert.Equal(2, h.Calls.Count(c => c.Url.Contains("uploadType=multipart")));
        }
        finally
        {
            dir.Delete(true);
        }

        Assert.DoesNotContain(h.Calls, c => c.M == HttpMethod.Delete || c.M.Method == "PATCH");
        Assert.DoesNotContain(h.Calls, c => c.M == HttpMethod.Put);
    }

    [Fact]
    public async Task EngineUploadCreatesFoldersOnce()
    {
        var h = new Fake();
        var drive = new DriveClient(new HttpClient(h), (_, _) => Task.FromResult("tok"), _ => TimeSpan.Zero);
        var engine = new SyncEngine(drive);
        var dir = Directory.CreateTempSubdirectory("moe_cloud_eng_");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "x.txt"), "1");
            File.WriteAllText(Path.Combine(dir.FullName, "y.txt"), "2");
            var pair = new SyncPair { LocalPath = dir.FullName, RemoteId = Id };
            var files = new[] { new LocalFile("deep/er/x.txt", Path.Combine(dir.FullName, "x.txt"), 1), new LocalFile("deep/er/y.txt", Path.Combine(dir.FullName, "y.txt"), 1) };
            var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [""] = Id };
            var rep = await engine.UploadAsync(pair, files, folders, null, CancellationToken.None);
            Assert.Equal(2, rep.Uploaded);
            Assert.Equal(2, h.Calls.Count(c => c.Url.Contains("files?fields=id")));
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
