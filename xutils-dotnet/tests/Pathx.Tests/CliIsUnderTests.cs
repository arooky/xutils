using Pathx;

namespace Pathx.Tests;

/// <summary>
/// is-under 的命令级测试（设计文档 §2.8，v0.6）：--help 示例即契约（conventions §6），
/// 逐条配人类轨 + --json 轨 golden；另覆盖退出码边界（空路径 → 3、缺少 --base / --as 非法值 / --read0 非批处理 → 2）、
/// -0 的 NUL 结尾、stdin 批处理人类轨与 JSONL 轨、严格/or-self 语义。
/// JSON golden 断言完整单行 envelope；version 沿用当前 ToolVersion（版本号提升是独立任务，§10 兼容性红线）。
/// </summary>
public class IsUnderCliTests
{
    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    /// <summary>当前 envelope 的 version 字段（与 JsonOut.ToolVersion 同源）。</summary>
    private const string Version = JsonOut.ToolVersion;

    /// <summary>拼一条完整单行 envelope 的 golden（成功轨）。</summary>
    private static string OkEnvelope(string resultJson)
        => $$$"""{"tool":"pathx","version":"{{{Version}}}","command":"is-under","ok":true,"result":{{{resultJson}}},"error":null}""" + "\n";

    /// <summary>拼一条完整单行 envelope 的 golden（失败轨）。</summary>
    private static string ErrEnvelope(string code, string message)
        => $$$"""{"tool":"pathx","version":"{{{Version}}}","command":"is-under","ok":false,"result":null,"error":{"code":"{{{code}}}","message":"{{{message}}}"}}""" + "\n";

    // ---- --help 示例逐条对应测试 ----

    /// <summary>示例 1：pathx is-under --base /usr /usr/local/bin → true（退出码 0）</summary>
    [Fact]
    public void Example1_IsUnder()
    {
        CliResult r = Run(null, "is-under", "--base", "/usr", "/usr/local/bin");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("true\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>示例 2：pathx is-under --base /usr /etc/passwd → false（退出码 1）</summary>
    [Fact]
    public void Example2_NotUnder()
    {
        CliResult r = Run(null, "is-under", "--base", "/usr", "/etc/passwd");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("false\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>示例 3：pathx is-under --base /usr /usr --or-self → true（含自身）</summary>
    [Fact]
    public void Example3_OrSelf()
    {
        CliResult r = Run(null, "is-under", "--base", "/usr", "/usr", "--or-self");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("true\n", r.StdOut);
    }

    /// <summary>示例 4：stdin 批处理</summary>
    [Fact]
    public void Example4_StdinBatch()
    {
        CliResult r = Run("/usr/lib\n/usr/bin\n", "is-under", "--base", "/usr", "-");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("true\ntrue\n", r.StdOut);
    }

    // ---- JSON golden 测试 ----

    [Fact]
    public void Json_IsUnder_True()
    {
        CliResult r = Run(null, "is-under", "--base", "/usr", "/usr/local/bin", "--json", "--as", "unix");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            OkEnvelope("""{"input":"/usr/local/bin","base":"/usr","or_self":false,"is_under":true,"resolved_input":"/usr/local/bin","resolved_base":"/usr"}"""),
            r.StdOut);
    }

    [Fact]
    public void Json_IsUnder_False()
    {
        CliResult r = Run(null, "is-under", "--base", "/usr", "/etc/passwd", "--json", "--as", "unix");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal(
            OkEnvelope("""{"input":"/etc/passwd","base":"/usr","or_self":false,"is_under":false,"resolved_input":"/etc/passwd","resolved_base":"/usr"}"""),
            r.StdOut);
    }

    [Fact]
    public void Json_OrSelf_True()
    {
        CliResult r = Run(null, "is-under", "--base", "/usr", "/usr", "--or-self", "--json", "--as", "unix");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            OkEnvelope("""{"input":"/usr","base":"/usr","or_self":true,"is_under":true,"resolved_input":"/usr","resolved_base":"/usr"}"""),
            r.StdOut);
    }

    // ---- 严格子目录语义 ----

    /// <summary>自身不算 under（默认严格）→ false，退出码 1</summary>
    [Fact]
    public void Strict_SelfNotUnder()
    {
        CliResult r = Run(null, "is-under", "--base", "/usr", "/usr", "--as", "unix");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("false\n", r.StdOut);
    }

    /// <summary>直接子路径 → true</summary>
    [Fact]
    public void Strict_DirectChild()
    {
        CliResult r = Run(null, "is-under", "--base", "/usr", "/usr/local", "--as", "unix");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("true\n", r.StdOut);
    }

    // ---- 跨根 ----

    /// <summary>跨根 → is_under=false（合法判定，ok=true，退出码 1）</summary>
    [Fact]
    public void CrossRoot_IsFalse()
    {
        CliResult r = Run(null, "is-under", "--base", @"C:\", @"D:\x", "--as", "windows");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("false\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    // ---- UNC 路径 ----

    /// <summary>同 UNC 根下子路径 → true</summary>
    [Fact]
    public void Unc_SameRoot_ChildPath()
    {
        CliResult r = Run(null, "is-under", "--base", @"\\server\share", @"\\server\share\dir", "--as", "windows");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("true\n", r.StdOut);
    }

    /// <summary>不同 UNC 根 → false</summary>
    [Fact]
    public void Unc_DifferentRoot()
    {
        CliResult r = Run(null, "is-under", "--base", @"\\server\share", @"\\other\share\dir", "--as", "windows");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("false\n", r.StdOut);
    }

    // ---- 归一化后比较 ----

    /// <summary>a/../a/b 归一化后为 a/b，在 base a 下 → true</summary>
    [Fact]
    public void Normalize_BeforeCompare()
    {
        CliResult r = Run(null, "is-under", "--base", "/a", "/a/../a/b", "--as", "unix");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("true\n", r.StdOut);
    }

    // ---- 大小写敏感性 ----

    /// <summary>Windows 根 → 大小写不敏感</summary>
    [Fact]
    public void CaseSensitivity_WindowsRoot_Insensitive()
    {
        CliResult r = Run(null, "is-under", "--base", @"C:\Users", @"c:\users\alice", "--as", "windows");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("true\n", r.StdOut);
    }

    /// <summary>Unix 根 → 大小写敏感</summary>
    [Fact]
    public void CaseSensitivity_UnixRoot_Sensitive()
    {
        CliResult r = Run(null, "is-under", "--base", "/usr", "/USR/local", "--as", "unix");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("false\n", r.StdOut);
    }

    // ---- 退出码边界 ----

    /// <summary>空 base → invalid_path → 退出码 3</summary>
    [Fact]
    public void EmptyBase_InvalidPath_HumanTrack()
    {
        CliResult r = Run(null, "is-under", "--base", "", "/a");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("base path is empty", r.StdErr);
    }

    /// <summary>空 base JSON 轨</summary>
    [Fact]
    public void EmptyBase_InvalidPath_JsonGolden()
    {
        CliResult r = Run(null, "is-under", "--base", "", "/a", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(ErrEnvelope("invalid_path", "base path is empty"), r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>空 target → invalid_path → 退出码 3</summary>
    [Fact]
    public void EmptyTarget_InvalidPath_HumanTrack()
    {
        CliResult r = Run(null, "is-under", "--base", "/a", "");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("path is empty", r.StdErr);
    }

    /// <summary>空 target JSON 轨</summary>
    [Fact]
    public void EmptyTarget_InvalidPath_JsonGolden()
    {
        CliResult r = Run(null, "is-under", "--base", "/a", "", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(ErrEnvelope("invalid_path", "path is empty"), r.StdOut);
    }

    /// <summary>缺少 --base → 解析错误 → 退出码 2</summary>
    [Fact]
    public void MissingBase_UsageError()
    {
        CliResult r = Run(null, "is-under", "/a");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.NotEqual("", r.StdErr);
    }

    /// <summary>非批处理传 --read0 → 退出码 2</summary>
    [Fact]
    public void Read0_NonBatch_UsageError()
    {
        CliResult r = Run(null, "is-under", "--base", "/a", "/a/b", "--read0");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("--read0 仅在 stdin 批处理", r.StdErr);
    }

    /// <summary>--as 非法值 → 解析错误 → 退出码 2，并列出可选值（§2.7 退出码表）</summary>
    [Fact]
    public void AsInvalidValue_UsageError()
    {
        CliResult r = Run(null, "is-under", "--as", "bogus", "--base", "/usr", "/usr/local/bin");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("'auto'", r.StdErr);
        Assert.Contains("'unix'", r.StdErr);
    }

    /// <summary>-0 与 --json 互斥 → 退出码 2</summary>
    [Fact]
    public void ZeroWithJson_UsageError()
    {
        CliResult r = Run(null, "is-under", "--base", "/a", "/a/b", "--json", "-0");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("互斥", r.StdErr);
    }

    // ---- 输出形态 ----

    /// <summary>-0：结果以 NUL 结尾</summary>
    [Fact]
    public void ZeroFlag_NulTerminated()
    {
        CliResult r = Run(null, "is-under", "--base", "/usr", "/usr/lib", "-0", "--as", "unix");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("true\0", r.StdOut);
    }

    /// <summary>-0：false 也以 NUL 结尾，退出码仍为 1</summary>
    [Fact]
    public void ZeroFlag_False_NulTerminated()
    {
        CliResult r = Run(null, "is-under", "--base", "/usr", "/etc", "-0", "--as", "unix");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("false\0", r.StdOut);
    }

    /// <summary>stdin 批处理 JSONL 轨</summary>
    [Fact]
    public void StdinBatch_Jsonl()
    {
        CliResult r = Run("/usr/lib\n/etc\n", "is-under", "--base", "/usr", "-", "--json", "--as", "unix");
        Assert.Equal(ExitCodes.ResultNo, r.Exit); // 退出码取最大值（1 > 0）
        Assert.Equal(
            """{"input":"/usr/lib","base":"/usr","or_self":false,"is_under":true,"resolved_input":"/usr/lib","resolved_base":"/usr"}""" + "\n" +
            """{"input":"/etc","base":"/usr","or_self":false,"is_under":false,"resolved_input":"/etc","resolved_base":"/usr"}""" + "\n",
            r.StdOut);
    }

    /// <summary>stdin 批处理某行失败：错误写 stderr 并继续，退出码取最大值</summary>
    [Fact]
    public void StdinBatch_EmptyLine_ContinuesWithExitThree()
    {
        CliResult r = Run("/usr/lib\n\n/usr/bin\n", "is-under", "--base", "/usr", "-", "--as", "unix");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("true\ntrue\n", r.StdOut);
        Assert.Contains(": path is empty", r.StdErr);
    }

    /// <summary>--read0 搭配 stdin 批处理</summary>
    [Fact]
    public void StdinBatch_Read0()
    {
        CliResult r = Run("/usr/lib\0/usr/bin\0", "is-under", "--base", "/usr", "-", "--read0", "--as", "unix");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("true\ntrue\n", r.StdOut);
    }

    // ---- --help ----

    [Fact]
    public void Help_KeepsExamplesAndBusinessResult()
    {
        CliResult r = Run(null, "is-under", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("pathx is-under --base /usr /usr/local/bin", r.StdOut);
        Assert.Contains("不是文件系统安全边界", r.StdOut);
        Assert.DoesNotContain("退出码:", r.StdOut);
    }
}
