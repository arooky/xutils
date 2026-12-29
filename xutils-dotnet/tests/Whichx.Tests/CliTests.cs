using Whichx;
using static Whichx.Tests.CliRunner;

namespace Whichx.Tests;

/// <summary>
/// v0.1 命令级测试（conventions §6：golden 断言覆盖人类轨与 --json 轨；--help 每条示例即契约）：
/// resolve 基本命中/未命中、path 基本报告、stdin 批处理、退出码验证、-V/--version、--help、
/// 平台特异语义、环境变量占位符展开、Unicode 路径与 -v/-q 交互。
/// 通过 Console 重定向 + 进程环境变量替换在进程内调用 Program.Run（与进程入口同一解析执行路径）；所有用例经全局锁串行执行。
/// 全部用例以临时目录构造假 PATH 环境，不依赖真实系统 PATH 内容。
/// 共享骨架（CliResult / Run / TempPath / 夹具辅助 / 平台条件属性）见 CliRunner.cs；
/// v0.2 扩展用例见 CliV2Tests.cs，v0.3 呈现层用例见 CliV3Tests.cs。
/// </summary>
public class CliTests
{
    // ---- -V/--version（conventions §1.2：<tool> <semver>） ----

    [Theory]
    [InlineData(new[] { "--xutils-unknown-option" }, "whichx --help")]
    [InlineData(new[] { "path", "--xutils-unknown-option" }, "whichx path --help")]
    public void ParseErrors_ShowOneActionableHintOnlyForHumanOutput(string[] args, string help)
    {
        CliResult human = Run(null, null, null, args);
        CliResult machine = Run(null, null, null, [.. args, "--json"]);
        Assert.Equal(2, human.Exit);
        Assert.Equal(2, machine.Exit);
        Assert.Empty(human.StdOut);
        Assert.Empty(machine.StdOut);
        Assert.Contains("--xutils-unknown-option", machine.StdErr);
        Assert.DoesNotContain("请运行", machine.StdErr);
        string hint = args.Length == 1 ? "查询时请写命令名称，例如 whichx git。名称以减号开头时先加 --。" : "用 whichx path --missing 查缺失目录，或用 --duplicates 查重复目录。";
        Assert.Equal($"whichx: 参数有误。{hint}请运行 {help} 查看可用选项和示例。\n" + machine.StdErr, human.StdErr);
    }

    [Theory]
    [InlineData("-V")]
    [InlineData("--version")]
    public void Version_PrintsToolAndSemver(string flag)
    {
        CliResult r = Run(null, null, null, flag);
        Assert.Equal(0, r.Exit);
        Assert.Equal("whichx 0.7.7\n", r.StdOut);
    }

    // ---- --help：示例段与退出码表（conventions §1.3 / §2） ----

    [Theory]
    [InlineData(new[] { "--help" }, "whichx git")]
    [InlineData(new[] { "resolve", "--help" }, "whichx resolve dotnet -q")]
    [InlineData(new[] { "resolve", "--help" }, "cat tools.txt | whichx resolve - --json")]
    [InlineData(new[] { "path", "--help" }, "whichx path --duplicates --json")]
    public void Help_ContainsExamplesAndExitCodeTable(string[] args, string expectedExample)
    {
        CliResult r = Run(null, null, null, args);
        Assert.Equal(0, r.Exit);
        Assert.Contains("示例:", r.StdOut);
        if (args.Length == 1)
        {
            string[] firstLines = r.StdOut.Split('\n').Take(15).Select(line => line.Trim()).ToArray();
            Assert.Contains("示例:", firstLines);
            Assert.Contains("whichx git", firstLines);
        }
        Assert.Contains(expectedExample, r.StdOut);
        Assert.Contains("退出码:", r.StdOut);
        Assert.Contains("whichx man", r.StdOut);
    }

    // ---- resolve：--help 示例即契约（示例 1-3，设计文档 §2.2） ----

    [Fact]
    public void ResolveExample1_ThreeSectionReportGolden()
    {
        // "whichx resolve dotnet"：Selected / Candidates / PATH precedence 三段报告
        using var temp = new TempPath();
        string d1 = temp.Dir("dotnet-home");
        string d2 = temp.Dir("shims");
        string p1 = TempPath.Exe(d1, ExeName("dotnet"));
        string p2 = TempPath.Exe(d2, ExeName("dotnet"));
        CliResult r = Run(null, JoinPath(d1, d2), TestPathExt, "resolve", "dotnet");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $"Command: dotnet\n\nSelected:\n  {p1}\n\nCandidates:\n  1. {p1}\n  2. {p2}\n\n" +
            $"PATH precedence:\n  [01] {d1}\n  [02] {d2}\n",
            r.StdOut);
    }

    [Fact]
    public void ResolveExample2_QuietPrintsSelectedOnly()
    {
        // "whichx resolve dotnet -q"：传统 which 形态
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("dotnet"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "dotnet", "-q");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p1}\n", r.StdOut);
    }

    [Fact]
    public void ResolveExample3_JsonEnvelopeGolden()
    {
        // "whichx resolve git --json"：标准 envelope（设计文档 §4.1）
        using var temp = new TempPath();
        string d1 = temp.Dir("git-bin");
        string p1 = TempPath.Exe(d1, ExeName("git"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "git", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $$"""{"tool":"whichx","version":"0.7.7","command":"resolve","ok":true,"result":{"command":"git","selected":"{{J(p1)}}","candidates":[{"path":"{{J(p1)}}","directory":"{{J(d1)}}","path_index":1}]},"error":null}""" + "\n",
            r.StdOut);
    }

    // ---- resolve：未命中与非法命令名（退出码 1 / 3，设计文档 §2.2 / §4.1） ----

    [Fact]
    public void Resolve_NotFound_HumanTrack_Exit1()
    {
        using var temp = new TempPath();
        CliResult r = Run(null, JoinPath(temp.Dir("empty")), TestPathExt,
            "resolve", "nosuchtool", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Equal("whichx: command 'nosuchtool' not found in PATH\n", r.StdErr);
    }

    [Fact]
    public void Resolve_NotFound_JsonTrack_ResultKeptGolden()
    {
        // 定稿决策：not_found 时 result 不置 null（selected=null、candidates=[]）
        using var temp = new TempPath();
        CliResult r = Run(null, JoinPath(temp.Dir("empty")), TestPathExt,
            "resolve", "nosuchtool", "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal(
            """{"tool":"whichx","version":"0.7.7","command":"resolve","ok":false,"result":{"command":"nosuchtool","selected":null,"candidates":[]},"error":{"code":"not_found","message":"command 'nosuchtool' not found in PATH"}}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void Resolve_InvalidName_JsonTrack_Exit3_MessagePerDesignDoc()
    {
        // 设计文档 §4.1 出错示例二逐字对齐（result 为 null——本例操作未执行）
        using var temp = new TempPath();
        CliResult r = Run(null, JoinPath(temp.Dir("bin")), TestPathExt,
            "resolve", "bin/dotnet", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(
            """{"tool":"whichx","version":"0.7.7","command":"resolve","ok":false,"result":null,"error":{"code":"invalid_command_name","message":"command name must not contain path separators: 'bin/dotnet'"}}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void Resolve_InvalidName_HumanTrack_Exit3()
    {
        using var temp = new TempPath();
        CliResult r = Run(null, JoinPath(temp.Dir("bin")), TestPathExt,
            "resolve", @"bin\dotnet", "--no-color");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Equal("whichx: command name must not contain path separators: 'bin\\dotnet'\n", r.StdErr);
    }

    // ---- resolve：stdin 批处理（--help 示例 4/5，设计文档 §2.4） ----

    [Fact]
    public void ResolveExample4_StdinBatch_HumanCompactLines()
    {
        // "... | whichx resolve -"：每行紧凑单行形态 <command> -> <selected>
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string pa = TempPath.Exe(d1, ExeName("alfa"));
        string pb = TempPath.Exe(d1, ExeName("bravo"));
        CliResult r = Run("alfa\nbravo\n", JoinPath(d1), TestPathExt, "resolve", "-");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"alfa -> {pa}\nbravo -> {pb}\n", r.StdOut);
    }

    [Fact]
    public void ResolveExample5_StdinBatch_JsonlGolden()
    {
        // "... | whichx resolve - --json"：JSONL，每行一个完整 result 对象，不带外层 envelope
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string pa = TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run("alfa\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Equal(
            $$"""{"command":"alfa","selected":"{{J(pa)}}","candidates":[{"path":"{{J(pa)}}","directory":"{{J(d1)}}","path_index":1}]}""" + "\n",
            r.StdOut);
        Assert.DoesNotContain("\"tool\"", r.StdOut);
    }

    [Fact]
    public void StdinBatch_Jsonl_NotFoundLineHasNullSelectedEmptyCandidates()
    {
        // 未命中行 selected=null、candidates=[]，仍输出 JSONL 行；退出码取最大值 → 1
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string pa = TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run("alfa\nnosuch\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal(
            $$"""{"command":"alfa","selected":"{{J(pa)}}","candidates":[{"path":"{{J(pa)}}","directory":"{{J(d1)}}","path_index":1}]}""" + "\n" +
            """{"command":"nosuch","selected":null,"candidates":[]}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void StdinBatch_Mixed_HumanTrack_WorstExitCodeAndContinues()
    {
        // 未命中（1）与名称非法（3）行错误写 stderr 并继续；最终退出码 = max = 3
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string pa = TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run("nosuch\nbad/name\nalfa\n", JoinPath(d1), TestPathExt,
            "resolve", "-", "--no-color");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal($"alfa -> {pa}\n", r.StdOut);
        Assert.Equal(
            "whichx: nosuch: command 'nosuch' not found in PATH\n" +
            "whichx: bad/name: command name must not contain path separators: 'bad/name'\n",
            r.StdErr);
    }

    [Fact]
    public void StdinBatch_Quiet_PrintsSelectedOnly()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string pa = TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run("alfa\n", JoinPath(d1), TestPathExt, "resolve", "-", "-q");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{pa}\n", r.StdOut);
    }

    [Fact]
    public void StdinBatch_Json_InvalidNameLine_KeepsOneLinePerInputGolden()
    {
        // JSONL 契约：名称非法行同样输出一行（附 error 对象），错误不另写 stderr；退出码取最大 → 3
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string pa = TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run("alfa\nbad/name\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(
            $$"""{"command":"alfa","selected":"{{J(pa)}}","candidates":[{"path":"{{J(pa)}}","directory":"{{J(d1)}}","path_index":1}]}""" + "\n" +
            """{"command":"bad/name","selected":null,"candidates":[],"error":{"code":"invalid_command_name","message":"command name must not contain path separators: 'bad/name'"}}""" + "\n",
            r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void StdinBatch_BlankAndWhitespaceLines_SkippedInBothTracks()
    {
        // 空行与全空白行跳过：不产生输出、不计入退出码（设计文档 §2.4）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string pa = TempPath.Exe(d1, ExeName("alfa"));
        CliResult human = Run("alfa\n\n   \n", JoinPath(d1), TestPathExt, "resolve", "-");
        Assert.Equal(0, human.Exit);
        Assert.Equal($"alfa -> {pa}\n", human.StdOut);
        Assert.Equal("", human.StdErr);

        CliResult json = Run("\nalfa\n", JoinPath(d1), TestPathExt, "resolve", "-", "--json");
        Assert.Equal(0, json.Exit);
        Assert.Equal(
            $$"""{"command":"alfa","selected":"{{J(pa)}}","candidates":[{"path":"{{J(pa)}}","directory":"{{J(d1)}}","path_index":1}]}""" + "\n",
            json.StdOut);
    }

    // ---- path：--help 示例即契约（示例 1-3，设计文档 §2.2） ----

    [Fact]
    public void PathExample1_FullReportGolden_ProblemsExit1()
    {
        // "whichx path"：全量报告；存在问题时按严重性分组（v0.3，设计文档 §2.5），发现问题 → 退出码 1
        using var temp = new TempPath();
        string d1 = temp.Dir("sys");
        string gone = Path.Combine(temp.Root, "old-tools");
        string dup = d1 + Path.DirectorySeparatorChar;   // 尾分隔符变体 → duplicate of [01]
        CliResult r = Run(null, JoinPath(d1, gone, dup), TestPathExt, "path", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        int width = Math.Max(d1.Length, Math.Max(gone.Length, dup.Length));
        Assert.Equal(
            $"Missing:\n[02] {gone.PadRight(width + 2)}missing\n\n" +
            $"Duplicates:\n[03] {dup.PadRight(width + 2)}duplicate of [01]\n\n" +
            $"OK:\n[01] {d1}\n",
            r.StdOut);
        Assert.Equal("2 problems: 1 missing, 1 duplicate\n", r.StdErr);
    }

    [Fact]
    public void Path_NoProblems_Exit0()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string d2 = temp.Dir("b");
        CliResult r = Run(null, JoinPath(d1, d2), TestPathExt, "path", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"[01] {d1}\n[02] {d2}\n", r.StdOut);
        Assert.Equal("no problems\n", r.StdErr);
    }

    [Fact]
    public void PathExample2_MissingOnly_FiltersEntries()
    {
        // "whichx path --missing"：仅列不存在的目录；发现任意缺失 → 退出码 1
        using var temp = new TempPath();
        string d1 = temp.Dir("ok");
        string gone = Path.Combine(temp.Root, "gone");
        CliResult r = Run(null, JoinPath(d1, gone), TestPathExt, "path", "--missing", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal($"[02] {gone.PadRight(gone.Length + 2)}missing\n", r.StdOut);
    }

    [Fact]
    public void PathExample3_DuplicatesJson_FilteredEntriesFullCountsGolden()
    {
        // "whichx path --duplicates --json"：entries 过滤、计数恒为全量（设计文档 §4.2）
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string gone = Path.Combine(temp.Root, "gone");
        string dup = d1 + Path.DirectorySeparatorChar;
        CliResult r = Run(null, JoinPath(d1, gone, dup), TestPathExt, "path", "--duplicates", "--json");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        string sep = OperatingSystem.IsWindows() ? ";" : ":";
        Assert.Equal(
            $$"""{"tool":"whichx","version":"0.7.7","command":"path","ok":true,"result":{"separator":"{{sep}}","entries":[{"index":3,"directory":"{{J(dup)}}","exists":true,"duplicate_of":1}],"missing_count":1,"duplicate_count":1},"error":null}""" + "\n",
            r.StdOut);
    }

    [Fact]
    public void Path_BothFlags_UnionFilter()
    {
        // 两 flag 同时给出：过滤条件取并集（设计文档 §2.2）
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string gone = Path.Combine(temp.Root, "gone");
        string dup = d1 + Path.DirectorySeparatorChar;
        CliResult r = Run(null, JoinPath(d1, gone, dup), TestPathExt,
            "path", "--missing", "--duplicates", "-q");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal($"{gone}\n{dup}\n", r.StdOut);
    }

    [Fact]
    public void Path_Quiet_OnlyDirectoriesNoStats()
    {
        // -q：仅目录路径本身（无序号与标注），统计行抑制；存在问题也不分组（v0.3 交互不变）
        using var temp = new TempPath();
        string d1 = temp.Dir("a");
        string gone = Path.Combine(temp.Root, "gone");
        CliResult r = Run(null, JoinPath(d1, gone), TestPathExt, "path", "-q");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Equal($"{d1}\n{gone}\n", r.StdOut);
        Assert.Equal("", r.StdErr);
    }

    // ---- PATH 未设置（设计文档 §2.2） ----

    [Fact]
    public void PathUnset_Resolve_TreatedAsNotFound_Exit1()
    {
        CliResult r = Run(null, null, TestPathExt, "resolve", "anything", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Contains("not found in PATH", r.StdErr);
    }

    [Fact]
    public void PathUnset_PathCommand_EmptyReportExit0WithWarning()
    {
        // PATH 未设置 → 空清单、计数为 0、退出码 0，stderr 警告
        CliResult r = Run(null, null, TestPathExt, "path", "--json", "--no-color");
        Assert.Equal(0, r.Exit);
        string sep = OperatingSystem.IsWindows() ? ";" : ":";
        Assert.Equal(
            $$"""{"tool":"whichx","version":"0.7.7","command":"path","ok":true,"result":{"separator":"{{sep}}","entries":[],"missing_count":0,"duplicate_count":0},"error":null}""" + "\n",
            r.StdOut);
        Assert.Contains("PATH 未设置或为空", r.StdErr);
    }

    // ---- 退出码 2：用法错误 ----

    [Theory]
    [InlineData("--unknown-option")]             // 未知选项仍是用法错误
    [InlineData("resolve")]                      // 缺少必需参数
    public void UsageErrors_Exit2(params string[] args)
    {
        CliResult r = Run(null, null, null, args);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("whichx:", r.StdErr);
    }

    [Fact]
    public void BareInvocation_Exit2()
    {
        CliResult r = Run(null, null, null);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("缺少命令名称", r.StdErr);
    }

    [Fact]
    public void NoColor_UsageError_StderrHasNoAnsi()
    {
        // 解析错误路径同样尊重 --no-color：stderr 无 ANSI 转义序列（前缀为素色 "whichx:"）
        CliResult r = Run(null, null, null, "resolve", "--no-color");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.DoesNotContain("\e[", r.StdErr);
        Assert.StartsWith("whichx: ", r.StdErr);
    }

    // ---- 平台特异用例（设计文档 §5；条件跳过保证 Windows 全绿） ----

    [WindowsOnlyFact]
    public void Windows_PathExtDeclaredOrder_DecidesSameDirPrecedence()
    {
        // 同目录内 tool.cmd 与 tool.exe 并存：候选次序严格按 PATHEXT 声明序（词法拼接保留声明大小写）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, "tool.cmd");
        TempPath.Exe(d1, "tool.exe");
        CliResult first = Run(null, JoinPath(d1), ".CMD;.EXE", "resolve", "tool", "-q");
        Assert.Equal(Path.Combine(d1, "tool.CMD"), first.StdOut.TrimEnd('\n'));
        CliResult reversed = Run(null, JoinPath(d1), ".exe;.cmd", "resolve", "tool", "-q");
        Assert.Equal(Path.Combine(d1, "tool.exe"), reversed.StdOut.TrimEnd('\n'));
    }

    [WindowsOnlyFact]
    public void Windows_CaseInsensitiveHit()
    {
        // 文件名大小写不敏感命中；输出为词法拼接（不还原真实大小写 MyTool.EXE）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, "MyTool.EXE");
        CliResult r = Run(null, JoinPath(d1), ".exe", "resolve", "mytool", "-q");
        Assert.Equal(0, r.Exit);
        Assert.Equal(Path.Combine(d1, "mytool.exe") + "\n", r.StdOut);
    }

    [WindowsOnlyFact]
    public void Windows_QuotedPathEntry_Resolved()
    {
        // 引号包裹的 PATH 目录项按 Windows PATH 语义剥离后正常参与搜索
        using var temp = new TempPath();
        string d1 = temp.Dir("quoted bin");
        string p1 = TempPath.Exe(d1, "tool.exe");
        CliResult r = Run(null, $"\"{d1}\"", TestPathExt, "resolve", "tool", "-q");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p1}\n", r.StdOut);
    }

    // ---- 环境变量占位符展开（设计文档 §2.2：resolve 先展开再探测，path 显示保留原样） ----

    /// <summary>在全局锁内设置环境变量并在返回前恢复原值，供 %VAR% 展开用例构造占位符。</summary>
    private static CliResult RunWithVar(string varName, string varValue, string? stdin, string? path, string? pathExt, params string[] args)
        => RunWithVariables(
            new Dictionary<string, string?> { [varName] = varValue },
            null, stdin, path, pathExt, args);

    [WindowsOnlyFact]
    public void PlaceholderOverride_RestoresPriorValue_NotCleared()
    {
        // 覆盖值必须在锁内恢复成进入前写入的 seed，不能清成 null，也不能泄漏到锁外
        const string name = "WHICHX_TEST_ROOT";
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string file = TempPath.Exe(d1, "tool.exe");
        (CliResult r, string? observed, string? before, string? after) = RunOverSeed(
            name, "prior-value", d1, null, null, "%WHICHX_TEST_ROOT%", ".exe", "resolve", "tool", "-q");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.Equal(file + "\n", r.StdOut);
        Assert.Equal("prior-value", observed);
        Assert.Equal(before, after);
        Assert.NotEqual(d1, after);
    }

    [WindowsOnlyFact]
    public void Windows_PathEntryWithPlaceholder_ResolveExpandsBeforeProbing()
    {
        // PATH 条目为 %VAR% 占位符：先展开再探测，输出为展开后目录的词法拼接
        using var temp = new TempPath();
        string d1 = temp.Dir("expanded bin");
        string p1 = TempPath.Exe(d1, "tool.exe");
        CliResult r = RunWithVar("WHICHX_TEST_ROOT", d1,
            null, "%WHICHX_TEST_ROOT%", TestPathExt, "resolve", "tool", "-q");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p1}\n", r.StdOut);
    }

    [WindowsOnlyFact]
    public void Windows_PathEntryWithPlaceholder_VerboseHintsExpansion()
    {
        // -v 时 stderr 提示展开项数（设计文档 §2.2）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, "tool.exe");
        CliResult r = RunWithVar("WHICHX_TEST_ROOT", d1,
            null, "%WHICHX_TEST_ROOT%", TestPathExt, "resolve", "tool", "-v", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains("1 个 PATH 目录项含环境变量占位符，已按展开后的目录探测", r.StdErr);
    }

    [WindowsOnlyFact]
    public void Windows_PathEntryWithPlaceholder_PathReportKeepsRawProbesExpanded()
    {
        // path 诊断：显示保留原样占位符，存在性按展开后目录探测 → 不误报 missing
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        CliResult r = RunWithVar("WHICHX_TEST_ROOT", d1,
            null, "%WHICHX_TEST_ROOT%", TestPathExt, "path", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Equal("[01] %WHICHX_TEST_ROOT%\n", r.StdOut);
        Assert.Equal("no problems\n", r.StdErr);
    }

    [WindowsOnlyFact]
    public void Windows_UndefinedPlaceholder_KeptLiteralAndSkipped()
    {
        // 未定义的变量保持字面原样 → 目录不存在，静默跳过 → 未命中
        using var temp = new TempPath();
        CliResult r = Run(null, "%WHICHX_UNDEFINED_VAR%", TestPathExt, "resolve", "tool", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        Assert.Contains("not found in PATH", r.StdErr);
    }

    [UnixOnlyFact]
    public void Unix_FileWithoutExecuteBit_NotFound()
    {
        // 无 x 位的同名文件不列入候选（设计文档 §5 Unix）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string plain = Path.Combine(d1, "tool");
        File.WriteAllText(plain, "");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(plain, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        CliResult r = Run(null, JoinPath(d1), null, "resolve", "tool", "--no-color");
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
    }

    [UnixOnlyFact]
    public void Unix_FileWithExecuteBit_Found()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, "tool");
        CliResult r = Run(null, JoinPath(d1), null, "resolve", "tool", "-q");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p1}\n", r.StdOut);
    }

    // ---- Unicode 路径（设计文档 §5 编码） ----

    [Fact]
    public void Resolve_UnicodeDirectory_JsonNotEscaped()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("工具 目录");
        TempPath.Exe(d1, ExeName("检查器"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "检查器", "--json");
        Assert.Equal(0, r.Exit);
        Assert.Contains("工具 目录", r.StdOut);   // UnsafeRelaxedJsonEscaping：中文不转义为 \uXXXX
        Assert.Contains("检查器", r.StdOut);
    }

    // ---- -v/--verbose 与 -q/--quiet ----

    [Fact]
    public void Verbose_WritesNoteToStderr_ResultStaysOnStdout()
    {
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string p1 = TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "alfa", "-v", "-q");
        // -q 抑制 verbose 说明（conventions §3.1）
        Assert.Equal(0, r.Exit);
        Assert.Equal($"{p1}\n", r.StdOut);
        Assert.Equal("", r.StdErr);

        CliResult verbose = Run(null, JoinPath(d1), TestPathExt, "resolve", "alfa", "-v");
        Assert.Equal(0, verbose.Exit);
        Assert.Contains("PATH 含 1 个目录项", verbose.StdErr);
        // 级别 1 不输出逐目录探测说明（那是级别 ≥2 的内容）
        Assert.DoesNotContain("探测 [", verbose.StdErr);
    }

    [Fact]
    public void VerboseLevel2_ResolveAddsPerDirectoryProbeTrace()
    {
        // -vv（叠加写法）：级别 ≥2 追加逐目录探测说明，不存在目录标注跳过（设计文档 §2.1）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        string gone = Path.Combine(temp.Root, "gone");
        TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run(null, JoinPath(d1, gone), TestPathExt, "resolve", "alfa", "-vv", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains("PATH 含 2 个目录项", r.StdErr);
        Assert.Contains($"探测 [01] {d1}", r.StdErr);
        Assert.Contains($"探测 [02] {gone}（不存在，跳过）", r.StdErr);
    }

    [Fact]
    public void VerboseLevel2_SeparateTokens_SameAsBundled()
    {
        // "-v -v" 与 "-vv" 等价（计数型，级别 = 出现次数）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run(null, JoinPath(d1), TestPathExt, "resolve", "alfa", "-v", "-v", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains($"探测 [01] {d1}", r.StdErr);
    }

    [Fact]
    public void PathVerbose_RelativeEntryHintOnStderr()
    {
        // PATH 含相对目录项 "."：path -v 时 stderr 提示按当前工作目录解释（设计文档 §2.2）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        CliResult r = Run(null, JoinPath(d1, "."), TestPathExt, "path", "-v", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Equal($"[01] {d1}\n[02] .\n", r.StdOut);
        Assert.Contains("PATH 第 [02] 项 '.' 为相对目录项，按当前工作目录解释", r.StdErr);
        Assert.Contains("no problems", r.StdErr);
    }

    [Fact]
    public void ResolveVerbose_RelativeEntryHintOnStderr()
    {
        // resolve 同样提示相对目录项（与 path 共用同一提示逻辑）
        using var temp = new TempPath();
        string d1 = temp.Dir("bin");
        TempPath.Exe(d1, ExeName("alfa"));
        CliResult r = Run(null, JoinPath(".", d1), TestPathExt, "resolve", "alfa", "-v", "--no-color");
        Assert.Equal(0, r.Exit);
        Assert.Contains("PATH 第 [01] 项 '.' 为相对目录项，按当前工作目录解释", r.StdErr);
    }
}
