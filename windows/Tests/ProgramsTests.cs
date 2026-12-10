using MoeOchistka.Core;
using Xunit;

namespace MoeOchistka.Tests;

public class ProgramsTests
{
    private static readonly string Win = Path.Combine(Path.GetTempPath(), "fakewin_" + Guid.NewGuid().ToString("N"));

    private static ProgramEntry P(string name, string? uninstall = "\"X:\\Apps\\Foo\\unins000.exe\" /SILENT", string publisher = "Foo Inc",
        bool sys = false, bool noRemove = false, string? parent = null, string? release = null, string? loc = null) =>
        new("id", name, "1.0", publisher, loc, null, uninstall, null, null, sys, noRemove, parent, release, "t");

    [Fact]
    public void OrdinaryProgramIsRemovable() =>
        Assert.Equal(ProgramClass.Removable, ProgramRules.Classify(P("Foo Player"), Win).Class);

    [Theory]
    [InlineData(true, null, null, "Foo")]
    [InlineData(false, "{ABC}", null, "Foo")]
    [InlineData(false, null, "Security Update", "Foo")]
    [InlineData(false, null, null, "KB5031356")]
    [InlineData(false, null, null, "Security Update for Microsoft Windows")]
    [InlineData(false, null, null, "")]
    public void SystemAndUpdatesAreHidden(bool sys, string? parent, string? release, string name) =>
        Assert.Equal(ProgramClass.Hidden, ProgramRules.Classify(P(name, sys: sys, parent: parent, release: release), Win).Class);

    [Theory]
    [InlineData("Microsoft Visual C++ 2015-2022 Redistributable (x64)")]
    [InlineData("Microsoft .NET Runtime - 8.0.1")]
    [InlineData("Microsoft Edge WebView2 Runtime")]
    [InlineData("NVIDIA Graphics Driver 551.23")]
    [InlineData("Драйвер устройства")]
    [InlineData("Intel(R) Chipset Device Software")]
    [InlineData("Microsoft Edge")]
    [InlineData("DirectX Runtime")]
    public void LibrariesAndDriversAreProtected(string name) =>
        Assert.Equal(ProgramClass.Protected, ProgramRules.Classify(P(name, publisher: "Microsoft Corporation"), Win).Class);

    [Fact]
    public void NoRemoveAndMissingUninstallerAreProtected()
    {
        Assert.Equal(ProgramClass.Protected, ProgramRules.Classify(P("Foo", noRemove: true), Win).Class);
        Assert.Equal(ProgramClass.Protected, ProgramRules.Classify(P("Foo", uninstall: null), Win).Class);
        Assert.Equal(ProgramClass.Protected, ProgramRules.Classify(P("Foo", uninstall: "cmd.exe /c del x"), Win).Class);
        Assert.Equal(ProgramClass.Protected, ProgramRules.Classify(P("Foo", uninstall: "powershell.exe -Command x"), Win).Class);
        Assert.Equal(ProgramClass.Protected, ProgramRules.Classify(P("Foo", uninstall: "MsiExec.exe /I{notaguid} /qn"), Win).Class);
    }

    [Fact]
    public void WindowsComponentsAndWindowsFolderAreProtected()
    {
        Assert.Equal(ProgramClass.Protected, ProgramRules.Classify(P("Windows Media Feature", publisher: "Microsoft Corporation"), Win).Class);
        Assert.Equal(ProgramClass.Protected, ProgramRules.Classify(P("Foo", loc: Path.Combine(Win, "System32", "Foo")), Win).Class);
        Assert.Equal(ProgramClass.Protected, ProgramRules.Classify(P("Foo", uninstall: "\"" + Path.Combine(Win, "foo", "unins.exe") + "\""), Win).Class);
    }

    [Fact]
    public void ParseUninstallForms()
    {
        var a = ProgramRules.ParseUninstall("\"C:\\Program Files\\Foo\\unins000.exe\" /SILENT", Win)!;
        Assert.Equal("C:\\Program Files\\Foo\\unins000.exe", a.File);
        Assert.Equal("/SILENT", a.Arguments);
        var b = ProgramRules.ParseUninstall("C:\\Program Files\\Foo\\uninstall.exe -x", Win)!;
        Assert.Equal("C:\\Program Files\\Foo\\uninstall.exe", b.File);
        Assert.Equal("-x", b.Arguments);
        var m = ProgramRules.ParseUninstall("MsiExec.exe /I{12345678-1234-1234-1234-123456789ABC}", Win)!;
        Assert.Equal("/x {12345678-1234-1234-1234-123456789ABC}", m.Arguments);
        Assert.EndsWith("msiexec.exe", m.File);
        Assert.Null(ProgramRules.ParseUninstall("MsiExec.exe /X{12345678-1234-1234-1234-123456789ABC} /qn REBOOT=ReallySuppress", Win));
        Assert.Null(ProgramRules.ParseUninstall("msiexec.exe /i evil.msi", Win));
        Assert.Null(ProgramRules.ParseUninstall("", Win));
        Assert.Null(ProgramRules.ParseUninstall("\"unterminated.exe", Win));
        Assert.Null(ProgramRules.ParseUninstall("something without exe", Win));
        Assert.Null(ProgramRules.ParseUninstall("\"C:\\x.bat\"", Win));
        Assert.Null(ProgramRules.ParseUninstall("rundll32.exe shell32.dll,Control_RunDLL", Win));
    }

    [Fact]
    public void InstallDirRules()
    {
        var root = Path.Combine(Path.GetTempPath(), "moe_prog_" + Guid.NewGuid().ToString("N"));
        var pf = Path.Combine(root, "Program Files");
        var app = Path.Combine(pf, "App");
        Directory.CreateDirectory(app);
        try
        {
            var broad = new List<string> { pf, root };
            var roots = new List<string> { pf };
            bool Exists(string d) => Directory.Exists(d);
            ProgramEntry E(string? loc, string? icon, string? un = null) =>
                new("i", "A", "1", "p", loc, icon, un, null, null, false, false, null, null, "t");

            Assert.Equal(Policy.Norm(app), ProgramRules.InstallDir(E(app, null), broad, roots, Exists));
            Assert.Null(ProgramRules.InstallDir(E(pf, null), broad, roots, Exists));
            Assert.Null(ProgramRules.InstallDir(E(Path.Combine(root, "missing"), null), broad, roots, Exists));
            Assert.Equal(Policy.Norm(app), ProgramRules.InstallDir(E(null, "\"" + Path.Combine(app, "a.exe") + "\",0"), broad, roots, Exists));
            Assert.Equal(Policy.Norm(app), ProgramRules.InstallDir(E(null, null, "\"" + Path.Combine(app, "unins.exe") + "\" /S"), broad, roots, Exists));

            var outside = Path.Combine(root, "Other");
            Directory.CreateDirectory(outside);
            Assert.Null(ProgramRules.InstallDir(E(null, Path.Combine(outside, "a.exe")), broad, roots, Exists));
            Assert.Null(ProgramRules.InstallDir(E(null, Path.Combine(pf, "a.exe")), broad, roots, Exists));
            Assert.Null(ProgramRules.InstallDir(E(@"\\server\share\app", null), broad, roots, Exists));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void FolderSizeCountsFiles()
    {
        var d = Path.Combine(Path.GetTempPath(), "moe_sz_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(d, "sub"));
        File.WriteAllBytes(Path.Combine(d, "a.bin"), new byte[1000]);
        File.WriteAllBytes(Path.Combine(d, "sub", "b.bin"), new byte[234]);
        try
        {
            Assert.Equal(1234, ProgramRules.FolderSize(d, CancellationToken.None));
        }
        finally
        {
            Directory.Delete(d, true);
        }
    }
}

public class DonutTests
{
    private static MapNode N(string n, long s) => new(n, "/x/" + n, s, true);

    [Fact]
    public void SlicesCoverCircleAndMergeRest()
    {
        var nodes = Enumerable.Range(1, 15).Select(i => N("d" + i, i * 100L)).ToList();
        var sl = Donut.Build(nodes, 10);
        Assert.Equal(11, sl.Count);
        Assert.True(sl[^1].IsOther);
        Assert.Equal(5, sl[^1].Count);
        Assert.Equal(nodes.Sum(n => n.Size), sl.Sum(s => s.Size));
        Assert.InRange(sl.Sum(s => s.SweepDeg), 359.0, 360.0);
        Assert.InRange(sl.Sum(s => s.Percent), 99.9, 100.1);
        Assert.Equal("d15", sl[0].Name);
        for (int i = 1; i < sl.Count; i++) Assert.True(sl[i].StartDeg >= sl[i - 1].StartDeg);
    }

    [Fact]
    public void SingleItemDoesNotMakeDegenerateArc()
    {
        var sl = Donut.Build(new[] { N("only", 5) });
        Assert.Single(sl);
        Assert.True(sl[0].SweepDeg <= Donut.MaxSweep);
    }

    [Fact]
    public void EmptyAndZeroSizesGiveNoSlices()
    {
        Assert.Empty(Donut.Build(new List<MapNode>()));
        Assert.Empty(Donut.Build(new[] { N("z", 0) }));
    }

    [Fact]
    public void HintsForKnownNames()
    {
        Assert.NotNull(FolderHints.Describe("AppData", true));
        Assert.NotNull(FolderHints.Describe("pagefile.sys", false));
        Assert.NotNull(FolderHints.Describe("movie.mkv", false));
        Assert.Null(FolderHints.Describe("мой проект", true));
    }
}
