using System.Text.Json;
using Timex;

namespace Timex.Tests;

/// <summary>
/// 命令级测试（conventions §6：覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// 通过 Console 重定向在进程内调用 Program.Main；Console 为进程级共享状态，所有用例经全局锁串行执行。
/// 被计时命令一律用跨平台夹具（Windows cmd /c、Unix /bin/sh -c），
/// 其自身 stdout 直接继承测试进程句柄（timex 不重定向子进程输出），故不参与断言。
/// </summary>
public class CliTests
{
    /// <summary>Console 重定向为进程级共享状态，必须串行。</summary>
    private static readonly Lock Gate = new();

    private sealed record CliResult(int Exit, string StdOut, string StdErr);

    /// <summary>进程内运行 timex：stdout/stderr 的换行统一为 \n 便于断言。</summary>
    private static CliResult Run(params string[] args)
    {
        lock (Gate)
        {
            TextWriter oldOut = Console.Out;
            TextWriter oldErr = Console.Error;
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            try
            {
                Console.SetOut(outWriter);
                Console.SetError(errWriter);
                int exit = Program.Main(args);
                return new CliResult(
                    exit,
                    outWriter.ToString().ReplaceLineEndings("\n"),
                    errWriter.ToString().ReplaceLineEndings("\n"));
            }
            finally
            {
                Console.SetOut(oldOut);
                Console.SetError(oldErr);
            }
        }
    }

    /// <summary>"-- COMMAND [ARGS...]" 形态的参数拼接（timex 选项在前）。</summary>
    private static string[] WithEcho(params string[] timexOptions)
        => [.. timexOptions, "--", .. Fixtures.Echo.Tokens()];

    /// <summary>解析 stdout 中的 JSON envelope（脱离 JsonDocument 生命周期）。</summary>
    private static JsonElement Envelope(string stdout)
    {
        using JsonDocument doc = JsonDocument.Parse(stdout);
        return doc.RootElement.Clone();
    }

    // ---- -V/--version（conventions §1.2：<tool> <semver>） ----

    [Theory]
    [InlineData("-V")]
    [InlineData("--version")]
    public void Version_PrintsToolAndSemver(string flag)
    {
        CliResult r = Run(flag);
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Equal("timex 0.1.0\n", r.StdOut);
    }

    // ---- --help：示例段与退出码表（conventions §1.3 / §2） ----

    [Theory]
    [InlineData("timex -- dotnet build")]
    [InlineData("timex --runs 5 --warmup 1 -- dotnet build")]
    [InlineData("timex --timeout 10s -- long-running-app")]
    [InlineData("timex --json --runs 3 -- echo hello")]
    public void Help_ContainsExamples(string expectedExample)
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Contains("timex", r.StdOut);
        Assert.Contains("示例:", r.StdOut);
        Assert.Contains(expectedExample, r.StdOut);
    }

    [Fact]
    public void Help_ContainsExitCodeTable()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Contains("退出码:", r.StdOut);
        Assert.Contains("2    用法错误", r.StdOut);
        Assert.Contains("124  超时", r.StdOut);
    }

    [Fact]
    public void Help_ListsToolOptions()
    {
        CliResult r = Run("--help");
        Assert.Contains("--runs", r.StdOut);
        Assert.Contains("--warmup", r.StdOut);
        Assert.Contains("--timeout", r.StdOut);
        Assert.Contains("--json", r.StdOut);
    }

    // ---- 单轮计时：人类轨紧凑三行 ----

    [Fact]
    public void SingleRun_HumanTrackShowsCommandDurationExitCode()
    {
        CliResult r = Run(WithEcho("--no-color"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Contains($"Command: {CommandTimer.FormatCommand(Fixtures.Echo.File, Fixtures.Echo.Args)}", r.StdOut);
        Assert.Contains("Duration:", r.StdOut);
        Assert.Contains(" ms", r.StdOut);
        Assert.Contains("Exit code: 0", r.StdOut);
        // 单轮不出现表格与统计摘要
        Assert.DoesNotContain("Summary:", r.StdOut);
    }

    [Fact]
    public void SingleRun_NoColor_StdoutHasNoAnsiEscape()
    {
        CliResult r = Run(WithEcho("--no-color"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.DoesNotContain("\e[", r.StdOut);
    }

    // ---- --json：envelope 形态（conventions §3.2） ----

    [Fact]
    public void JsonOutput_EnvelopeShape()
    {
        CliResult r = Run(WithEcho("--json"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Contains("\"tool\":\"timex\"", r.StdOut);

        JsonElement root = Envelope(r.StdOut);
        Assert.Equal("timex", root.GetProperty("tool").GetString());
        Assert.Equal("0.1.0", root.GetProperty("version").GetString());
        Assert.Equal("timex", root.GetProperty("command").GetString());
        Assert.True(root.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("error").ValueKind);

        JsonElement result = root.GetProperty("result");
        Assert.Equal(1, result.GetProperty("runs").GetInt32());
        Assert.Equal(0, result.GetProperty("warmup_runs").GetInt32());
        JsonElement timings = result.GetProperty("timings");
        Assert.Equal(1, timings.GetArrayLength());
        Assert.Equal(1, timings[0].GetProperty("run").GetInt32());
        Assert.Equal(0, timings[0].GetProperty("exit_code").GetInt32());
        Assert.True(timings[0].GetProperty("duration_ms").GetDouble() > 0);
        Assert.Equal(1, result.GetProperty("statistics").GetProperty("count").GetInt32());
    }

    [Fact]
    public void MultiRun_JsonTimingsArrayMatchesRuns()
    {
        CliResult r = Run(WithEcho("--json", "--runs", "3"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(3, result.GetProperty("runs").GetInt32());
        Assert.Equal(3, result.GetProperty("timings").GetArrayLength());
        Assert.Equal(3, result.GetProperty("statistics").GetProperty("count").GetInt32());
    }

    [Fact]
    public void MultiRun_HumanTrackShowsPerRunTableAndSummary()
    {
        CliResult r = Run(WithEcho("--no-color", "--runs", "3"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Contains("Runs: 3", r.StdOut);
        Assert.Contains("Timings:", r.StdOut);
        Assert.Contains("[01]", r.StdOut);
        Assert.Contains("[03]", r.StdOut);
        Assert.Contains("Summary:", r.StdOut);
        foreach (string metric in new[] { "min", "max", "avg", "median", "total" })
        {
            Assert.Contains(metric, r.StdOut);
        }
    }

    [Fact]
    public void Warmup_RunsExecutedButNotCounted()
    {
        // --runs 2 --warmup 1：统计只含 2 次计时轮
        CliResult r = Run(WithEcho("--json", "--runs", "2", "--warmup", "1"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(2, result.GetProperty("runs").GetInt32());
        Assert.Equal(1, result.GetProperty("warmup_runs").GetInt32());
        Assert.Equal(2, result.GetProperty("timings").GetArrayLength());
        Assert.Equal(2, result.GetProperty("statistics").GetProperty("count").GetInt32());
    }

    [Fact]
    public void Warmup_HumanTrackNotesWarmupCount()
    {
        CliResult single = Run(WithEcho("--no-color", "--warmup", "1"));
        Assert.Equal(ExitCodes.Success, single.Exit);
        Assert.Contains("Warmup: 1", single.StdOut);

        CliResult multi = Run(WithEcho("--no-color", "--runs", "2", "--warmup", "1"));
        Assert.Equal(ExitCodes.Success, multi.Exit);
        Assert.Contains("Runs: 2 (warmup 1)", multi.StdOut);
    }

    // ---- -q/--quiet：仅平均耗时的毫秒数 ----

    [Fact]
    public void QuietMode_PrintsSingleNumericLine()
    {
        CliResult r = Run(WithEcho("-q"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        string line = Assert.Single(r.StdOut.TrimEnd('\n').Split('\n'));
        Assert.True(double.TryParse(line, out double avg), $"stdout 应为纯数值，实际 '{line}'");
        Assert.True(avg > 0, $"平均耗时应为正值，实际 {avg}");
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void QuietMode_SuppressesVerboseNotes()
    {
        // -q 抑制 verbose 说明（conventions §3.1）
        CliResult r = Run(WithEcho("-q", "-v", "--no-color"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Equal("", r.StdErr);
    }

    // ---- -v/--verbose：说明写 stderr，结果仍在 stdout ----

    [Fact]
    public void Verbose_WritesConfigNoteToStderr()
    {
        CliResult r = Run(WithEcho("-v", "--no-color", "--runs", "2", "--timeout", "30s"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Contains("timex: 计时 2 轮，预热 0 轮，单轮超时 30s", r.StdErr);
        Assert.Contains("Summary:", r.StdOut);
    }

    [Fact]
    public void Verbose_AnnotatesNonZeroExitRun_TimexStillExitsZero()
    {
        // 被计时命令以 3 退出：timex 自身仍以 0 退出，stderr 标注该轮次
        CliResult r = Run(["-v", "--no-color", "--", .. Fixtures.ExitThree.Tokens()]);
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Contains("第 1 轮以退出码 3 结束（计时本身仍成功）", r.StdErr);
        Assert.Contains("Exit code: 3", r.StdOut);
    }

    // ---- 退出码 3：--timeout 非法（conventions §2） ----

    [Fact]
    public void InvalidTimeout_HumanTrack_Exit3()
    {
        CliResult r = Run(["--timeout", "abc", "--no-color", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.StartsWith("timex: ", r.StdErr);
        Assert.Contains("invalid duration 'abc'", r.StdErr);
    }

    [Fact]
    public void JsonError_InvalidTimeout_FailEnvelopeExit3()
    {
        CliResult r = Run("--json", "--timeout", "abc", "--", "echo");
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement root = Envelope(r.StdOut);
        Assert.Equal("timex", root.GetProperty("tool").GetString());
        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("result").ValueKind);
        Assert.Equal("invalid_duration", root.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("invalid duration 'abc'", root.GetProperty("error").GetProperty("message").GetString());
        // JSON 轨错误不重复写 stderr（conventions §3.2）
        Assert.Equal("", r.StdErr);
    }

    // ---- 退出码 2：用法错误 ----

    [Theory]
    [InlineData("--runs=0")]
    [InlineData("--runs=-1")]
    public void InvalidRuns_Exit2(string runsArg)
    {
        CliResult r = Run([runsArg, "--no-color", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("--runs 必须为正整数", r.StdErr);
    }

    [Fact]
    public void InvalidRuns_SpaceSeparatedZero_Exit2()
    {
        CliResult r = Run(["--runs", "0", "--no-color", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("--runs 必须为正整数", r.StdErr);
    }

    [Fact]
    public void NegativeWarmup_Exit2()
    {
        CliResult r = Run(["--warmup=-1", "--no-color", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("--warmup 不能为负数", r.StdErr);
    }

    [Fact]
    public void MissingCommand_Exit2()
    {
        CliResult r = Run("--no-color");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("缺少要计时的命令", r.StdErr);
    }

    [Fact]
    public void BareInvocation_Exit2()
    {
        CliResult r = Run();
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("缺少要计时的命令", r.StdErr);
    }

    [Fact]
    public void SeparatorWithoutCommand_Exit2()
    {
        CliResult r = Run("--no-color", "--");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("缺少要计时的命令", r.StdErr);
    }

    [Fact]
    public void UnknownFlagWithoutSeparator_Exit2_SuggestsSeparator()
    {
        // 未用 -- 分隔时以 - 开头的首 token 视为写错的 flag（更可能是用法错误）
        CliResult r = Run("--no-such-flag", "--no-color");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("未知选项 '--no-such-flag'", r.StdErr);
    }

    [Fact]
    public void InvalidRunsValueType_Exit2()
    {
        // --runs 非整数：解析错误路径同样返回 2
        CliResult r = Run(["--runs", "abc", "--no-color", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.StartsWith("timex: ", r.StdErr);
        Assert.DoesNotContain("\e[", r.StdErr);
    }

    // ---- 退出码 1：命令无法启动 ----

    [Fact]
    public void CommandNotFound_Exit1()
    {
        CliResult r = Run("--no-color", "--", Fixtures.Missing);
        Assert.Equal(ExitCodes.Failure, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains($"command '{Fixtures.Missing}' not found or not executable", r.StdErr);
    }

    [Fact]
    public void CommandNotFound_JsonTrack_FailEnvelopeExit1()
    {
        CliResult r = Run("--json", "--", Fixtures.Missing);
        Assert.Equal(ExitCodes.Failure, r.Exit);
        JsonElement root = Envelope(r.StdOut);
        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal("command_not_found", root.GetProperty("error").GetProperty("code").GetString());
    }

    // ---- 退出码 124：单轮超时（对齐 GNU timeout） ----

    [Fact]
    public void Timeout_Exit124()
    {
        CliResult r = Run(["--timeout", "300ms", "--no-color", "--", .. Fixtures.Sleep.Tokens()]);
        Assert.Equal(ExitCodes.Timeout, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("timed out after 300ms", r.StdErr);
    }

    [Fact]
    public void Timeout_JsonTrack_FailEnvelopeExit124()
    {
        CliResult r = Run(["--json", "--timeout", "300ms", "--", .. Fixtures.Sleep.Tokens()]);
        Assert.Equal(ExitCodes.Timeout, r.Exit);
        JsonElement root = Envelope(r.StdOut);
        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal("timeout", root.GetProperty("error").GetProperty("code").GetString());
    }

    // ---- 被计时命令的选项归属（-- 之后一律原样转发） ----

    [Fact]
    public void OptionsAfterSeparator_BelongToTimedCommand()
    {
        // -- 之后的 --json 属于被计时命令：timex 自身仍走人类轨
        CliResult r = Run(["--no-color", "--", .. Fixtures.Echo.Tokens(), "--json"]);
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Contains("Duration:", r.StdOut);
        Assert.DoesNotContain("\"tool\"", r.StdOut);
        Assert.Contains("--json", r.StdOut);   // 命令行原样呈现于 Command: 行
    }

    [Fact]
    public void WithoutSeparator_CommandTokensRestoredInOrder()
    {
        // 未用 -- 分隔：命令 token 按原始书写顺序还原（含 timex 不认识的 flag）
        CliResult r = Run(["--runs", "1", "--no-color", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Contains($"Command: {CommandTimer.FormatCommand(Fixtures.Echo.File, Fixtures.Echo.Args)}", r.StdOut);
        Assert.Contains("Exit code: 0", r.StdOut);
    }

    // ---- 非 0 退出的被计时命令：timex 自身仍以 0 退出 ----

    [Fact]
    public void TimedCommandNonZeroExit_TimexExitsZero_ExitCodeInResult()
    {
        CliResult r = Run(["--json", "--", .. Fixtures.ExitThree.Tokens()]);
        Assert.Equal(ExitCodes.Success, r.Exit);
        JsonElement root = Envelope(r.StdOut);
        Assert.True(root.GetProperty("ok").GetBoolean());
        Assert.Equal(3, root.GetProperty("result").GetProperty("timings")[0].GetProperty("exit_code").GetInt32());
    }
}

/// <summary>颜色判定纯函数测试（conventions §3.3：--no-color > NO_COLOR > 非 TTY）。</summary>
public class ConsoleModeTests
{
    [Theory]
    [InlineData(true, null, true, false)]      // flag 优先：禁用
    [InlineData(false, "1", true, false)]      // NO_COLOR 非空：禁用
    [InlineData(false, "", true, true)]        // NO_COLOR 空串视为未设置
    [InlineData(false, null, false, false)]    // 非 TTY：禁用
    [InlineData(false, null, true, true)]      // 全通过：启用
    public void ShouldUseColor_DetectionOrder(bool noColorFlag, string? env, bool isTty, bool expected)
        => Assert.Equal(expected, ConsoleMode.ShouldUseColor(noColorFlag, env, isTty));

    [Fact]
    public void ErrorPrefix_ColorWrapsAnsi_NoColorPlain()
    {
        Assert.Equal("timex:", ConsoleMode.ErrorPrefix(color: false));
        Assert.Equal("\e[31mtimex:\e[0m", ConsoleMode.ErrorPrefix(color: true));
    }
}
