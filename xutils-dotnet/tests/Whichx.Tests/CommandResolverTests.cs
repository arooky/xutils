using Whichx;

namespace Whichx.Tests;

/// <summary>
/// 假文件探测：纯内存模拟，可在任意平台单测全部平台规则（设计文档 §9）。
/// windowsSemantics=true 时文件与目录匹配大小写不敏感（模拟 Windows 文件系统裁决）。
/// </summary>
internal sealed class FakeProbe(bool windowsSemantics) : IExecutableProbe
{
    private readonly HashSet<string> _dirs = new(Comparer(windowsSemantics));
    private readonly HashSet<string> _executables = new(Comparer(windowsSemantics));

    private static StringComparer Comparer(bool windowsSemantics)
        => windowsSemantics ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public FakeProbe WithDir(string directory)
    {
        _dirs.Add(directory);
        return this;
    }

    public FakeProbe WithExecutable(string fullPath)
    {
        _executables.Add(fullPath);
        return this;
    }

    public string? ResolveDirectory(string directory) => _dirs.Contains(directory) ? directory : null;

    public bool IsExecutableFile(string fullPath) => _executables.Contains(fullPath);
}

/// <summary>CommandResolver 纯函数核心单测（设计文档 §2.2 / §5 平台规则全覆盖）。</summary>
public class CommandResolverTests
{
    // ---- SplitPathEntries：PATH 拆分（§5） ----

    [Fact]
    public void SplitPathEntries_Windows_QuotedSemicolonNotSeparator()
    {
        // 引号内的 ; 不作分隔符；引号本身剥离（Windows PATH 语义）
        IReadOnlyList<string> entries = CommandResolver.SplitPathEntries(
            "\"C:\\Pro;gram\\bin\";C:\\W", isWindows: true);
        Assert.Equal(["C:\\Pro;gram\\bin", "C:\\W"], entries);
    }

    [Fact]
    public void SplitPathEntries_Windows_EmptyItemsSkipped()
    {
        // 空项（连续分隔符产生）跳过、不占序号（§2.2）
        IReadOnlyList<string> entries = CommandResolver.SplitPathEntries(
            "C:\\a;;C:\\b;", isWindows: true);
        Assert.Equal(["C:\\a", "C:\\b"], entries);
    }

    [Fact]
    public void SplitPathEntries_Windows_EmptyQuotedItemSkipped()
    {
        // 引号剥掉后的空项与连续分隔符一样跳过、不占序号
        IReadOnlyList<string> entries = CommandResolver.SplitPathEntries(
            @"C:\a;"""";C:\b", isWindows: true);
        Assert.Equal([@"C:\a", @"C:\b"], entries);
    }

    [Fact]
    public void SplitPathEntries_Unix_ColonSplit()
    {
        IReadOnlyList<string> entries = CommandResolver.SplitPathEntries(
            "/usr/bin::/bin", isWindows: false);
        Assert.Equal(["/usr/bin", "/bin"], entries);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void SplitPathEntries_NullOrEmpty_ReturnsEmpty(string? raw)
    {
        Assert.Empty(CommandResolver.SplitPathEntries(raw, isWindows: true));
        Assert.Empty(CommandResolver.SplitPathEntries(raw, isWindows: false));
    }

    // ---- ParsePathExt：PATHEXT 解析（§5） ----

    [Fact]
    public void ParsePathExt_Null_FallsBackToWindowsDefault()
    {
        IReadOnlyList<string> exts = CommandResolver.ParsePathExt(null);
        Assert.Equal(".COM", exts[0]);
        Assert.Equal(".EXE", exts[1]);
        Assert.Contains(".MSC", exts);
    }

    [Fact]
    public void ParsePathExt_PreservesDeclaredOrderAndCase()
    {
        // 按实际声明序与声明大小写保留（§5 定稿：不采用固定序）
        Assert.Equal([".exe", ".CmD"], CommandResolver.ParsePathExt(".exe;.CmD"));
        Assert.Equal([".CmD", ".exe"], CommandResolver.ParsePathExt(".CmD;.exe"));
    }

    [Fact]
    public void ParsePathExt_AddsMissingDotAndSkipsBlanks()
    {
        Assert.Equal([".EXE", ".BAT"], CommandResolver.ParsePathExt("EXE;;.BAT; "));
    }

    // ---- ValidateCommandName：非法命令名 → 退出码 3 语义（§2.2） ----

    [Theory]
    [InlineData("", true)]
    [InlineData("", false)]
    [InlineData("bin/dotnet", true)]
    [InlineData("bin/dotnet", false)]
    [InlineData(@"bin\dotnet", true)]
    [InlineData(@"bin\dotnet", false)]
    [InlineData("C:foo", true)]     // 盘符（仅 Windows 规则）
    [InlineData("a<b", true)]       // Windows 非法文件名字符
    [InlineData("a:b", true)]
    public void ValidateCommandName_Invalid_ThrowsExit3(string name, bool isWindows)
    {
        WhichxException e = Assert.Throws<WhichxException>(
            () => CommandResolver.ValidateCommandName(name, isWindows));
        Assert.Equal("invalid_command_name", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    [Fact]
    public void ValidateCommandName_UnixAllowsColonAndWindowsSpecials()
    {
        // Unix 上 ':' '<' 等是合法文件名字符，不按 Windows 规则拒绝
        CommandResolver.ValidateCommandName("C:foo", isWindows: false);
        CommandResolver.ValidateCommandName("a<b", isWindows: false);
    }

    // ---- Resolve：Windows PATHEXT 匹配规则（§5 ①②③） ----

    [Fact]
    public void Resolve_Windows_SameDirFollowsPathExtDeclaredOrder()
    {
        FakeProbe probe = new FakeProbe(windowsSemantics: true)
            .WithDir(@"C:\t")
            .WithExecutable(@"C:\t\tool.CMD")
            .WithExecutable(@"C:\t\tool.EXE");
        ResolveResult r = CommandResolver.Resolve(
            "tool", [@"C:\t"], [".CMD", ".EXE"], isWindows: true, probe, @"C:\cwd");
        Assert.Equal([@"C:\t\tool.CMD", @"C:\t\tool.EXE"], r.Candidates.Select(c => c.Path));
        Assert.Equal(@"C:\t\tool.CMD", r.Selected);

        // 反转声明序 → 候选次序随之反转
        ResolveResult reversed = CommandResolver.Resolve(
            "tool", [@"C:\t"], [".EXE", ".CMD"], isWindows: true, probe, @"C:\cwd");
        Assert.Equal(@"C:\t\tool.EXE", reversed.Selected);
    }

    [Fact]
    public void Resolve_Windows_NoDotName_DoesNotMatchExtensionlessFile()
    {
        // 规则 ①：不含 . → 不命中无扩展名同名文件（shell 不会执行它）
        FakeProbe probe = new FakeProbe(windowsSemantics: true)
            .WithDir(@"C:\t")
            .WithExecutable(@"C:\t\tool");
        ResolveResult r = CommandResolver.Resolve(
            "tool", [@"C:\t"], [".EXE"], isWindows: true, probe, @"C:\cwd");
        Assert.Null(r.Selected);
        Assert.Empty(r.Candidates);
    }

    [Fact]
    public void Resolve_Windows_NameWithPathExtExtension_ExactMatchOnly()
    {
        // 规则 ②：已含 PATHEXT 内扩展名（大小写不敏感）→ 仅精确匹配，不再追加扩展
        FakeProbe probe = new FakeProbe(windowsSemantics: true)
            .WithDir(@"C:\t")
            .WithExecutable(@"C:\t\tool.exe")
            .WithExecutable(@"C:\t\tool.exe.EXE");
        ResolveResult r = CommandResolver.Resolve(
            "tool.exe", [@"C:\t"], [".EXE"], isWindows: true, probe, @"C:\cwd");
        Assert.Equal([@"C:\t\tool.exe"], r.Candidates.Select(c => c.Path));
    }

    [Fact]
    public void Resolve_Windows_UnknownExtension_ExactFirstThenPathExt()
    {
        // 规则 ③：含 . 但尾段不在 PATHEXT → 先精确匹配、再按 PATHEXT 序追加
        FakeProbe probe = new FakeProbe(windowsSemantics: true)
            .WithDir(@"C:\t")
            .WithExecutable(@"C:\t\foo.bar")
            .WithExecutable(@"C:\t\foo.bar.EXE");
        ResolveResult r = CommandResolver.Resolve(
            "foo.bar", [@"C:\t"], [".EXE"], isWindows: true, probe, @"C:\cwd");
        Assert.Equal([@"C:\t\foo.bar", @"C:\t\foo.bar.EXE"], r.Candidates.Select(c => c.Path));
    }

    [Fact]
    public void Resolve_Windows_CaseInsensitiveHit_KeepsLexicalName()
    {
        // 大小写不敏感命中；输出为词法拼接，不还原真实大小写（§2.2 / §5）
        FakeProbe probe = new FakeProbe(windowsSemantics: true)
            .WithDir(@"C:\t")
            .WithExecutable(@"C:\t\TOOL.EXE");
        ResolveResult r = CommandResolver.Resolve(
            "tool", [@"C:\t"], [".exe"], isWindows: true, probe, @"C:\cwd");
        Assert.Equal(@"C:\t\tool.exe", r.Selected);
    }

    // ---- Resolve：Unix 规则（§5） ----

    [Fact]
    public void Resolve_Unix_CaseSensitiveExactNameOnly()
    {
        FakeProbe probe = new FakeProbe(windowsSemantics: false)
            .WithDir("/d")
            .WithExecutable("/d/Tool");
        Assert.Null(CommandResolver.Resolve("tool", ["/d"], [], isWindows: false, probe, "/cwd").Selected);
        Assert.Equal("/d/Tool", CommandResolver.Resolve("Tool", ["/d"], [], isWindows: false, probe, "/cwd").Selected);
    }

    [Fact]
    public void Resolve_Unix_NonExecutableFileNotCandidate()
    {
        // 无 x 位的同名文件不列入候选（探测接口裁决，此处模拟其返回 false）
        FakeProbe probe = new FakeProbe(windowsSemantics: false)
            .WithDir("/d");
        Assert.Null(CommandResolver.Resolve("tool", ["/d"], [], isWindows: false, probe, "/cwd").Selected);
    }

    // ---- Resolve：PATH 目录序与序号（§2.2） ----

    [Fact]
    public void Resolve_DirectoryOrderDominatesPathExtOrder()
    {
        // 候选次序 = PATH 目录序优先，同目录内才按 PATHEXT 声明序
        FakeProbe probe = new FakeProbe(windowsSemantics: true)
            .WithDir(@"C:\a").WithDir(@"C:\b")
            .WithExecutable(@"C:\a\tool.CMD")
            .WithExecutable(@"C:\b\tool.EXE");
        ResolveResult r = CommandResolver.Resolve(
            "tool", [@"C:\a", @"C:\b"], [".EXE", ".CMD"], isWindows: true, probe, @"C:\cwd");
        Assert.Equal([@"C:\a\tool.CMD", @"C:\b\tool.EXE"], r.Candidates.Select(c => c.Path));
        Assert.Equal([1, 2], r.Candidates.Select(c => c.PathIndex));
    }

    [Fact]
    public void Resolve_MissingDirSkippedButPathIndexPreserved()
    {
        // 无效/不存在目录静默跳过，但命中目录的 PATH 序号保持真实位置
        FakeProbe probe = new FakeProbe(windowsSemantics: true)
            .WithDir(@"C:\b")
            .WithExecutable(@"C:\b\tool.EXE");
        ResolveResult r = CommandResolver.Resolve(
            "tool", [@"C:\gone", @"C:\b"], [".EXE"], isWindows: true, probe, @"C:\cwd");
        Assert.Equal(2, Assert.Single(r.Candidates).PathIndex);
    }

    [Fact]
    public void Resolve_DuplicatePathDirs_HitsKeptInOrder()
    {
        // 重复 PATH 目录导致的重复命中原样保留（反映真实搜索次序）
        FakeProbe probe = new FakeProbe(windowsSemantics: true)
            .WithDir(@"C:\a")
            .WithExecutable(@"C:\a\tool.EXE");
        ResolveResult r = CommandResolver.Resolve(
            "tool", [@"C:\a", @"C:\a"], [".EXE"], isWindows: true, probe, @"C:\cwd");
        Assert.Equal(2, r.Candidates.Length);
        Assert.Equal([1, 2], r.Candidates.Select(c => c.PathIndex));
        Assert.Equal(r.Candidates[0].Path, r.Selected);
    }

    [Fact]
    public void Resolve_RelativeDirectory_IsLexicalAbsoluteAgainstCwd_SelectedIsFirst()
    {
        // 探针只登记绝对路径。期望字面量手写，不用 JoinLexical 生成。
        Assert.NotEqual(@"C:\work", Environment.CurrentDirectory);
        FakeProbe win = new FakeProbe(windowsSemantics: true)
            .WithDir(@"C:\work")
            .WithExecutable(@"C:\work\probe.EXE");
        ResolveResult winResult = CommandResolver.Resolve(
            "probe", ["."], [".EXE"], isWindows: true, win, @"C:\work");
        Assert.Equal(@"C:\work\probe.EXE", winResult.Selected);
        Assert.Equal(@"C:\work", Assert.Single(winResult.Candidates).Directory);
        Assert.Equal(winResult.Candidates[0].Path, winResult.Selected);

        FakeProbe relativeOnly = new FakeProbe(windowsSemantics: true)
            .WithDir(".")
            .WithExecutable(@".\probe.EXE");
        Assert.Null(CommandResolver.Resolve(
            "probe", ["."], [".EXE"], isWindows: true, relativeOnly, @"C:\work").Selected);

        FakeProbe unix = new FakeProbe(windowsSemantics: false)
            .WithDir("/work")
            .WithExecutable("/work/tool");
        ResolveResult unixResult = CommandResolver.Resolve(
            "tool", ["."], [], isWindows: false, unix, "/work");
        Assert.Equal("/work/tool", unixResult.Selected);
        Assert.Equal("/work", unixResult.Candidates[0].Directory);
        Assert.Equal(unixResult.Candidates[0].Path, unixResult.Selected);

        // 绝对目录保持正斜杠；无尾分隔符时拼接使用平台分隔符，目录本身不改成反斜杠
        FakeProbe slashStyle = new FakeProbe(windowsSemantics: true)
            .WithDir("C:/bin")
            .WithExecutable("C:/bin\\t.exe");
        ResolveResult kept = CommandResolver.Resolve(
            "t", ["C:/bin"], [".exe"], isWindows: true, slashStyle, @"D:\other");
        Assert.Equal("C:/bin\\t.exe", kept.Selected);
        Assert.Equal("C:/bin", kept.Candidates[0].Directory);
    }

    [Fact]
    public void LexicalAbsolute_AnchorsDotParentAndDriveRelative_LeavesAbsoluteUntouched()
    {
        Assert.Equal(@"C:\work", CommandResolver.LexicalAbsolute(@"C:\work", ".", true));
        Assert.Equal(@"C:\work\quoted bin", CommandResolver.LexicalAbsolute(@"C:\work", "quoted bin", true));
        Assert.Equal(@"C:\work", CommandResolver.LexicalAbsolute(@"C:\work\sub", "..", true));
        Assert.Equal(@"C:\", CommandResolver.LexicalAbsolute(@"C:\work", @"..\..", true));
        Assert.Equal(@"C:\bin", CommandResolver.LexicalAbsolute(@"C:\work\sub", @"\bin", true));
        Assert.Equal(@"C:\work\foo", CommandResolver.LexicalAbsolute(@"C:\work", "C:foo", true));
        Assert.Equal(@"D:\foo", CommandResolver.LexicalAbsolute(@"C:\work", "D:foo", true));
        Assert.Equal("C:/bin/", CommandResolver.AbsolutizeDirectory(@"C:\work", "C:/bin/", true));
        Assert.Equal("/work/bin", CommandResolver.LexicalAbsolute("/work", "./bin", false));
        Assert.Equal("/work", CommandResolver.LexicalAbsolute("/work/sub", "..", false));
        Assert.Equal("/", CommandResolver.LexicalAbsolute("/work", "../..", false));
        Assert.Equal(".", CommandResolver.AbsolutizeDirectory("", ".", true));
    }

    [Fact]
    public void LexicalAbsolute_Unix_BackslashIsLiteral_NotASeparator()
    {
        // 平台注入，不是 Unix 文件系统实跑。期望字面量手写。
        Assert.Equal(@"/tmp/w/bin\tools", CommandResolver.LexicalAbsolute("/tmp/w", @"bin\tools", false));
        Assert.Equal(@"/tmp/w\x/bin", CommandResolver.LexicalAbsolute(@"/tmp/w\x", "bin", false));
        Assert.Equal(@"/tmp/w/bin\tools", CommandResolver.LexicalAbsolute("/tmp/w", @"./bin\tools", false));
        Assert.Equal("/tmp/w/b", CommandResolver.LexicalAbsolute("/tmp/w/a", "../b", false));
        Assert.Equal("/usr/bin", CommandResolver.AbsolutizeDirectory("/tmp/w", "/usr/bin", false));
        Assert.Equal(@"/tmp/w\/tool", CommandResolver.JoinLexical(@"/tmp/w\", "tool", false));

        FakeProbe probe = new FakeProbe(windowsSemantics: false)
            .WithDir(@"/tmp/w\x/bin\tools")
            .WithExecutable(@"/tmp/w\x/bin\tools/tool");
        ResolveResult hit = CommandResolver.Resolve(
            "tool", [@"bin\tools"], [], isWindows: false, probe, @"/tmp/w\x");
        Assert.Equal(@"/tmp/w\x/bin\tools/tool", hit.Selected);
        Assert.Equal(@"/tmp/w\x/bin\tools", hit.Candidates[0].Directory);

        FakeProbe trailing = new FakeProbe(windowsSemantics: false)
            .WithDir(@"/tmp/w/bin\")
            .WithExecutable(@"/tmp/w/bin\/tool");
        Assert.Equal(@"/tmp/w/bin\/tool", CommandResolver.Resolve(
            "tool", [@"bin\"], [], isWindows: false, trailing, "/tmp/w").Selected);
    }

    [Fact]
    public void LexicalAbsolute_Windows_DoubleSeparatorDriveAndUncStay()
    {
        Assert.Equal(@"C:\work\foo\bar", CommandResolver.LexicalAbsolute(@"C:\work", @"foo\\bar", true));
        Assert.Equal(@"C:\work\foo\bar", CommandResolver.LexicalAbsolute(@"C:\work", "foo//bar", true));
        Assert.Equal(@"\\server\share\b", CommandResolver.LexicalAbsolute(@"\\server\share\a", @"..\b", true));
        Assert.Equal(@"\\server\share\bin", CommandResolver.AbsolutizeDirectory(@"C:\work", @"\\server\share\bin", true));
        Assert.Equal(@"C:\bin\t.exe", CommandResolver.JoinLexical(@"C:\bin\", "t.exe", true));
        Assert.Equal(@"\\server\share\bin\t.exe", CommandResolver.JoinLexical(@"\\server\share\bin\", "t.exe", true));
    }

    [Fact]
    public void Resolve_EmptyPath_NoCandidates()
    {
        ResolveResult r = CommandResolver.Resolve(
            "tool", [], [".EXE"], isWindows: true, new FakeProbe(windowsSemantics: true), @"C:\cwd");
        Assert.Null(r.Selected);
        Assert.Empty(r.Candidates);
    }

    [Fact]
    public void Resolve_UnicodeDirectoryAndName()
    {
        // 命令名与 PATH 中的 Unicode（中文、空格）原样处理（§5 编码）
        FakeProbe probe = new FakeProbe(windowsSemantics: true)
            .WithDir(@"D:\工 具")
            .WithExecutable(@"D:\工 具\度量.EXE");
        ResolveResult r = CommandResolver.Resolve(
            "度量", [@"D:\工 具"], [".EXE"], isWindows: true, probe, @"C:\cwd");
        Assert.Equal(@"D:\工 具\度量.EXE", r.Selected);
    }

    // ---- JoinLexical：词法拼接（§5） ----

    [Theory]
    [InlineData(@"C:\bin", "t.exe", true, @"C:\bin\t.exe")]
    [InlineData(@"C:\bin\", "t.exe", true, @"C:\bin\t.exe")]   // 尾分隔符不重复追加
    [InlineData("C:/bin/", "t.exe", true, "C:/bin/t.exe")]     // 不做风格转换
    [InlineData("/usr/bin", "t", false, "/usr/bin/t")]
    [InlineData("/usr/bin/", "t", false, "/usr/bin/t")]
    [InlineData("/tmp/w\\", "tool", false, "/tmp/w\\/tool")]
    public void JoinLexical_HandlesTrailingSeparator(string dir, string file, bool isWindows, string expected)
        => Assert.Equal(expected, CommandResolver.JoinLexical(dir, file, isWindows));
}
