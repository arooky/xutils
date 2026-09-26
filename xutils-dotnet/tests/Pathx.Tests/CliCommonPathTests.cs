using Pathx;

namespace Pathx.Tests;

/// <summary>
/// commonpath 的命令级测试（设计文档 §2.9，v0.7）：--help 三条示例即契约（conventions §6），
/// 逐条配人类轨 + --json 轨 golden；另覆盖退出码边界（&lt;2 条 / 非 - 传 --read0 / --as 非法值 / -0 --json → 2，
/// 空路径与混用绝对/相对 → 3，无公共目录 → 1）、stdin 聚合非 JSONL、-0 的 NUL 结尾。
/// JSON golden 断言完整单行 envelope；version 沿用当前 ToolVersion。
/// </summary>
public class CommonPathCliTests
{
    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    private const string Version = JsonOut.ToolVersion;

    private static string OkEnvelope(string resultJson)
        => $$$"""{"tool":"pathx","version":"{{{Version}}}","command":"commonpath","ok":true,"result":{{{resultJson}}},"error":null}""" + "\n";

    private static string ErrEnvelope(string code, string message)
        => $$$"""{"tool":"pathx","version":"{{{Version}}}","command":"commonpath","ok":false,"result":null,"error":{"code":"{{{code}}}","message":"{{{message}}}"}}""" + "\n";

    // ---- --help 示例即契约 ----

    /// <summary>示例 1：pathx commonpath /usr/lib /usr/local/lib → /usr</summary>
    [Fact]
    public void Example1_UnixLibs_HumanTrack()
    {
        CliResult r = Run(null, "commonpath", "/usr/lib", "/usr/local/lib");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("/usr\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void Example1_UnixLibs_JsonGolden()
    {
        CliResult r = Run(null, "commonpath", "/usr/lib", "/usr/local/lib", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            OkEnvelope("""{"paths":["/usr/lib","/usr/local/lib"],"common":"/usr"}"""),
            r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>示例 2：pathx commonpath --as windows "C:\Users\a" "C:\Users\b" → C:\Users</summary>
    [Fact]
    public void Example2_WindowsUsers_HumanTrack()
    {
        CliResult r = Run(null, "commonpath", "--as", "windows", @"C:\Users\a", @"C:\Users\b");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("C:\\Users\n", r.StdOut);
    }

    [Fact]
    public void Example2_WindowsUsers_JsonGolden()
    {
        CliResult r = Run(null, "commonpath", "--as", "windows", @"C:\Users\a", @"C:\Users\b", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            OkEnvelope("""{"paths":["C:\\Users\\a","C:\\Users\\b"],"common":"C:\\Users"}"""),
            r.StdOut);
    }

    /// <summary>示例 3：stdin 聚合一次，不是逐行 JSONL。</summary>
    [Fact]
    public void Example3_StdinAggregate_HumanTrack()
    {
        CliResult r = Run("a/b/c\na/b/d\n", "commonpath", "-");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("a/b\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void Example3_StdinAggregate_JsonIsSingleEnvelopeNotJsonl()
    {
        CliResult r = Run("a/b/c\na/b/d\n", "commonpath", "-", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            OkEnvelope("""{"paths":["a/b/c","a/b/d"],"common":"a/b"}"""),
            r.StdOut);
        Assert.Equal(1, r.StdOut.Count(c => c == '\n'));
        Assert.StartsWith("{\"tool\":\"pathx\"", r.StdOut);
    }

    // ---- 规格边界 ----

    [Fact]
    public void ComponentPrefixNotCharacterPrefix()
    {
        CliResult r = Run(null, "commonpath", "/usr/lib", "/usr/local");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("/usr\n", r.StdOut);
        Assert.DoesNotContain("/usr/l", r.StdOut);
    }

    [Fact]
    public void CrossDrive_NoCommonPath()
    {
        CliResult r = Run(null, "commonpath", "--as", "windows", @"C:\a", @"D:\a");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("paths have no common directory", r.StdErr);
    }

    [Fact]
    public void CrossDrive_JsonGolden()
    {
        CliResult r = Run(null, "commonpath", "--as", "windows", @"C:\a", @"D:\a", "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal(ErrEnvelope("no_common_path", "paths have no common directory"), r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void UncSameShare()
    {
        CliResult r = Run(null, "commonpath", "--as", "windows", @"\\server\share\a", @"\\server\share\b");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("\\\\server\\share\n", r.StdOut);
    }

    [Fact]
    public void UncDifferentShare_NoCommonPath()
    {
        CliResult r = Run(null, "commonpath", "--as", "windows", @"\\server\share\a", @"\\other\share\b");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Contains("paths have no common directory", r.StdErr);
    }

    [Fact]
    public void MixAbsoluteAndRelative_InvalidPath()
    {
        CliResult r = Run(null, "commonpath", "/usr", "usr");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("cannot mix absolute and relative paths", r.StdErr);
    }

    [Fact]
    public void MixAbsoluteAndRelative_JsonGolden()
    {
        CliResult r = Run(null, "commonpath", "/usr", "usr", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(ErrEnvelope("invalid_path", "cannot mix absolute and relative paths"), r.StdOut);
    }

    [Fact]
    public void UnrelatedRelative_NoCommonPath()
    {
        CliResult r = Run(null, "commonpath", "foo", "bar");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Contains("paths have no common directory", r.StdErr);
    }

    [Fact]
    public void EmptyPath_InvalidPath()
    {
        CliResult r = Run(null, "commonpath", "", "a");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("path is empty", r.StdErr);
    }

    [Fact]
    public void EmptyPath_JsonGolden()
    {
        CliResult r = Run(null, "commonpath", "", "a", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(ErrEnvelope("invalid_path", "path is empty"), r.StdOut);
    }

    // ---- 用法错误 ----

    [Fact]
    public void SinglePath_UsageError()
    {
        CliResult r = Run(null, "commonpath", "a");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("至少需要 2 条路径", r.StdErr);
    }

    [Fact]
    public void NoArgs_UsageError()
    {
        CliResult r = Run(null, "commonpath");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    [Fact]
    public void StdinTooFew_UsageError()
    {
        CliResult r = Run("only-one\n", "commonpath", "-");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("至少需要 2 条路径", r.StdErr);
    }

    [Fact]
    public void StdinEmpty_UsageError()
    {
        CliResult r = Run("", "commonpath", "-");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("至少需要 2 条路径", r.StdErr);
    }

    [Fact]
    public void NonDashRead0_UsageError()
    {
        CliResult r = Run(null, "commonpath", "a/b", "c/d", "--read0");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("--read0 仅在 stdin 批处理", r.StdErr);
    }

    [Fact]
    public void JsonAndZero_UsageError()
    {
        CliResult r = Run(null, "commonpath", "a/b", "c/d", "--json", "-0");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("互斥", r.StdErr);
    }

    [Fact]
    public void IllegalAs_UsageError()
    {
        CliResult r = Run(null, "commonpath", "--as", "bogus", "a", "b");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
    }

    [Fact]
    public void DashWithExtraArg_IsLiteralNotStdin()
    {
        // 唯一参数为 - 才触发 stdin；`commonpath - /usr` 把 - 当普通相对路径 → 混用绝对/相对
        CliResult r = Run("ignored\n", "commonpath", "-", "/usr");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Contains("cannot mix absolute and relative paths", r.StdErr);
    }

    // ---- -0 / --read0 ----

    [Fact]
    public void Zero_TerminatesWithNul()
    {
        CliResult r = Run(null, "commonpath", "/usr/lib", "/usr/local/lib", "-0");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("/usr\0", r.StdOut);
    }

    [Fact]
    public void Read0_AggregatesNulRecords()
    {
        CliResult r = Run("a/b/c\0a/b/d\0", "commonpath", "-", "--read0");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("a/b\n", r.StdOut);
    }

    /// <summary>流末尾无 NUL 的残片仍算一条记录，整次聚合成一条结果（§2.6/§2.9）。</summary>
    [Fact]
    public void Read0_TrailingFragment_AggregatesOnce()
    {
        CliResult r = Run("a/b/c\0a/b/d", "commonpath", "-", "--read0", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            OkEnvelope("""{"paths":["a/b/c","a/b/d"],"common":"a/b"}"""),
            r.StdOut);
        Assert.Equal(1, r.StdOut.Count(static c => c == '\n'));
    }

    /// <summary>
    /// 空记录是空路径：整次聚合失败，一条错误 envelope，不按逐记录 JSONL 继续（§2.9）。
    /// 对照 normalize 批处理：空记录写 stderr 后仍输出其余行。
    /// </summary>
    [Fact]
    public void Read0_EmptyRecord_FailsWholeAggregation()
    {
        CliResult human = Run("a/b\0\0c/d\0", "commonpath", "-", "--read0");
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.Contains("path is empty", human.StdErr);

        CliResult json = Run("a/b\0\0c/d\0", "commonpath", "-", "--read0", "--json");
        Assert.Equal(ExitCodes.InvalidInput, json.Exit);
        Assert.Equal(ErrEnvelope("invalid_path", "path is empty"), json.StdOut);
        Assert.Equal("", json.StdErr);
        Assert.Equal(1, json.StdOut.Count(static c => c == '\n'));
    }

    /// <summary>--read0 不剥 CR：尾随 CR 留在组件里，与无 CR 的同名组件不是公共后缀（§2.6）。</summary>
    [Fact]
    public void Read0_PreservesTrailingCrInComparison()
    {
        CliResult r = Run("a/b\r\0a/b\0", "commonpath", "-", "--read0");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("a\n", r.StdOut);
    }

    // ---- --help / 命令面联动 ----

    [Fact]
    public void Help_ContainsExamplesAndExitTable()
    {
        CliResult r = Run(null, "commonpath", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("pathx commonpath /usr/lib /usr/local/lib", r.StdOut);
        Assert.Contains("pathx commonpath --as windows", r.StdOut);
        Assert.Contains("pathx commonpath -", r.StdOut);
        Assert.Contains("不能当安全边界", r.StdOut);
        Assert.Contains("退出码:", r.StdOut);
        Assert.Contains("commonpath 计算出公共目录", r.StdOut);
        Assert.Contains("commonpath 无公共目录", r.StdOut);
    }

    [Fact]
    public void RootHelp_ExitCodeTableMentionsCommonpath()
    {
        CliResult r = Run(null, "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("commonpath 计算出公共目录", r.StdOut);
        Assert.Contains("commonpath 无公共目录", r.StdOut);
    }

    [Fact]
    public void RootWithoutSubcommand_ListsCommonpath()
    {
        CliResult r = Run("");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("commonpath", r.StdErr);
        Assert.Contains("缺少子命令", r.StdErr);
    }

    [Theory]
    [InlineData("bash")]
    [InlineData("zsh")]
    [InlineData("pwsh")]
    public void CompletionTemplates_ContainCommonpath(string shell)
    {
        CliResult r = Run(null, "completion", shell);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("commonpath", r.StdOut);
    }
}
