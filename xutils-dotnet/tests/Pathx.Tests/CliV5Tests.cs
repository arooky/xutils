using Pathx;

namespace Pathx.Tests;

/// <summary>
/// join 的命令级测试（设计文档 §2.7，v0.5）：--help 四条示例即契约（conventions §6），
/// 逐条配人类轨 + --json 轨 golden；另覆盖退出码边界（&lt;2 段 / --as 非法值 / --read0 → 2，
/// 空段 → 3）、-0 的 NUL 结尾、stdin `-` 对 join 是普通字面段而非批处理（§2.6 适用矩阵）。
/// JSON golden 断言完整单行 envelope；version 沿用当前 ToolVersion（版本号提升是独立任务，§10 兼容性红线）。
/// 命名对齐既有 CliV2Tests / CliV3Tests / CliV4Tests 惯例。
/// </summary>
public class JoinCliTests
{
    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    /// <summary>当前 envelope 的 version 字段（与 JsonOut.ToolVersion 同源，避免字面量重复漂移）。</summary>
    private const string Version = JsonOut.ToolVersion;

    /// <summary>拼一条完整单行 envelope 的 golden（成功轨）：三个 $ 避开 JSON 字面大括号的转义歧义。</summary>
    private static string OkEnvelope(string resultJson)
        => $$$"""{"tool":"pathx","version":"{{{Version}}}","command":"join","ok":true,"result":{{{resultJson}}},"error":null}""" + "\n";

    /// <summary>拼一条完整单行 envelope 的 golden（失败轨：result 为 null）。</summary>
    private static string ErrEnvelope(string code, string message)
        => $$$"""{"tool":"pathx","version":"{{{Version}}}","command":"join","ok":false,"result":null,"error":{"code":"{{{code}}}","message":"{{{message}}}"}}""" + "\n";

    // ---- --help 示例 1：pathx join --as unix usr local bin → usr/local/bin ----

    /// <summary>示例 1 人类轨：stdout 只放结果数据，换行结尾（conventions §1.2）。</summary>
    [Fact]
    public void Example1_UnixRelative_HumanTrack()
    {
        CliResult r = Run(null, "join", "--as", "unix", "usr", "local", "bin");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("usr/local/bin\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>示例 1 JSON 轨：segments 为原始输入段（未规范化），result 为拼接+规范化结果（§4.2）。</summary>
    [Fact]
    public void Example1_UnixRelative_JsonGolden()
    {
        CliResult r = Run(null, "join", "--as", "unix", "usr", "local", "bin", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            OkEnvelope("""{"segments":["usr","local","bin"],"result":"usr/local/bin"}"""),
            r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    // ---- --help 示例 2：pathx join --as windows "C:\" Users alice → C:\Users\alice ----

    [Fact]
    public void Example2_WindowsDriveRoot_HumanTrack()
    {
        CliResult r = Run(null, "join", "--as", "windows", @"C:\", "Users", "alice");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("C:\\Users\\alice\n", r.StdOut);
    }

    /// <summary>JSON 轨反斜杠按 RFC 转义为 \\（源生成写出，无运行时反射）。</summary>
    [Fact]
    public void Example2_WindowsDriveRoot_JsonGolden()
    {
        CliResult r = Run(null, "join", "--as", "windows", @"C:\", "Users", "alice", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            OkEnvelope("""{"segments":["C:\\","Users","alice"],"result":"C:\\Users\\alice"}"""),
            r.StdOut);
    }

    // ---- --help 示例 3：pathx join --as unix a b ../c → a/c ----

    /// <summary>示例 3：`..` 词法折叠弹出前段 b。</summary>
    [Fact]
    public void Example3_DotDotFolding_HumanTrack()
    {
        CliResult r = Run(null, "join", "--as", "unix", "a", "b", "../c");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("a/c\n", r.StdOut);
    }

    [Fact]
    public void Example3_DotDotFolding_JsonGolden()
    {
        CliResult r = Run(null, "join", "--as", "unix", "a", "b", "../c", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            OkEnvelope("""{"segments":["a","b","../c"],"result":"a/c"}"""),
            r.StdOut);
    }

    // ---- --help 示例 4：pathx join --as unix /a /b → /a/b ----

    /// <summary>示例 4：后段前导分隔符不重置整条路径（显式区别 Python os.path.join，§2.7 裁决）。</summary>
    [Fact]
    public void Example4_LaterAbsoluteDoesNotReset_HumanTrack()
    {
        CliResult r = Run(null, "join", "--as", "unix", "/a", "/b");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("/a/b\n", r.StdOut);
    }

    [Fact]
    public void Example4_LaterAbsoluteDoesNotReset_JsonGolden()
    {
        CliResult r = Run(null, "join", "--as", "unix", "/a", "/b", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            OkEnvelope("""{"segments":["/a","/b"],"result":"/a/b"}"""),
            r.StdOut);
    }

    // ---- 退出码边界 ----

    /// <summary>仅 1 段 → 缺少必需参数 → 退出码 2，不产出 JSON envelope（用法错误双轨一致，§2.7）。</summary>
    [Fact]
    public void SingleSegment_UsageError()
    {
        CliResult r = Run(null, "join", "--as", "unix", "a");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("至少需要 2 个路径段", r.StdErr);
    }

    /// <summary>0 段由解析层拦为缺失必需参数，同样退出码 2。</summary>
    [Fact]
    public void NoSegment_UsageError()
    {
        CliResult r = Run(null, "join");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("'join'", r.StdErr);
    }

    /// <summary>恰好 2 段是下限：正常成功（对照上一条，证明阈值是 &lt;2 而非 &lt;=2）。</summary>
    [Fact]
    public void TwoSegments_IsTheMinimumOk()
    {
        CliResult r = Run(null, "join", "--as", "unix", "a", "b");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("a/b\n", r.StdOut);
    }

    /// <summary>空段 → invalid_path → 退出码 3；人类轨错误写 stderr、stdout 保持干净（§2.7/§3）。</summary>
    [Fact]
    public void EmptySegment_InvalidPath_HumanTrack()
    {
        CliResult r = Run(null, "join", "--as", "unix", "a", "", "b");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("path segment is empty", r.StdErr);
    }

    /// <summary>空段 JSON 轨：失败 envelope 走 stdout（错误对象在结构化轨内表达，conventions §2）。</summary>
    [Fact]
    public void EmptySegment_InvalidPath_JsonGolden()
    {
        CliResult r = Run(null, "join", "--as", "unix", "a", "", "b", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(ErrEnvelope("invalid_path", "path segment is empty"), r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>空段在任意位置都要拦下（首段 / 末段），退出码同为 3。</summary>
    [Theory]
    [InlineData("", "b")]
    [InlineData("a", "")]
    public void EmptySegmentAnyPosition_InvalidPath(string first, string second)
    {
        CliResult r = Run(null, "join", "--as", "unix", first, second, "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(ErrEnvelope("invalid_path", "path segment is empty"), r.StdOut);
    }

    /// <summary>--as 非法值 → 解析错误 → 退出码 2，并列出可选值（§2.7 退出码表）。</summary>
    [Fact]
    public void AsInvalidValue_UsageError()
    {
        CliResult r = Run(null, "join", "--as", "bogus", "a", "b");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("'auto'", r.StdErr);
        Assert.Contains("'unix'", r.StdErr);
    }

    /// <summary>join 是多段参数命令、不支持 stdin 批处理：传 --read0 → 退出码 2（§2.6/§2.7）。</summary>
    [Fact]
    public void Read0_IsUsageError()
    {
        CliResult r = Run("a\0b\0", "join", "--as", "unix", "a", "b", "--read0");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("--read0 仅在 stdin 批处理", r.StdErr);
    }

    /// <summary>-0 与 --json 的既有互斥对 join 同样成立 → 退出码 2（§2.7 边界用例）。</summary>
    [Theory]
    [InlineData("-0")]
    [InlineData("--zero")]
    public void ZeroWithJson_UsageError(string zeroFlag)
    {
        CliResult r = Run(null, "join", "--as", "unix", "a", "b", "--json", zeroFlag);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("互斥", r.StdErr);
    }

    // ---- 输出形态 ----

    /// <summary>-0：结果以 NUL 结尾且不带换行（人类轨管道形态，§2.5）。</summary>
    [Fact]
    public void ZeroFlag_NulTerminated()
    {
        CliResult r = Run(null, "join", "--as", "unix", "a", "b", "-0");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("a/b\0", r.StdOut);
    }

    /// <summary>stdin `-` 对 join 是普通字面段（非批处理入口）：与段 a 拼接为 `-/a`（§2.6 适用矩阵）。</summary>
    [Fact]
    public void DashSegment_IsLiteralNotStdin()
    {
        CliResult r = Run("ignored\n", "join", "--as", "unix", "-", "a");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("-/a\n", r.StdOut);
    }

    /// <summary>auto 风格：分隔符跟随全部段中首个出现的分隔符（§2.7 --as 规则）。</summary>
    [Theory]
    [InlineData("a/b", "c", "a/b/c")]              // 首段含 / → 输出 /
    [InlineData(@"a\b", "c", @"a\b\c")]            // 首段含 \ → 输出 \
    [InlineData("a", "b/c", "a/b/c")]              // 首段无分隔符 → 扫描到第二段的 /
    public void AutoStyle_FollowsFirstSeparatorInSegments(string first, string second, string expected)
    {
        CliResult r = Run(null, "join", first, second);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(expected + "\n", r.StdOut);
    }

    /// <summary>UNC 拼接：server-only 首段 + share 段（§2.7 边界；windows 风格强制输出 \）。</summary>
    [Fact]
    public void UncServerSegment_JoinsShare()
    {
        CliResult r = Run(null, "join", "--as", "windows", @"\\server", "share", "x", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            OkEnvelope("""{"segments":["\\\\server","share","x"],"result":"\\\\server\\share\\x"}"""),
            r.StdOut);
    }

    // ---- 首段纯根：结构化组合（根恒取自第一段，§2.7）----

    /// <summary>
    /// 最常见形态：首段纯根 + 多段组件 → `/usr/local/bin`。
    /// 裸拼接实现曾输出 `//usr/local/bin`（根尾分隔符与插入分隔符凑成双前导分隔符而被重新拆根）。
    /// </summary>
    [Fact]
    public void PureRootFirstSegment_HumanTrack()
    {
        CliResult r = Run(null, "join", "--as", "unix", "/", "usr", "local", "bin");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("/usr/local/bin\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void PureRootFirstSegment_JsonGolden()
    {
        CliResult r = Run(null, "join", "--as", "unix", "/", "usr", "local", "bin", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            OkEnvelope("""{"segments":["/","usr","local","bin"],"result":"/usr/local/bin"}"""),
            r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>
    /// 首段纯根的各风格对照（全部 exit 0、stderr 干净）：
    /// unix `/`+`a` → `/a`；windows `/`+`a` → `\a`（绝不误拆成 UNC server=a）；
    /// auto `/`+`a` → `/a`；`//` 实现定义根不被降级；`.`/`..` 在根处截断后仍渲染原根。
    /// </summary>
    [Theory]
    [InlineData(new[] { "--as", "unix", "/", "a" }, "/a\n")]
    [InlineData(new[] { "/", "a" }, "/a\n")]
    [InlineData(new[] { "--as", "windows", "/", "a" }, "\\a\n")]
    [InlineData(new[] { "--as", "unix", "//", "a" }, "//a\n")]
    [InlineData(new[] { "--as", "unix", "/", "." }, "/\n")]
    [InlineData(new[] { "--as", "unix", "/", "..", ".." }, "/\n")]
    [InlineData(new[] { "--as", "unix", "/", "/a" }, "/a\n")]
    [InlineData(new[] { "--as", "windows", @"\\?\", "a" }, @"\\?\a" + "\n")]
    public void PureRootFirstSegment_AllStyles(string[] args, string expectedStdOut)
    {
        CliResult r = Run(null, ["join", .. args]);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(expectedStdOut, r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>
    /// 退化输入绝不裸崩（§3 退出码宪法：join 仅 0/2/3）：`\` + `?\` 曾合成出中间串 `\\?\`，
    /// 使 SplitRoot 递归到空串而抛 IndexOutOfRangeException——它不是 PathxException，会逃出
    /// CommandRuntime 的错误通道，变成裸 .NET 栈写 stderr + 退出码 1 + `--json` 无 envelope。
    /// 结构化组合不再合成退化中间串（根只从第一段拆一次），SplitRoot 空串守卫兜底。
    /// </summary>
    [Theory]
    [InlineData(new[] { "--as", "windows", @"\", @"?\" }, "\\?\n")]   // windows 风格
    [InlineData(new[] { @"\", @"?\" }, "\\?\n")]                      // auto 风格（首段扫到 \）
    public void DegenerateLongPathPrefixSynthesis_NeverCrashes(string[] args, string expectedStdOut)
    {
        CliResult r = Run(null, ["join", .. args]);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(expectedStdOut, r.StdOut);
        Assert.Equal("", r.StdErr);   // 绝无裸 .NET 异常栈
    }

    /// <summary>退化合成的 JSON 轨：仍是完整 envelope（ok=true），不是崩溃后的无结构输出。</summary>
    [Fact]
    public void DegenerateLongPathPrefixSynthesis_JsonEnvelope()
    {
        CliResult r = Run(null, "join", "--as", "windows", @"\", @"?\", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            OkEnvelope("""{"segments":["\\","?\\"],"result":"\\?"}"""),
            r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>-v：解释风格提示只写 stderr，stdout 仍是纯结果（conventions §1.2 stdout/stderr 分离）。</summary>
    [Fact]
    public void Verbose_NoteGoesToStderrOnly()
    {
        CliResult r = Run(null, "join", "--as", "unix", "a", "b", "-v");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("a/b\n", r.StdOut);
        Assert.Contains("解释风格 --as unix", r.StdErr);
    }

    /// <summary>-q：抑制 stderr 提示，stdout 结果不变。</summary>
    [Fact]
    public void Quiet_SuppressesNote()
    {
        CliResult r = Run(null, "join", "--as", "unix", "a", "b", "-q", "-v");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("a/b\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    // ---- 文档与命令面联动 ----

    /// <summary>示例文本唯一事实源在命令类：HelpText 只做 const 转发，不得出现第二份副本（§14.4）。</summary>
    [Fact]
    public void HelpExamples_SingleSourceIsCommandClass()
    {
        Assert.Equal(JoinCommand.Examples, HelpText.JoinExamples);
        Assert.Contains("pathx join --as unix usr local bin", HelpText.JoinExamples);
        Assert.Contains("pathx join --as windows \"C:\\\" Users alice", HelpText.JoinExamples);
        Assert.Contains("pathx join --as unix a b ../c", HelpText.JoinExamples);
        Assert.Contains("pathx join --as unix /a /b", HelpText.JoinExamples);
    }

    /// <summary>join --help 四条示例逐字呈现，并带全局退出码表（示例即契约）。</summary>
    [Fact]
    public void JoinHelp_ContainsFourExamplesAndExitTable()
    {
        CliResult r = Run(null, "join", "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("pathx join --as unix usr local bin", r.StdOut);
        Assert.Contains("pathx join --as windows \"C:\\\" Users alice", r.StdOut);
        Assert.Contains("pathx join --as unix a b ../c", r.StdOut);
        Assert.Contains("pathx join --as unix /a /b", r.StdOut);
        Assert.Contains("退出码:", r.StdOut);
    }

    /// <summary>root --help 的退出码表含 v0.5 join 新增场景（§3 退出码表联动）。</summary>
    [Fact]
    public void RootHelp_ExitCodeTableMentionsJoinScenarios()
    {
        CliResult r = Run(null, "--help");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("join 拼接成功", r.StdOut);
        Assert.Contains("join 少于 2 段", r.StdOut);
        Assert.Contains("join 空段", r.StdOut);
    }

    /// <summary>裸调用的子命令清单含 join（命令面联动，§2.7）。</summary>
    [Fact]
    public void RootWithoutSubcommand_ListsJoin()
    {
        CliResult r = Run("");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("join", r.StdErr);
        Assert.Contains("缺少子命令", r.StdErr);
    }

    /// <summary>completion 三份模板都含 join（§2.7 命令面联动；细粒度守护见 CompletionGuardTests）。</summary>
    [Theory]
    [InlineData("bash")]
    [InlineData("zsh")]
    [InlineData("pwsh")]
    public void CompletionScripts_MentionJoin(string shell)
    {
        CliResult r = Run(null, "completion", shell);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("join", r.StdOut);
    }

    /// <summary>man roff 模板含 join 小节与示例（§2.7 命令面联动；细粒度守护见 ManGuardTests）。</summary>
    [Fact]
    public void ManPage_MentionsJoin()
    {
        CliResult r = Run(null, "man");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Contains("pathx join \\-\\-as unix usr local bin", r.StdOut);
        Assert.Contains("\\fBjoin\\fR", r.StdOut);
    }
}

/// <summary>
/// server-only UNC 根同一性的命令级 golden（设计文档 §2.3 v0.5 CanonicalRootKey 裁决、§7.1 必测清单）：
/// **裸** `\\server` 与 `\\server\` 视为同一根——same 判定 same（退出码 0），relative 不再误报 no_relative_path；
/// 但 resolved_a / resolved_b 保留各自的规范化形态（可不同，既定裁决而非缺陷）。
/// 拆根时尾分隔符并入根（SplitUncRoot 行为不变），修正仅发生在比较键 CanonicalRootKey。
/// 裁决边界（排除项）：任何 `\\?\` 长路径前缀形态（含退化 `\\?\` 与 `\\?\UNC\<server>`）**不在**归一范围内，
/// 保持 v0.4 行为——见本类末尾的护栏用例。
/// </summary>
public class UncServerOnlyRootCliTests
{
    private static CliResult Run(string? stdin, params string[] args) => CliRunner.Run(stdin, args);

    /// <summary>当前 envelope 的 version 字段（与 JsonOut.ToolVersion 同源，避免字面量重复漂移）。</summary>
    private const string Version = JsonOut.ToolVersion;

    /// <summary>拼一条 same 命令的完整单行 envelope golden（ok=true；参数为 JSON 转义后的字面量）。</summary>
    private static string SameEnvelope(string a, string b, string resolvedA, string resolvedB)
        => $"{{\"tool\":\"pathx\",\"version\":\"{Version}\",\"command\":\"same\",\"ok\":true,\"result\":"
         + $"{{\"a\":\"{a}\",\"b\":\"{b}\",\"mode\":\"lexical\",\"ignore_case\":true,\"same\":true,"
         + $"\"resolved_a\":\"{resolvedA}\",\"resolved_b\":\"{resolvedB}\"}},\"error\":null}}" + "\n";

    /// <summary>拼一条 relative 命令的完整单行 envelope golden（成功轨；参数为 JSON 转义后的字面量，baseTail 为 --base 时的追加字段段）。</summary>
    private static string RelativeEnvelope(string from, string to, string relative, string baseTail)
        => $"{{\"tool\":\"pathx\",\"version\":\"{Version}\",\"command\":\"relative\",\"ok\":true,\"result\":"
         + $"{{\"from\":\"{from}\",\"to\":\"{to}\",\"relative\":\"{relative}\"{baseTail}}},\"error\":null}}" + "\n";

    /// <summary>拼一条 same 命令的完整单行 envelope golden（same=false 轨；参数为 JSON 转义后的字面量）。</summary>
    private static string SameDifferentEnvelope(string a, string b, string resolvedA, string resolvedB)
        => $"{{\"tool\":\"pathx\",\"version\":\"{Version}\",\"command\":\"same\",\"ok\":true,\"result\":"
         + $"{{\"a\":\"{a}\",\"b\":\"{b}\",\"mode\":\"lexical\",\"ignore_case\":true,\"same\":false,"
         + $"\"resolved_a\":\"{resolvedA}\",\"resolved_b\":\"{resolvedB}\"}},\"error\":null}}" + "\n";

    /// <summary>拼一条 relative 命令的失败 envelope golden（ok=false、result=null；roots 为 JSON 转义后的字面量）。</summary>
    private static string NoRelativeEnvelope(string fromRoot, string toRoot)
        => $"{{\"tool\":\"pathx\",\"version\":\"{Version}\",\"command\":\"relative\",\"ok\":false,\"result\":null,"
         + "\"error\":{\"code\":\"no_relative_path\",\"message\":\"no relative path exists between roots '"
         + fromRoot + "' and '" + toRoot + "'\"}}\n";

    /// <summary>same 双向人类轨：`\\server` 与 `\\server\` 互为同一根 → same，退出码 0。</summary>
    [Theory]
    [InlineData(@"\\server", @"\\server\")]
    [InlineData(@"\\server\", @"\\server")]
    public void Same_ServerOnlyUncTrailingSeparator_HumanTrack(string a, string b)
    {
        CliResult r = Run(null, "same", a, b);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("same\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>
    /// same JSON 轨 golden：same=true 但 resolved_a(`\\server`) ≠ resolved_b(`\\server\`)——
    /// v0.5 既定裁决状态（§7.1）：比较键同根，规范化输出形态各自保留。
    /// </summary>
    [Fact]
    public void Same_ServerOnlyUnc_JsonGolden_ResolvedFormsDiffer()
    {
        CliResult r = Run(null, "same", @"\\server", @"\\server\", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            SameEnvelope(@"\\\\server", @"\\\\server\\", @"\\\\server", @"\\\\server\\"),
            r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>same 反方向 JSON 轨：resolved_a / resolved_b 随入参互换，same=true 不变。</summary>
    [Fact]
    public void Same_ServerOnlyUncReversed_JsonGolden()
    {
        CliResult r = Run(null, "same", @"\\server\", @"\\server", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            SameEnvelope(@"\\\\server\\", @"\\\\server", @"\\\\server\\", @"\\\\server"),
            r.StdOut);
    }

    /// <summary>relative 人类轨：同根无组件 → 相对路径为 `.`，退出码 0（修正前为 no_relative_path 退出码 1）。</summary>
    [Theory]
    [InlineData(@"\\server", @"\\server\")]
    [InlineData(@"\\server\", @"\\server")]
    public void Relative_ServerOnlyUncTrailingSeparator_DotHumanTrack(string from, string to)
    {
        CliResult r = Run(null, "relative", from, to);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(".\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>
    /// 回归护栏：`\\server\x` 拆根为 server+share 形式的完整 UNC 根（既有 SplitUncRoot 行为，v0.5 不触碰），
    /// 与 server-only 根 `\\server`/`\\server\` 跨根 → 仍为 no_relative_path 退出码 1（§2.4 既有契约）。
    /// </summary>
    [Fact]
    public void Relative_ServerOnlyVsShareLevelRoot_StillNoRelativePath()
    {
        CliResult r = Run(null, "relative", @"\\server", @"\\server\x", "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal(
            $"{{\"tool\":\"pathx\",\"version\":\"{Version}\",\"command\":\"relative\",\"ok\":false,\"result\":null,"
          + "\"error\":{\"code\":\"no_relative_path\",\"message\":\"no relative path exists between roots "
          + "'\\\\\\\\server' and '\\\\\\\\server\\\\x'\"}}\n",
            r.StdOut);
    }

    /// <summary>
    /// --base 跨根回退：to `\\server\x` 是 share 级根，与 base `\\server`（server-only 根）不同根 →
    /// 必不在 base 下 → 回退输出 to 的绝对形态，退出码 0（§2.4 跨根既有规则，尾分隔符归一不跨根形态）。
    /// </summary>
    [Fact]
    public void RelativeBase_ServerOnlyVsShareLevelRoot_FallsBackToAbsolute()
    {
        CliResult r = Run(null, "relative", @"\\server", @"\\server\x", "--base", @"\\server", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            RelativeEnvelope(@"\\\\server", @"\\\\server\\x", @"\\\\server\\x", @",""base"":""\\\\server"",""fell_back_to_absolute"":true"),
            r.StdOut);
    }

    /// <summary>--base under 判定（同根命中路径）：base `\\server` 与 to `\\server\` 尾分隔符对同根 → 在下方，不回退。</summary>
    [Fact]
    public void RelativeBase_ServerOnlyUncTrailingSeparator_UnderNotFallback()
    {
        CliResult r = Run(null, "relative", @"\\server", @"\\server\", "--base", @"\\server", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            RelativeEnvelope(@"\\\\server", @"\\\\server\\", ".", @",""base"":""\\\\server"",""fell_back_to_absolute"":false"),
            r.StdOut);
    }

    /// <summary>回归护栏：带 share 的 UNC 根尾分隔符不影响同一性（既有行为，v0.5 修正不得波及）。</summary>
    [Theory]
    [InlineData(@"\\server\share", @"\\server\share\", 0)]      // share 根尾分隔符：既有拆根已同键 → same
    [InlineData(@"\\server\share", @"\\server\other", 1)]       // 不同 share → different
    [InlineData(@"\\server", @"\\server\share", 1)]             // server-only 根 vs 带 share 根 → different
    [InlineData(@"\\server\", @"\\other", 1)]                   // 不同 server → different
    public void Same_UncWithShareBoundaries_Unchanged(string a, string b, int exit)
    {
        CliResult r = Run(null, "same", a, b);
        Assert.Equal(exit, r.Exit);
        Assert.Equal(exit == 0 ? "same\n" : "different\n", r.StdOut);
    }

    /// <summary>
    /// 回归护栏（auto 联合解析）：`//` 不满足 UNC 的 ≥3 字符门槛，折叠为单根 `/`（既有 v0.1 行为），
    /// 两者同键 → same；键空间未被尾分隔符归一搅乱。
    /// </summary>
    [Theory]
    [InlineData("//", "/", 0)]        // 联合解析下 `//` 折叠为 `/`（POSIX 惯例）
    [InlineData("//", "//", 0)]       // 自身同一
    [InlineData("/", "/", 0)]
    public void Same_PosixRootBoundaries_AutoMode_Unchanged(string a, string b, int exit)
    {
        CliResult r = Run(null, "same", a, b);
        Assert.Equal(exit, r.Exit);
        Assert.Equal(exit == 0 ? "same\n" : "different\n", r.StdOut);
    }

    /// <summary>
    /// 回归护栏（--as unix）：POSIX 实现定义根 `//` 保留为独立根，与 `/` 不同键 → different；
    /// 若无差别 TrimEnd('/') 会把 `//` 清成空串、`/` 留 `/`，该断言将破（§7.1 陷阱）。
    /// </summary>
    [Theory]
    [InlineData("//", "/", 1)]        // 双斜杠根 ≠ 单斜杠根（键 "//" 不被清空、不意外相等）
    [InlineData("//", "//", 0)]       // 自身同一
    [InlineData("/a", "//a", 1)]      // 不同根下的同名组件 → different
    public void Same_PosixRootBoundaries_UnixMode_Unchanged(string a, string b, int exit)
    {
        CliResult r = Run(null, "same", a, b, "--as", "unix");
        Assert.Equal(exit, r.Exit);
        Assert.Equal(exit == 0 ? "same\n" : "different\n", r.StdOut);
    }

    // ---- §2.3 v0.5 裁决边界：`\\?\` 长路径前缀形态显式排除 ----

    /// <summary>
    /// 裁决边界护栏：尾分隔符同一性归一**只**覆盖裸 server-only UNC 根；任何 `\\?\` 长路径
    /// 前缀形态一律排除、保持 v0.4 行为。若剥尾误命中键 `//?/`，退化 `\\?\` 会被剥成 `//?` 而与
    /// UNC 根 `\\?`（server="?"）撞键，以下断言会全部翻成 same（超出承诺的未文档化扩张）。
    /// </summary>
    [Theory]
    [InlineData(@"\\?", @"\\?\")]                        // 退化长路径前缀 vs server="?" 的 UNC 根
    [InlineData(@"\\?\UNC\server", @"\\?\UNC\server\")]  // \\?\UNC\ 前缀形态
    public void Same_LongPathPrefixForms_ExcludedFromUnification(string a, string b)
    {
        CliResult r = Run(null, "same", a, b);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("different\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>退化 `\\?\` 对的 same JSON 轨：same=false、resolved 各自保留原形态（与 v0.4 逐字一致）。</summary>
    [Fact]
    public void Same_LongPathPrefixVsUncQuestionRoot_JsonGolden()
    {
        CliResult r = Run(null, "same", @"\\?", @"\\?\", "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal(
            SameDifferentEnvelope(@"\\\\?", @"\\\\?\\", @"\\\\?", @"\\\\?\\"),
            r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>`\\?\UNC\&lt;server&gt;` 前缀形态的 same JSON 轨：同样 different（裁决不覆盖前缀 UNC）。</summary>
    [Fact]
    public void Same_LongPathPrefixUnc_JsonGolden()
    {
        CliResult r = Run(null, "same", @"\\?\UNC\server", @"\\?\UNC\server\", "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal(
            SameDifferentEnvelope(
                @"\\\\?\\UNC\\server", @"\\\\?\\UNC\\server\\",
                @"\\\\?\\UNC\\server", @"\\\\?\\UNC\\server\\"),
            r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>relative 人类轨：`\\?\` 前缀形态跨根 → no_relative_path 写 stderr、退出码 1、stdout 干净（v0.4 行为）。</summary>
    [Theory]
    [InlineData(@"\\?", @"\\?\")]
    [InlineData(@"\\?\UNC\server", @"\\?\UNC\server\")]
    public void Relative_LongPathPrefixForms_StillNoRelativePath(string from, string to)
    {
        CliResult r = Run(null, "relative", from, to);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.StartsWith("pathx: no relative path exists between roots ", r.StdErr);
    }

    /// <summary>relative JSON 轨 golden：退化 `\\?\` 对的失败 envelope（error.code=no_relative_path）。</summary>
    [Fact]
    public void Relative_LongPathPrefix_JsonGolden()
    {
        CliResult r = Run(null, "relative", @"\\?", @"\\?\", "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal(NoRelativeEnvelope(@"\\\\?", @"\\\\?\\"), r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>--base 跨根回退：`\\?\UNC\&lt;server&gt;` 与其尾分隔符形态不同根 → 回退绝对形态（退出码 0，§2.4 既有规则）。</summary>
    [Fact]
    public void RelativeBase_LongPathPrefixUnc_FallsBackToAbsolute()
    {
        CliResult r = Run(null, "relative", @"\\?\UNC\server", @"\\?\UNC\server\", "--base", @"\\?\UNC\server", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            RelativeEnvelope(
                @"\\\\?\\UNC\\server", @"\\\\?\\UNC\\server\\", @"\\\\?\\UNC\\server\\",
                @",""base"":""\\\\?\\UNC\\server"",""fell_back_to_absolute"":true"),
            r.StdOut);
    }

    /// <summary>
    /// 排除项不得误伤目标修复与既有键归一：裸 server-only UNC 尾分隔符对仍 same / relative 得 ".";
    /// `\\?\` 前缀下的大小写归一与盘符相对形式归一（`\\?\C:` → `\\?\C:\`）不受波及。
    /// </summary>
    [Theory]
    [InlineData(new[] { "same", @"\\server", @"\\server\" }, "same\n")]
    [InlineData(new[] { "relative", @"\\server", @"\\server\" }, ".\n")]
    [InlineData(new[] { "same", @"\\?\C:\", @"\\?\c:\" }, "same\n")]
    [InlineData(new[] { "same", @"\\?\C:", @"\\?\C:\" }, "same\n")]
    [InlineData(new[] { "same", @"\\?\UNC\server\share", @"\\?\UNC\SERVER\Share" }, "same\n")]
    public void TargetFixAndExistingUnification_StillWork(string[] args, string expectedStdOut)
    {
        CliResult r = Run(null, args);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(expectedStdOut, r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    // ---- 异体拼写护栏：正斜杠裸 server-only UNC 根 `//?` / `//?\` ----

    /// <summary>
    /// 异体拼写 same 人类轨：`//?` 与 `//?\` 是正斜杠拼写的裸 server-only UNC 根（server="?"），
    /// 不以 `\\?\` 开头，不被长路径前缀排除误伤 → 剥尾归一后同键 → same，退出码 0。
    /// </summary>
    [Fact]
    public void Same_ForwardSlashQuestionUnc_HumanTrack()
    {
        CliResult r = Run(null, "same", "//?", @"//?\");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal("same\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>异体拼写 same JSON 轨：same=true，resolved 各自保留原形态。</summary>
    [Fact]
    public void Same_ForwardSlashQuestionUnc_JsonGolden()
    {
        CliResult r = Run(null, "same", "//?", @"//?\", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            SameEnvelope("//?", @"//?\\", "//?", "//?/"),
            r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>异体拼写 relative 人类轨：同根无组件 → 相对路径为 `.`，退出码 0。</summary>
    [Fact]
    public void Relative_ForwardSlashQuestionUnc_DotHumanTrack()
    {
        CliResult r = Run(null, "relative", "//?", @"//?\");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(".\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>异体拼写 relative JSON 轨：相对路径 ".".</summary>
    [Fact]
    public void Relative_ForwardSlashQuestionUnc_JsonGolden()
    {
        CliResult r = Run(null, "relative", "//?", @"//?\", "--json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(
            RelativeEnvelope("//?", @"//?\\", ".", ""),
            r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>
    /// W3 护栏确认：反斜杠 `\\?` 与 `\\?\` 仍为 different/exit 1（退化长路径前缀 `\\?\` 以 `\\?\` 开头，命中排除；
    /// `\\?` 只有 3 字符，key.Length>3 为假不剥尾，两者键不同）。
    /// </summary>
    [Fact]
    public void Same_BackslashQuestionUnc_StillDifferent_W3Guard()
    {
        CliResult r = Run(null, "same", @"\\?", @"\\?\");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("different\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    /// <summary>W3 护栏 relative：`\\?` 与 `\\?\` 跨根 → no_relative_path/exit 1。</summary>
    [Fact]
    public void Relative_BackslashQuestionUnc_StillNoRelativePath_W3Guard()
    {
        CliResult r = Run(null, "relative", @"\\?", @"\\?\");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.StartsWith("pathx: no relative path exists between roots ", r.StdErr);
    }
}
