using Whichx;

namespace Whichx.Tests;

/// <summary>PathDiagnostics 纯函数核心单测（设计文档 §2.2 path 规则）。</summary>
public class PathDiagnosticsTests
{
    // ---- NormalizeForComparison：纯词法规范化（§2.2） ----

    [Theory]
    [InlineData(@"C:\A\", "c:/a", true)]       // 大小写 + / \ 差异 + 尾分隔符
    [InlineData(@"C:\Windows", @"C:\WINDOWS\", true)]
    [InlineData("/usr/bin/", "/usr/bin", false)] // Unix 仅归一化尾分隔符
    public void NormalizeForComparison_EquivalentEntries(string a, string b, bool isWindows)
        => Assert.Equal(
            PathDiagnostics.NormalizeForComparison(a, isWindows),
            PathDiagnostics.NormalizeForComparison(b, isWindows));

    [Fact]
    public void NormalizeForComparison_UnixCaseSensitive()
        => Assert.NotEqual(
            PathDiagnostics.NormalizeForComparison("/a", isWindows: false),
            PathDiagnostics.NormalizeForComparison("/A", isWindows: false));

    [Fact]
    public void NormalizeForComparison_RootKeepsOneSeparator()
    {
        // 整项皆为分隔符时保留一个（如根 "/"），避免归一化为空串
        Assert.Equal("/", PathDiagnostics.NormalizeForComparison("/", isWindows: false));
        Assert.Equal("/", PathDiagnostics.NormalizeForComparison("//", isWindows: false));
    }

    [Fact]
    public void NormalizeForComparison_DriveLetterAndDriveRootDistinct()
    {
        // `C:`（盘符当前目录）与 `C:\`（盘根）语义不同，不得归一化为同值
        Assert.NotEqual(
            PathDiagnostics.NormalizeForComparison("C:", isWindows: true),
            PathDiagnostics.NormalizeForComparison(@"C:\", isWindows: true));
        // 盘根的大小写与 / \ 变体仍判为同值
        Assert.Equal(
            PathDiagnostics.NormalizeForComparison(@"C:\", isWindows: true),
            PathDiagnostics.NormalizeForComparison("c:/", isWindows: true));
        // 盘符当前目录自身的大小写变体同值
        Assert.Equal(
            PathDiagnostics.NormalizeForComparison("C:", isWindows: true),
            PathDiagnostics.NormalizeForComparison("c:", isWindows: true));
    }

    [Fact]
    public void Analyze_DriveLetterAndDriveRoot_NotDuplicates()
    {
        // ["C:", "C:\\"] 不判重；尾分隔符变体 "C:\\\\" 仍与盘根判重
        FakeProbe probe = new FakeProbe(windowsSemantics: true).WithDir("C:").WithDir(@"C:\");
        PathReportResult r = PathDiagnostics.Analyze(["C:", @"C:\", @"C:\\"], isWindows: true, probe);
        Assert.Equal([null, null, 2], r.Entries.Select(e => e.DuplicateOf));
        Assert.Equal(1, r.DuplicateCount);
    }

    // ---- Analyze：缺失与重复检查 ----

    [Fact]
    public void Analyze_MissingDirDetected()
    {
        FakeProbe probe = new FakeProbe(windowsSemantics: true).WithDir(@"C:\ok");
        PathReportResult r = PathDiagnostics.Analyze([@"C:\ok", @"C:\gone"], isWindows: true, probe);
        Assert.Equal([true, false], r.Entries.Select(e => e.Exists));
        Assert.Equal(1, r.MissingCount);
        Assert.Equal(0, r.DuplicateCount);
    }

    [Fact]
    public void Analyze_WindowsDuplicate_CaseSlashAndTrailingSeparator()
    {
        // Windows：大小写不敏感 + / \ 等价 + 尾分隔符归一化 → 判为重复
        FakeProbe probe = new FakeProbe(windowsSemantics: true).WithDir(@"C:\W");
        PathReportResult r = PathDiagnostics.Analyze([@"C:\W", "c:/w/"], isWindows: true, probe);
        Assert.Null(r.Entries[0].DuplicateOf);
        Assert.Equal(1, r.Entries[1].DuplicateOf);
        Assert.Equal(1, r.DuplicateCount);
    }

    [Fact]
    public void Analyze_UnixCaseDiffersNotDuplicate()
    {
        FakeProbe probe = new FakeProbe(windowsSemantics: false).WithDir("/a").WithDir("/A");
        PathReportResult r = PathDiagnostics.Analyze(["/a", "/A"], isWindows: false, probe);
        Assert.Equal(0, r.DuplicateCount);
        Assert.All(r.Entries, e => Assert.Null(e.DuplicateOf));
    }

    [Fact]
    public void Analyze_DuplicateOfPointsToFirstOccurrence()
    {
        FakeProbe probe = new FakeProbe(windowsSemantics: false).WithDir("/a").WithDir("/b");
        PathReportResult r = PathDiagnostics.Analyze(["/a", "/b", "/a", "/a/"], isWindows: false, probe);
        Assert.Equal([null, null, 1, 1], r.Entries.Select(e => e.DuplicateOf));
        Assert.Equal(2, r.DuplicateCount);
    }

    [Fact]
    public void Analyze_EntryCanBeBothMissingAndDuplicate()
    {
        // 同一不存在目录出现两次：第二项同时计入 missing 与 duplicate
        FakeProbe probe = new FakeProbe(windowsSemantics: false);
        PathReportResult r = PathDiagnostics.Analyze(["/gone", "/gone"], isWindows: false, probe);
        Assert.Equal(2, r.MissingCount);
        Assert.Equal(1, r.DuplicateCount);
        PathEntry second = r.Entries[1];
        Assert.False(second.Exists);
        Assert.Equal(1, second.DuplicateOf);
    }

    [Fact]
    public void Analyze_EmptyEntries_ZeroCountsAndSeparatorByPlatform()
    {
        FakeProbe probe = new FakeProbe(windowsSemantics: true);
        PathReportResult win = PathDiagnostics.Analyze([], isWindows: true, probe);
        PathReportResult unix = PathDiagnostics.Analyze([], isWindows: false, probe);
        Assert.Empty(win.Entries);
        Assert.Equal(0, win.MissingCount + win.DuplicateCount);
        Assert.Equal(";", win.Separator);
        Assert.Equal(":", unix.Separator);
    }

    [Fact]
    public void Analyze_IndexIsOneBasedInOriginalOrder()
    {
        FakeProbe probe = new FakeProbe(windowsSemantics: false).WithDir("/a").WithDir("/b");
        PathReportResult r = PathDiagnostics.Analyze(["/a", "/b"], isWindows: false, probe);
        Assert.Equal([1, 2], r.Entries.Select(e => e.Index));
        Assert.Equal(["/a", "/b"], r.Entries.Select(e => e.Directory));
    }

    [Fact]
    public void Analyze_ProbeTargets_ExistenceUsesResolvedEntryDisplayKeepsRaw()
    {
        // 含占位符的目录项：存在性按展开后目录探测，显示与重复判定保持原样（设计文档 §2.2）
        FakeProbe probe = new FakeProbe(windowsSemantics: true).WithDir(@"C:\real");
        PathReportResult r = PathDiagnostics.Analyze(
            [@"%ROOT%", @"C:\gone"], [@"C:\real", @"C:\gone"], isWindows: true, probe);
        Assert.Equal(@"%ROOT%", r.Entries[0].Directory);
        Assert.True(r.Entries[0].Exists);
        Assert.False(r.Entries[1].Exists);
        Assert.Equal(1, r.MissingCount);
        Assert.Equal(0, r.DuplicateCount);
    }

    // ---- IsRelativeEntry：相对目录项判定（设计文档 §2.2，-v 提示的纯函数层） ----

    [Theory]
    [InlineData(".", true, true)]
    [InlineData("bin", true, true)]
    [InlineData("C:", true, true)]             // 盘符相对（盘符当前目录）
    [InlineData("C:tools", true, true)]
    [InlineData(@"\bin", true, true)]          // 根相对（缺盘符）
    [InlineData(@"C:\bin", true, false)]
    [InlineData("C:/bin", true, false)]
    [InlineData(@"\\server\share", true, false)]   // UNC
    [InlineData(".", false, true)]
    [InlineData("bin", false, true)]
    [InlineData("/usr/bin", false, false)]
    public void IsRelativeEntry_PlatformRules(string entry, bool isWindows, bool expected)
        => Assert.Equal(expected, PathDiagnostics.IsRelativeEntry(entry, isWindows));

    // ---- 统计行（提示性信息 → stderr，格式见 CommandRuntime.StatsLine） ----

    [Theory]
    [InlineData(0, 0, "no problems")]
    [InlineData(1, 0, "1 problem: 1 missing, 0 duplicate")]
    [InlineData(1, 1, "2 problems: 1 missing, 1 duplicate")]
    [InlineData(0, 3, "3 problems: 0 missing, 3 duplicate")]
    public void StatsLine_Format(int missing, int duplicate, string expected)
        => Assert.Equal(expected, CommandRuntime.StatsLine(new PathReportResult(";", [], missing, duplicate)));
}
