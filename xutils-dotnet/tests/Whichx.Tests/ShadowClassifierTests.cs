using Whichx;

namespace Whichx.Tests;

/// <summary>resolve --why 纯函数分类（设计文档 §2.8.3 / §2.8.4），零 I/O。</summary>
public class ShadowClassifierTests
{
    [Fact]
    public void Classify_SamePath_IsDuplicate()
    {
        var selected = new ResolveCandidate(@"C:\a\tool.exe", @"C:\a", 1);
        var other = new ResolveCandidate(@"C:\a\tool.exe", @"C:\a", 4);
        ShadowDto dto = ShadowClassifier.Classify(selected, other, isWindows: true);
        Assert.Equal(ShadowClassifier.KindDuplicatePathEntry, dto.Kind);
        Assert.Equal(1, dto.By);
    }

    [Fact]
    public void Classify_WindowsSameDirDifferentExt_IsLaterPathext()
    {
        var selected = new ResolveCandidate(@"C:\a\tool.exe", @"C:\a", 1);
        var other = new ResolveCandidate(@"C:\a\tool.cmd", @"C:\a", 1);
        ShadowDto dto = ShadowClassifier.Classify(selected, other, isWindows: true);
        Assert.Equal(ShadowClassifier.KindLaterPathext, dto.Kind);
    }

    [Fact]
    public void Classify_Windows_PathCaseDifference_IsDuplicate()
    {
        // 词法路径按 OrdinalIgnoreCase 比较；大小写不同仍是重复 PATH 命中，不是 later PATHEXT
        var selected = new ResolveCandidate(@"C:\A\tool.exe", @"C:\A", 1);
        var other = new ResolveCandidate(@"c:\a\tool.EXE", @"c:\a", 2);
        ShadowDto dto = ShadowClassifier.Classify(selected, other, isWindows: true);
        Assert.Equal(ShadowClassifier.KindDuplicatePathEntry, dto.Kind);
        Assert.Equal(1, dto.By);
    }

    [Fact]
    public void Classify_Unix_CaseDifference_IsLaterDirectory_NotPathext()
    {
        // Unix 大小写敏感：同名不同大小写的目录不是同一路径，也不会落到 later_pathext
        var selected = new ResolveCandidate("/Bin/tool", "/Bin", 1);
        var other = new ResolveCandidate("/bin/tool", "/bin", 2);
        ShadowDto dto = ShadowClassifier.Classify(selected, other, isWindows: false);
        Assert.Equal(ShadowClassifier.KindLaterPathDirectory, dto.Kind);
    }

    [Fact]
    public void Classify_LaterDirectory_IsLaterPathDirectory()
    {
        var selected = new ResolveCandidate("/usr/bin/tool", "/usr/bin", 1);
        var other = new ResolveCandidate("/usr/local/bin/tool", "/usr/local/bin", 2);
        ShadowDto dto = ShadowClassifier.Classify(selected, other, isWindows: false);
        Assert.Equal(ShadowClassifier.KindLaterPathDirectory, dto.Kind);
    }

    [Fact]
    public void SelectionOf_WindowsKeepsExtension_UnixNull()
    {
        SelectionDto? win = ShadowClassifier.SelectionOf(
            [new ResolveCandidate(@"C:\a\tool.exe", @"C:\a", 4)], isWindows: true);
        Assert.NotNull(win);
        Assert.Equal(4, win.PathIndex);
        Assert.Equal(".exe", win.Extension);

        SelectionDto? unix = ShadowClassifier.SelectionOf(
            [new ResolveCandidate("/usr/bin/tool", "/usr/bin", 2)], isWindows: false);
        Assert.NotNull(unix);
        Assert.Equal(2, unix.PathIndex);
        Assert.Null(unix.Extension);
    }

    [Fact]
    public void SelectionOf_Empty_IsNull()
    {
        Assert.Null(ShadowClassifier.SelectionOf([], isWindows: true));
    }

    [Fact]
    public void Lookup_WindowsInsertsAppPaths_UnixDoesNot()
    {
        LookupDto win = ShadowClassifier.Lookup(fromSnapshot: false, isWindows: true);
        Assert.Equal(ShadowClassifier.ScopeProcessPath, win.Scope);
        Assert.Equal(
            ["cwd", "app_paths", "shell_aliases", "shell_functions", "shell_builtins", "shell_hash", "empty_path_entries"],
            win.Skipped);

        LookupDto unix = ShadowClassifier.Lookup(fromSnapshot: true, isWindows: false);
        Assert.Equal(ShadowClassifier.ScopeEnvSnapshot, unix.Scope);
        Assert.DoesNotContain("app_paths", unix.Skipped);
        Assert.Equal(
            ["cwd", "shell_aliases", "shell_functions", "shell_builtins", "shell_hash", "empty_path_entries"],
            unix.Skipped);
    }
}
