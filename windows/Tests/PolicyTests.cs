using MoeOchistka.Core;
using Xunit;

namespace MoeOchistka.Tests;

public class PolicyTests
{
    private static readonly List<Root> Allowed = new()
    {
        new Root(@"C:\Users\Test\AppData\Local\Temp"),
        new Root(@"C:\Users\Test\Downloads"),
        new Root(@"C:\Users\Test\Documents"),
        new Root(@"C:\Users\Test\AppData\Local\Google\Chrome\User Data", new[] { "Cache", "Code Cache", "GPUCache" }),
        new Root(@"C:\Users\Test\AppData\Local\Mozilla\Firefox\Profiles", new[] { "cache2" }),
    };

    private static readonly List<string> Forbidden = new()
    {
        @"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData", @"C:\Windows\System32",
    };

    private static bool Ok(string p) => Policy.CanDelete(p, Allowed, Forbidden);

    [Theory]
    [InlineData(@"C:\Windows\System32\kernel32.dll")]
    [InlineData(@"C:\Windows\Temp\x.tmp")]
    [InlineData(@"C:\Program Files\App\app.exe")]
    [InlineData(@"C:\Program Files (x86)\App\app.exe")]
    [InlineData(@"C:\ProgramData\Microsoft\x")]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Users")]
    [InlineData(@"C:\Users\Test")]
    [InlineData(@"C:\Users\Test\AppData")]
    [InlineData(@"C:\Users\Test\AppData\Roaming\App\config.json")]
    [InlineData(@"D:\Games\save.dat")]
    [InlineData(@"C:\Users\Test\Downloads\setup.exe")]
    [InlineData(@"C:\Users\Test\Documents\lib.dll")]
    [InlineData(@"C:\Users\Test\AppData\Local\Temp\drv.sys")]
    [InlineData(@"C:\Users\Test\AppData\Local\Programs\App\a.tmp")]
    [InlineData(@"C:\$Recycle.Bin\x")]
    [InlineData(@"C:\System Volume Information\x")]
    [InlineData(@"\\server\share\x.txt")]
    [InlineData("")]
    public void SystemAndForeignPathsAreForbidden(string p) => Assert.False(Ok(p));

    [Theory]
    [InlineData(@"C:\Users\Test\Downloads")]
    [InlineData(@"C:\Users\Test\Documents")]
    [InlineData(@"C:\Users\Test\AppData\Local\Temp")]
    public void AllowedRootsThemselvesAreNotDeletable(string p) => Assert.False(Ok(p));

    [Theory]
    [InlineData(@"C:\Users\Test\AppData\Local\Temp\x.tmp")]
    [InlineData(@"C:\Users\Test\AppData\Local\Temp\dir\sub\y.log")]
    [InlineData(@"C:\Users\Test\Downloads\old.zip")]
    [InlineData(@"C:\Users\Test\Documents\a\b.txt")]
    [InlineData(@"C:\Users\Test\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data\f_000001")]
    [InlineData(@"C:\Users\Test\AppData\Local\Google\Chrome\User Data\Profile 1\Code Cache\js\a")]
    [InlineData(@"C:\Users\Test\AppData\Local\Mozilla\Firefox\Profiles\abc.default\cache2\entries\e1")]
    public void UserTempCacheAndFilesAreAllowed(string p) => Assert.True(Ok(p));

    [Theory]
    [InlineData(@"C:\Users\Test\AppData\Local\Google\Chrome\User Data\Default\Login Data")]
    [InlineData(@"C:\Users\Test\AppData\Local\Google\Chrome\User Data\Default\Bookmarks")]
    [InlineData(@"C:\Users\Test\AppData\Local\Google\Chrome\User Data\Default\Local Storage\leveldb\x")]
    [InlineData(@"C:\Users\Test\AppData\Local\Mozilla\Firefox\Profiles\abc.default\key4.db")]
    [InlineData(@"C:\Users\Test\AppData\Local\Mozilla\Firefox\Profiles\abc.default\places.sqlite")]
    public void BrowserProfilesDataIsProtected(string p) => Assert.False(Ok(p));

    [Theory]
    [InlineData(@"C:\Users\Test\Downloads\..\..\..\Windows\System32\cmd.exe")]
    [InlineData(@"C:\Users\Test\Downloads\..\AppData\Roaming\x")]
    [InlineData(@"C:\Users\Test\Downloads2\x")]
    [InlineData(@"C:\Users\Test\Downloads.evil\x")]
    public void TraversalAndLookalikesAreRejected(string p) => Assert.False(Ok(p));

    [Fact]
    public void CaseInsensitive() => Assert.True(Ok(@"c:\users\test\downloads\X.ZIP"));
}

public class UpdaterTests
{
    private const string Json = """
    [
      {"tag_name":"v1.0.2","draft":false,"assets":[{"name":"Moe_ochistka.apk","size":1,"digest":"sha256:aa","browser_download_url":"https://github.com/x/y/releases/download/v1.0.2/Moe_ochistka.apk"}]},
      {"tag_name":"win-v1.2.0","draft":false,"assets":[{"name":"Moe_ochistka.exe","size":5,"digest":"sha256:abcd","browser_download_url":"https://github.com/Drakkkkon/Ochischenie/releases/download/win-v1.2.0/Moe_ochistka.exe"}]},
      {"tag_name":"win-v1.0.0","draft":false,"assets":[]}
    ]
    """;

    [Fact]
    public void FindsNewerWindowsRelease()
    {
        var i = Updater.ParseLatest(Json, new Version(1, 0, 0));
        Assert.NotNull(i);
        Assert.Equal(new Version(1, 2, 0), i!.Version);
        Assert.Equal("abcd", i.Sha256);
    }

    [Fact]
    public void NoUpdateWhenCurrent() => Assert.Null(Updater.ParseLatest(Json, new Version(1, 2, 0)));

    [Fact]
    public void RejectsMissingDigest() =>
        Assert.Null(Updater.ParseLatest(Json.Replace("\"digest\":\"sha256:abcd\",", ""), new Version(1, 0, 0)));

    [Fact]
    public void RejectsForeignHost() =>
        Assert.Null(Updater.ParseLatest(Json.Replace("github.com/Drakkkkon", "evil.example/Drakkkkon"), new Version(1, 0, 0)));

    [Theory]
    [InlineData("https://github.com/a", true)]
    [InlineData("https://objects.githubusercontent.com/a", true)]
    [InlineData("http://github.com/a", false)]
    [InlineData("https://github.com.evil.com/a", false)]
    [InlineData("https://evilgithubusercontent.com/a", false)]
    public void HostCheck(string url, bool ok) => Assert.Equal(ok, Updater.HostOk(new Uri(url)));
}

public class FormatTests
{
    [Fact]
    public void FormatsSizes()
    {
        Assert.Equal("512 Б", Format.Size(512));
        Assert.Equal("2 КБ", Format.Size(2048));
        Assert.Equal("5 МБ", Format.Size(5L << 20));
        Assert.Equal("1,5 ГБ", Format.Size((3L << 30) / 2));
    }
}

public class MoreCoreTests
{
    [Fact]
    public void TreeMapFillsBoundsWithoutOverlap()
    {
        var sizes = new double[] { 600, 300, 200, 100, 50, 0, 25 };
        var b = new RectD(0, 0, 800, 500);
        var r = TreeMap.Layout(sizes, b);
        double area = 0;
        for (int i = 0; i < sizes.Length; i++)
        {
            if (sizes[i] <= 0) { Assert.Equal(0, r[i].W * r[i].H); continue; }
            Assert.True(r[i].X >= -1e-6 && r[i].Y >= -1e-6 && r[i].X + r[i].W <= 800 + 1e-6 && r[i].Y + r[i].H <= 500 + 1e-6);
            area += r[i].W * r[i].H;
        }

        Assert.Equal(800 * 500, area, 3);
        Assert.True(r[0].W * r[0].H > r[1].W * r[1].H);
    }

    [Fact]
    public void WipeRemovesFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "moe_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var f = Path.Combine(dir, "a.txt");
        File.WriteAllText(f, "secret");
        var res = Cleaner.Run(new[] { new Item(f, 6, Mode.Recycle) }, new List<Root> { new Root(dir) }, new List<string>(), null, true);
        Assert.False(File.Exists(f));
        Assert.Equal(1, res.Count);
        Directory.Delete(dir);
    }

    [Fact]
    public void CleanerRefusesProtectedAndOutsidePaths()
    {
        var dir = Path.Combine(Path.GetTempPath(), "moe_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var exe = Path.Combine(dir, "a.exe");
        File.WriteAllText(exe, "x");
        var res = Cleaner.Run(new[] { new Item(exe, 1, Mode.Delete) }, new List<Root> { new Root(dir) }, new List<string>());
        Assert.True(File.Exists(exe));
        Assert.Equal(1, res.Skipped);
        File.Delete(exe);
        Directory.Delete(dir);
    }

    [Fact]
    public void SettingsRoundTrip()
    {
        var old = Settings.FilePath;
        Settings.FilePath = Path.Combine(Path.GetTempPath(), "moe_set_" + Guid.NewGuid().ToString("N"), "s.json");
        try
        {
            new Settings { Background = true, AutoClean = true }.Save();
            var s = Settings.Load();
            Assert.True(s.Background && s.AutoClean);
        }
        finally
        {
            Settings.FilePath = old;
        }
    }
}
