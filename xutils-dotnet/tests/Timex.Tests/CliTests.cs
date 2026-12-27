using System.Text.Json;
using Timex;

namespace Timex.Tests;

/// <summary>
/// 命令级测试（conventions §6：覆盖人类轨与 --json 轨；--help 每条示例即契约）。
/// 通过 Console 重定向在进程内调用 Program.Run；Console 为进程级共享状态，所有用例经全局锁串行执行。
/// 被计时命令一律用跨平台夹具（Windows cmd /c、Unix /bin/sh -c），
/// 被测命令字节流走系统句柄，不经 Console.SetOut/Error，另用独立进程验证。
/// </summary>
public partial class CliTests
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
                int exit = Program.Run(args);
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

    /// <summary>指定被计时命令夹具的 "-- COMMAND [ARGS...]" 参数拼接。</summary>
    private static string[] WithCommand((string File, string[] Args) fixture, params string[] timexOptions)
        => [.. timexOptions, "--", .. fixture.Tokens()];

    /// <summary>解析 stdout 中的 JSON envelope（脱离 JsonDocument 生命周期）。</summary>
    private static JsonElement Envelope(string stdout)
    {
        using JsonDocument doc = JsonDocument.Parse(stdout);
        return doc.RootElement.Clone();
    }

    [Theory]
    [InlineData("--min-time", "1s", "--min-time", "2s", "--max-runs", "2")]
    [InlineData("--min-time", "1s", "--max-runs")]
    [InlineData("--runs", "not-an-integer")]
    public void ParseErrors_WithJson_ProduceUsageEnvelope(params string[] options)
    {
        CliResult r = Run(WithEcho(["--json", .. options]));
        Assert.Equal(ExitCodes.Usage, r.Exit);
        JsonElement root = Envelope(r.StdOut);
        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal("usage_error", root.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("result").ValueKind);
        Assert.Empty(r.StdErr);
    }
    // ---- -V/--version（conventions §1.2：<tool> <semver>） ----

    [Theory]
    [InlineData("-V")]
    [InlineData("--version")]
    public void Version_PrintsToolAndSemver(string flag)
    {
        CliResult r = Run(flag);
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Equal("timex 0.8.0\n", r.StdOut);
    }

    // ---- --help：示例段与退出码表（conventions §1.3 / §2） ----

    [Theory]
    [InlineData("timex -- git --version")]
    [InlineData("timex --runs 5 --warmup 1 -- git --version")]
    [InlineData("timex --timeout 5s -- git --version")]
    [InlineData("timex --min-time 500ms --max-runs 20 -- git --version")]
    [InlineData("timex --json --discard-child-output -- git --version")]
    [InlineData("timex --json --child-output-dir . -- git --version")]
    [InlineData("timex --completion bash > timex-completion.bash")]
    [InlineData("timex --man > timex.1")]
    public void Help_ContainsExamples(string expectedExample)
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Contains("timex", r.StdOut);
        Assert.Contains("示例:", r.StdOut);
        string[] firstLines = r.StdOut.Split('\n').Take(15).Select(line => line.Trim()).ToArray();
        Assert.Contains("示例:", firstLines);
        Assert.Contains("timex -- git --version", firstLines);
        Assert.Contains(expectedExample, r.StdOut);
    }

    [Fact]
    public void Help_ExplainsTimingResultAndKeepsGenericErrorsInManual()
    {
        CliResult r = Run("--help");
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Contains("timex [options] -- COMMAND [ARGS...]", r.StdOut);
        Assert.Contains("计时完成返回 0", r.StdOut);
        foreach (string term in new[] { "退出码:", "envelope", "机器轨", "Show help", "Show version", "[<command>...]" })
            Assert.DoesNotContain(term, r.StdOut);
        Assert.Contains("查看用法和示例", r.StdOut);
        Assert.Contains("查看版本", r.StdOut);
        CliResult manual = Run("--man");
        Assert.Equal(0, manual.Exit);
        Assert.Contains(".SH EXIT STATUS", manual.StdOut);
    }

    [Fact]
    public void Help_ListsToolOptions()
    {
        CliResult r = Run("--help");
        Assert.Contains("--runs", r.StdOut);
        Assert.Contains("--warmup", r.StdOut);
        Assert.Contains("--timeout", r.StdOut);
        Assert.Contains("--json", r.StdOut);
        Assert.Contains("--exclude-failures", r.StdOut);
        Assert.Contains("--min-time", r.StdOut);
        Assert.Contains("--max-runs", r.StdOut);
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
        Assert.Equal("0.8.0", root.GetProperty("version").GetString());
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
        Assert.False(result.TryGetProperty("sampling", out _), "未开启自动采样时不得写出 sampling");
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
        foreach (string metric in new[] { "min", "max", "avg", "median", "stddev", "total" })
        {
            Assert.Contains(metric, r.StdOut);
        }
    }

    [Fact]
    public void MultiRun_JsonStatisticsContainsStddevMs()
    {
        // statistics 与人类轨同源：--json 轨恒定输出 stddev_ms（样本标准差，非负）
        CliResult r = Run(WithEcho("--json", "--runs", "3"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        JsonElement statistics = Envelope(r.StdOut).GetProperty("result").GetProperty("statistics");
        Assert.True(statistics.TryGetProperty("stddev_ms", out JsonElement stddev), "statistics 应含 stddev_ms");
        Assert.True(stddev.GetDouble() >= 0, $"stddev_ms 应非负，实际 {stddev.GetDouble()}");
    }

    // ---- p95_ms/p99_ms：样本不足 20 时为 null，达 20 时为数值（两轨同源） ----

    [Fact]
    public void MultiRun_JsonStatistics_ContainsP95P99_Null()
    {
        // 样本不足 20（3 轮）：p95_ms/p99_ms 字段恒存在但为 null（schema 稳定，消费方无需判空）
        CliResult r = Run(WithEcho("--json", "--runs", "3"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        JsonElement statistics = Envelope(r.StdOut).GetProperty("result").GetProperty("statistics");
        Assert.True(statistics.TryGetProperty("p95_ms", out JsonElement p95), "statistics 应含 p95_ms");
        Assert.True(statistics.TryGetProperty("p99_ms", out JsonElement p99), "statistics 应含 p99_ms");
        Assert.Equal(JsonValueKind.Null, p95.ValueKind);
        Assert.Equal(JsonValueKind.Null, p99.ValueKind);
    }

    [Fact]
    public void MultiRun_JsonStatistics_ContainsP95P99_Values()
    {
        // 样本达 20 轮：p95_ms/p99_ms 为数值，且满足 p95 ≤ p99 ≤ max（百分位单调且不超过最大值，容差断言不断具体毫秒值）
        CliResult r = Run(WithEcho("--json", "--runs", "20"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        JsonElement statistics = Envelope(r.StdOut).GetProperty("result").GetProperty("statistics");
        Assert.True(statistics.TryGetProperty("p95_ms", out JsonElement p95), "statistics 应含 p95_ms");
        Assert.True(statistics.TryGetProperty("p99_ms", out JsonElement p99), "statistics 应含 p99_ms");
        Assert.Equal(JsonValueKind.Number, p95.ValueKind);
        Assert.Equal(JsonValueKind.Number, p99.ValueKind);
        double max = statistics.GetProperty("max_ms").GetDouble();
        Assert.True(p95.GetDouble() <= p99.GetDouble(), $"p95 应 ≤ p99，实际 p95={p95.GetDouble()} p99={p99.GetDouble()}");
        Assert.True(p99.GetDouble() <= max, $"p99 应 ≤ max，实际 p99={p99.GetDouble()} max={max}");
    }

    [Fact]
    public void MultiRun_HumanTrack_ShowsP95P99_When20Runs()
    {
        // 样本达 20 轮：人类轨 Summary 段出现 p95/p99 行
        CliResult r = Run(WithEcho("--no-color", "--runs", "20"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Contains("Summary:", r.StdOut);
        Assert.Contains("p95", r.StdOut);
        Assert.Contains("p99", r.StdOut);
    }

    [Fact]
    public void MultiRun_HumanTrack_NoP95P99_When3Runs()
    {
        // 样本不足 20（3 轮）：人类轨不呈现 p95/p99 行（与 --json 轨的 null 同源）
        CliResult r = Run(WithEcho("--no-color", "--runs", "3"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Contains("Summary:", r.StdOut);
        Assert.DoesNotContain("p95", r.StdOut);
        Assert.DoesNotContain("p99", r.StdOut);
    }

    // ---- --resources：schema 稳定性（字段恒存在；支持平台采集到正值，其余平台降级为 null） ----

    [Fact]
    public void Resources_JsonTrack_FieldsAlwaysPresent()
    {
        // 用 Fixtures.Brief（非瞬间命令）确保 Windows 下轮询采样、Unix 下 getrusage 差值都能确定性采到非零值
        CliResult r = Run(WithCommand(Fixtures.Brief, "--json", "--resources"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        // 顶层与逐轮均恒含 resources 字段（schema 稳定，消费方无需判空）
        Assert.True(result.TryGetProperty("resources", out JsonElement top), "result 应含 resources");
        JsonElement timing0 = result.GetProperty("timings")[0];
        Assert.True(timing0.TryGetProperty("resources", out JsonElement perRun), "timings[] 应含 resources");
        if (OperatingSystem.IsWindows())
        {
            // Windows 存活期轮询：峰值工作集为正，Unix 扩展字段恒存在但为 null
            Assert.Equal(JsonValueKind.Object, top.ValueKind);
            Assert.Equal(JsonValueKind.Object, perRun.ValueKind);
            Assert.True(top.GetProperty("peak_working_set_bytes").GetInt64() > 0);
            Assert.Equal(JsonValueKind.Null, top.GetProperty("max_rss_bytes").ValueKind);
            Assert.Equal(JsonValueKind.Null, top.GetProperty("minor_page_faults").ValueKind);
        }
        else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            // Linux/macOS getrusage 差值法：max_rss_bytes 为正，Windows 专属峰值字段恒为 0
            Assert.Equal(JsonValueKind.Object, top.ValueKind);
            Assert.Equal(JsonValueKind.Object, perRun.ValueKind);
            Assert.Equal(0L, top.GetProperty("peak_working_set_bytes").GetInt64());
            Assert.Equal(0L, top.GetProperty("peak_paged_memory_bytes").GetInt64());
            Assert.True(top.GetProperty("user_cpu_ms").GetDouble() >= 0);
            Assert.True(top.GetProperty("total_cpu_ms").GetDouble() >= 0);
            Assert.Equal(JsonValueKind.Number, top.GetProperty("minor_page_faults").ValueKind);
            Assert.Equal(JsonValueKind.Number, top.GetProperty("voluntary_context_switches").ValueKind);
            JsonElement rss = top.GetProperty("max_rss_bytes");
            if (OperatingSystem.IsLinux())
            {
                Assert.Equal(JsonValueKind.Number, rss.ValueKind);
                Assert.True(rss.GetInt64() > 0, $"Linux VmHWM 应为正，实际 {rss}");
            }
            else if (rss.ValueKind == JsonValueKind.Number)
            {
                Assert.True(rss.GetInt64() > 0);
            }
        }
        else
        {
            // 其余平台降级为 null（schema 形状稳定，不抛异常）
            Assert.Equal(JsonValueKind.Null, top.ValueKind);
            Assert.Equal(JsonValueKind.Null, perRun.ValueKind);
        }
    }

    [Fact]
    public void Resources_JsonTrack_UnixFieldsPresentAsNullOnWindows()
    {
        // v0.3 schema 回归护栏：逐轮 resources 亦恒含五个 Unix 字段（Windows 上为 null），字段名与 snake_case 契约一致
        CliResult r = Run(WithEcho("--json", "--resources"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        JsonElement perRun = Envelope(r.StdOut).GetProperty("result").GetProperty("timings")[0].GetProperty("resources");
        if (perRun.ValueKind != JsonValueKind.Object)
        {
            // 不支持采集的平台：整个 resources 为 null，无字段可校
            Assert.False(ResourceSnapshot.PlatformSupported);
            return;
        }
        foreach (string field in new[]
        {
            "max_rss_bytes", "minor_page_faults", "major_page_faults",
            "voluntary_context_switches", "involuntary_context_switches",
        })
        {
            Assert.True(perRun.TryGetProperty(field, out JsonElement value), $"逐轮 resources 应恒含 {field}");
            if (OperatingSystem.IsWindows())
            {
                Assert.Equal(JsonValueKind.Null, value.ValueKind);
            }
        }
    }

    [Fact]
    public void Resources_NotRequested_JsonFieldsAreNull()
    {
        // 未开 --resources：字段仍存在但恒为 null（不采集即不产出）
        CliResult r = Run(WithEcho("--json"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(JsonValueKind.Null, result.GetProperty("resources").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("timings")[0].GetProperty("resources").ValueKind);
    }

    [Fact]
    public void Resources_MultiRun_JsonAggregatePeakIsMaxOfPerRunPeaks()
    {
        // §2.3 示例 "timex --runs 10 --resources" 的核心语义——多轮聚合（峰值类取各轮 max、CPU 取各轮 avg）
        // 在 CLI 层端到端走通。轮数取 3 只为控制测试耗时，聚合规则与轮数无关。
        const int runs = 3;
        // 用 Fixtures.Brief（非瞬间命令）：每轮都有足够存活期供轮询采样命中，避免亚毫秒进程漏采导致 flaky
        CliResult r = Run(WithCommand(Fixtures.Brief, "--json", "--resources", "--runs", $"{runs}"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        JsonElement timings = result.GetProperty("timings");
        Assert.Equal(runs, result.GetProperty("runs").GetInt32());
        Assert.Equal(runs, timings.GetArrayLength());

        JsonElement aggregate = result.GetProperty("resources");
        if (!ResourceSnapshot.PlatformSupported)
        {
            // 不支持采集的平台：逐轮与顶层聚合一律降级为 null（schema 形状稳定，不抛异常）
            Assert.Equal(JsonValueKind.Null, aggregate.ValueKind);
            for (int i = 0; i < runs; i++)
            {
                Assert.Equal(JsonValueKind.Null, timings[i].GetProperty("resources").ValueKind);
            }
            return;
        }

        Assert.Equal(JsonValueKind.Object, aggregate.ValueKind);
        double[] perRunUserCpu = new double[runs];
        if (OperatingSystem.IsWindows())
        {
            long[] perRunPeaks = new long[runs];
            for (int i = 0; i < runs; i++)
            {
                JsonElement perRun = timings[i].GetProperty("resources");
                Assert.Equal(JsonValueKind.Object, perRun.ValueKind);
                perRunPeaks[i] = perRun.GetProperty("peak_working_set_bytes").GetInt64();
                perRunUserCpu[i] = perRun.GetProperty("user_cpu_ms").GetDouble();
                Assert.True(perRunPeaks[i] > 0, $"第 {i + 1} 轮峰值工作集应为正，实际 {perRunPeaks[i]}");
            }
            // 峰值内存：顶层聚合恒等于各轮最大值
            Assert.Equal(perRunPeaks.Max(), aggregate.GetProperty("peak_working_set_bytes").GetInt64());
        }
        else
        {
            // Linux/macOS：Linux 用 VmHWM 下界（应逐轮为正）；macOS 仅创新高时有值，否则 null
            long?[] perRunMaxRss = new long?[runs];
            for (int i = 0; i < runs; i++)
            {
                JsonElement perRun = timings[i].GetProperty("resources");
                Assert.Equal(JsonValueKind.Object, perRun.ValueKind);
                JsonElement rss = perRun.GetProperty("max_rss_bytes");
                perRunUserCpu[i] = perRun.GetProperty("user_cpu_ms").GetDouble();
                perRunMaxRss[i] = rss.ValueKind == JsonValueKind.Null ? null : rss.GetInt64();
                Assert.Equal(JsonValueKind.Number, perRun.GetProperty("minor_page_faults").ValueKind);
                if (OperatingSystem.IsLinux())
                {
                    Assert.True(perRunMaxRss[i] > 0, $"Linux 第 {i + 1} 轮 VmHWM 应为正，实际 {perRunMaxRss[i]}");
                }
            }
            long[] known = [.. perRunMaxRss.Where(v => v is not null).Select(v => v!.Value)];
            if (known.Length == 0)
            {
                Assert.Equal(JsonValueKind.Null, aggregate.GetProperty("max_rss_bytes").ValueKind);
            }
            else
            {
                Assert.Equal(known.Max(), aggregate.GetProperty("max_rss_bytes").GetInt64());
            }
        }
        // CPU 用户态：顶层聚合为各轮平均值（各分量独立三位取整，容差 1 个末位）
        double aggregateUserCpu = aggregate.GetProperty("user_cpu_ms").GetDouble();
        Assert.True(
            Math.Abs(aggregateUserCpu - perRunUserCpu.Average()) <= 0.001,
            $"顶层 user_cpu_ms 应为各轮平均：聚合 {aggregateUserCpu}，逐轮平均 {perRunUserCpu.Average()}");
    }

    // ---- --resources：人类轨 Resources 段（conventions §3.1 双轨同源，两轨都必须有断言） ----

    [Fact]
    public void Resources_HumanTrack_SupportedPlatformsShowMetricRows_OthersShowPlatformNote()
    {
        // 用 Fixtures.Brief（非瞬间命令）：确保 Windows 下轮询采样确定性命中，避免亚毫秒进程漏采导致 flaky
        CliResult r = Run(WithCommand(Fixtures.Brief, "--no-color", "--resources"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        if (!ResourceSnapshot.PlatformSupported)
        {
            // 不支持的平台：不产出指标块，只以一行说明代替（避免用户误以为字段丢失）
            Assert.Contains("Resources:", r.StdOut);
            Assert.Contains("当前平台不支持资源采集", r.StdOut);
            Assert.DoesNotContain("peak mem", r.StdOut);
            Assert.DoesNotContain("max rss", r.StdOut);
            return;
        }
        // 支持平台：Resources: 段标题 + 指标行，顺序即 Results.AppendResources
        string[] lines = r.StdOut.Split('\n');
        int title = Array.FindIndex(lines, line => line == "Resources:");
        Assert.True(title >= 0, $"人类轨应含 Resources: 段标题，实际 stdout：\n{r.StdOut}");
        string[] metrics = [.. lines[(title + 1)..].Select(line => line.Trim()).Where(line => line.Length > 0)];
        if (OperatingSystem.IsWindows())
        {
            // Windows 四行（峰值内存 MiB，CPU user/sys/total ms），v0.2 起逐字节不变
            Assert.Equal(4, metrics.Length);
            Assert.StartsWith("peak mem", metrics[0]);
            Assert.EndsWith("MiB", metrics[0]);
            Assert.StartsWith("cpu user", metrics[1]);
            Assert.EndsWith("ms", metrics[1]);
            Assert.StartsWith("cpu sys", metrics[2]);
            Assert.EndsWith("ms", metrics[2]);
            Assert.StartsWith("cpu total", metrics[3]);
            Assert.EndsWith("ms", metrics[3]);
        }
        else
        {
            // Linux 有 VmHWM 必有 max rss 行；macOS 未创新高时跳过该行
            if (metrics[0].StartsWith("max rss", StringComparison.Ordinal))
            {
                Assert.Equal(8, metrics.Length);
                Assert.EndsWith("MiB", metrics[0]);
                Assert.StartsWith("cpu user", metrics[1]);
                Assert.StartsWith("cpu sys", metrics[2]);
                Assert.StartsWith("cpu total", metrics[3]);
                Assert.StartsWith("minflt", metrics[4]);
                Assert.StartsWith("majflt", metrics[5]);
                Assert.StartsWith("nvcsw", metrics[6]);
                Assert.StartsWith("nivcsw", metrics[7]);
            }
            else
            {
                Assert.Equal(7, metrics.Length);
                Assert.StartsWith("cpu user", metrics[0]);
                Assert.StartsWith("nivcsw", metrics[6]);
            }
            Assert.DoesNotContain("peak mem", r.StdOut);
        }
    }

    [Fact]
    public void Resources_NotRequested_HumanTrackHasNoResourcesBlock()
    {
        // 反向断言：未开 --resources 时人类轨不得出现 Resources: 段（不采集即不产出，与 --json 轨的 null 同源）
        CliResult single = Run(WithEcho("--no-color"));
        Assert.Equal(ExitCodes.Success, single.Exit);
        Assert.DoesNotContain("Resources:", single.StdOut);
        Assert.DoesNotContain("peak mem", single.StdOut);

        CliResult multi = Run(WithEcho("--no-color", "--runs", "2"));
        Assert.Equal(ExitCodes.Success, multi.Exit);
        Assert.DoesNotContain("Resources:", multi.StdOut);
        Assert.DoesNotContain("cpu total", multi.StdOut);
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

    // ---- environment 环境快照（JSON 轨恒定输出；人类轨仅 -v 及以上显示） ----

    [Fact]
    public void JsonOutput_ContainsEnvironmentObject()
    {
        // --json 轨：result.environment 恒为对象，含 6 个子字段且类型正确（snake_case 命名策略）
        CliResult r = Run(WithEcho("--json"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.True(result.TryGetProperty("environment", out JsonElement env), "result 应含 environment");
        Assert.Equal(JsonValueKind.Object, env.ValueKind);
        Assert.Equal(JsonValueKind.String, env.GetProperty("os_name").ValueKind);
        Assert.Equal(JsonValueKind.String, env.GetProperty("os_version").ValueKind);
        Assert.Equal(JsonValueKind.String, env.GetProperty("os_arch").ValueKind);
        Assert.Equal(JsonValueKind.Number, env.GetProperty("processor_count").ValueKind);
        Assert.Equal(JsonValueKind.Number, env.GetProperty("total_memory_bytes").ValueKind);
        Assert.Equal(JsonValueKind.String, env.GetProperty("cwd").ValueKind);
        Assert.True(env.GetProperty("processor_count").GetInt32() > 0);
    }

    [Fact]
    public void HumanTrack_Default_NoEnvironment()
    {
        // 默认人类轨：不显示 Environment: 段（仅 -v 及以上才追加）
        CliResult r = Run(WithEcho("--no-color"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.DoesNotContain("Environment:", r.StdOut);
    }

    [Fact]
    public void HumanTrack_Verbose_ShowsEnvironment()
    {
        // -v 人类轨：stdout 追加 Environment: 段（os/cpus/memory/cwd），与 --json 轨同源
        CliResult r = Run(WithEcho("-v", "--no-color"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Contains("Environment:", r.StdOut);
        Assert.Contains("os", r.StdOut);
        Assert.Contains("cpus", r.StdOut);
        Assert.Contains("cwd", r.StdOut);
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
        // 尾段含资源开关状态：未传 --resources 时为“关”，且不得出现平台不支持提示
        Assert.Contains("timex: 计时 2 轮，预热 0 轮，单轮超时 30s，资源采集 关", r.StdErr);
        Assert.DoesNotContain("当前平台不支持资源采集", r.StdErr);
        Assert.Contains("Summary:", r.StdOut);
    }

    [Fact]
    public void Verbose_Resources_ConfigNoteShowsEnabledAndPlatformSupport()
    {
        CliResult r = Run(WithEcho("-v", "--no-color", "--resources"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        // 开启态：ConfigNote 尾段为“资源采集 开”
        Assert.Contains("资源采集 开", r.StdErr);
        if (ResourceSnapshot.PlatformSupported)
        {
            // Windows/Linux/macOS 均可采集：不得出现平台不支持提示
            Assert.DoesNotContain("当前平台不支持资源采集", r.StdErr);
        }
        else
        {
            // 其余平台：追加一行显式提示，说明字段为 null 而非丢失
            Assert.Contains("timex: 当前平台不支持资源采集，字段为 null", r.StdErr);
        }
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

    // ---- -vv（Verbose≥2）：每轮资源诊断写 stderr（仅 --resources 且平台支持采集；纯字符串断言） ----

    [Fact]
    public void VeryVerbose_Resources_PrintsPerRunDiagnostic()
    {
        // Brief 而非 echo：Linux 的 VmHWM 要在进程仍存活时采到；瞬间命令会漏采，诊断变成「未创新高」且不含 MiB。
        CliResult r = Run(WithCommand(Fixtures.Brief, "-vv", "--no-color", "--resources"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        if (!ResourceSnapshot.PlatformSupported)
        {
            // 不支持采集的平台 Resources 为 null，-vv 也不打印资源诊断
            Assert.DoesNotContain("峰值内存", r.StdErr);
            Assert.DoesNotContain("最大常驻", r.StdErr);
            return;
        }
        Assert.Contains("第 1 轮：CPU 用户态", r.StdErr);
        Assert.Contains("内核态", r.StdErr);
        // 内存行文案按平台分派：Windows 报峰值工作集，Linux/macOS 报 ru_maxrss 高水位
        Assert.Contains(OperatingSystem.IsWindows() ? "峰值内存" : "最大常驻", r.StdErr);
        Assert.Contains("MiB", r.StdErr);
    }

    [Fact]
    public void VeryVerbose_WithoutResources_NoResourceDiagnostic()
    {
        // 未开 --resources：即使 -vv 也不打印资源诊断（Resources 为 null）
        CliResult r = Run(WithEcho("-vv", "--no-color"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.DoesNotContain("峰值内存", r.StdErr);
        Assert.DoesNotContain("最大常驻", r.StdErr);
    }

    [Fact]
    public void Quiet_SuppressesResourceDiagnostic()
    {
        // -q 抑制一切 verbose 说明（含 -vv 资源诊断）
        CliResult r = Run(WithEcho("-q", "-vv", "--no-color", "--resources"));
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Equal("", r.StdErr);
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

    [Fact]
    public void TimeoutSingleSegmentOverflow_Exit3_JsonEnvelope()
    {
        CliResult r = Run("--json", "--timeout", new string('9', 300) + "s", "--", "echo");
        AssertInvalidDurationEnvelope(r);
    }

    [Fact]
    public void TimeoutCumulativeOverflow_Exit3_JsonEnvelope()
    {
        CliResult r = Run("--json", "--timeout", "600000000000s600000000000s", "--", "echo");
        AssertInvalidDurationEnvelope(r);
    }

    private static void AssertInvalidDurationEnvelope(CliResult r)
    {
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal(3, r.Exit);
        Assert.Equal("", r.StdErr);
        JsonElement env = Envelope(r.StdOut);
        Assert.Equal("timex", env.GetProperty("tool").GetString());
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_duration", env.GetProperty("error").GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(env.GetProperty("error").GetProperty("message").GetString()));
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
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
    public void EmptyCommand_IsUsageErrorWithoutFrameworkStack()
    {
        CliResult r = Run("--json", "--", "");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Empty(r.StdErr);
        Assert.Equal("usage_error", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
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
    public void WithoutSeparator_DoNotStartCommand()
    {
        CliResult r = Run(["--runs", "1", "--no-color", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Empty(r.StdOut);
        Assert.Contains(" -- ", r.StdErr);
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
        Assert.Equal(1, root.GetProperty("result").GetProperty("statistics").GetProperty("nonzero_runs").GetInt32());
        Assert.Equal("", r.StdErr);
    }

    [Fact]
    public void HumanTrack_NonZeroExit_WarnsOnStderrWithoutVerbose()
    {
        CliResult r = Run(["--no-color", "--", .. Fixtures.ExitThree.Tokens()]);
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Contains("1 轮以非 0 退出", r.StdErr);
        Assert.Contains("Exit code: 3", r.StdOut);
        Assert.DoesNotContain("第 1 轮以退出码", r.StdErr);
    }

    [Fact]
    public void ExcludeFailures_DropsNonZeroFromStatistics_KeepsTimings()
    {
        CliResult r = Run(["--json", "--runs", "2", "--exclude-failures", "--", .. Fixtures.ExitThree.Tokens()]);
        Assert.Equal(ExitCodes.Success, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(2, result.GetProperty("timings").GetArrayLength());
        JsonElement statistics = result.GetProperty("statistics");
        Assert.Equal(0, statistics.GetProperty("count").GetInt32());
        Assert.Equal(2, statistics.GetProperty("nonzero_runs").GetInt32());
        foreach (string metric in new[] { "min_ms", "max_ms", "avg_ms", "median_ms", "stddev_ms", "p95_ms", "p99_ms" })
            Assert.Equal(JsonValueKind.Null, statistics.GetProperty(metric).ValueKind);
        Assert.Equal(0.0, statistics.GetProperty("total_ms").GetDouble());
    }

    [Fact]
    public void Quiet_ExcludedOnlyRun_DoesNotReportZeroMilliseconds()
    {
        CliResult r = Run(["-q", "--exclude-failures", "--", .. Fixtures.ExitThree.Tokens()]);
        Assert.Equal(0, r.Exit);
        Assert.Equal("N/A\n", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    [Fact]
    public void ExcludeFailures_HelpExample_RunsAgainstExitThree()
    {
        // §2.3 示例即契约：形态与 flaky-cmd 相同，夹具用确定非 0 的 ExitThree
        CliResult r = Run(["--no-color", "--runs", "5", "--exclude-failures", "--", .. Fixtures.ExitThree.Tokens()]);
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Contains("nonzero", r.StdOut);
        Assert.Contains("5 轮以非 0 退出", r.StdErr);
        Assert.Contains("测量 5 轮，参与统计 0 轮，非 0 退出 5 轮", r.StdOut);
        Assert.Contains("没有可统计的成功轮次", r.StdOut);
        Assert.DoesNotContain("avg", r.StdOut);
    }

    // ---- v0.5 自动采样：选项校验（启动子进程前失败）与双轨形状 ----

    [Fact]
    public void Sampling_MissingPair_Exit2_DoesNotStart()
    {
        CliResult r = Run(["--min-time", "1s", "--no-color", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("必须同时指定", r.StdErr);
    }

    [Fact]
    public void Sampling_OnlyMaxRuns_Exit2()
    {
        CliResult r = Run(["--max-runs", "3", "--no-color", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("必须同时指定", r.StdErr);
    }

    [Fact]
    public void Sampling_DuplicateMinTime_Exit2()
    {
        CliResult r = Run(["--min-time", "1s", "--min-time", "2s", "--max-runs", "3", "--no-color", "--", .. Fixtures.Echo.Tokens()]);
        // 重复选项由解析器在进入动作前拒绝，退出码仍是 2，且不会启动命令。
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Equal("", r.StdOut);
        Assert.Contains("--min-time", r.StdErr);
    }

    [Fact]
    public void Sampling_ConflictsWithExplicitRuns_Exit2()
    {
        CliResult r = Run(["--runs", "2", "--min-time", "1s", "--max-runs", "3", "--no-color", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.Contains("互斥", r.StdErr);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("0s")]
    [InlineData("abc")]
    public void Sampling_InvalidMinTime_Exit3(string duration)
    {
        CliResult r = Run(["--json", "--min-time", duration, "--max-runs", "3", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        Assert.Equal("invalid_duration", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("100001")]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("1.5")]
    public void Sampling_InvalidMaxRuns_Exit3(string runs)
    {
        CliResult r = Run(["--json", "--min-time", "1s", "--max-runs", runs, "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.InvalidInput, r.Exit);
        JsonElement error = Envelope(r.StdOut).GetProperty("error");
        Assert.Equal("invalid_max_runs", error.GetProperty("code").GetString());
        Assert.Contains(runs, error.GetProperty("message").GetString());
    }

    [Fact]
    public void Sampling_HelpExampleShape_StopsOnMaxRuns_HumanAndQuiet()
    {
        // §2.3 示例即契约：形态与 `--min-time 2s --max-runs 20` 相同。echo 远短于 60m，故停在上限。
        CliResult human = Run(["--no-color", "--min-time", "60m", "--max-runs", "2", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Success, human.Exit);
        Assert.Contains("Sampling:", human.StdOut);
        Assert.Contains("target", human.StdOut);
        Assert.Contains("elapsed", human.StdOut);
        Assert.Contains("met", human.StdOut);
        Assert.Contains("no", human.StdOut);
        Assert.Contains("max_runs", human.StdOut);
        Assert.Contains("Runs: 2", human.StdOut);

        CliResult quiet = Run(["-q", "--min-time", "60m", "--max-runs", "2", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Success, quiet.Exit);
        string line = Assert.Single(quiet.StdOut.TrimEnd('\n').Split('\n'));
        Assert.True(double.TryParse(line, out _), $"quiet 应只剩平均毫秒数，实际 '{line}'");
        Assert.DoesNotContain("Sampling:", quiet.StdOut);
        Assert.DoesNotContain("max_runs", quiet.StdOut);
    }

    [Fact]
    public void Sampling_Json_ReportsBudgetAndOmitsNothingInsideSampling()
    {
        CliResult r = Run(["--json", "--min-time", "60m", "--max-runs", "2", "--warmup", "1", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Success, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(2, result.GetProperty("runs").GetInt32());
        Assert.Equal(1, result.GetProperty("warmup_runs").GetInt32());
        Assert.Equal(2, result.GetProperty("timings").GetArrayLength());
        JsonElement sampling = result.GetProperty("sampling");
        Assert.Equal(3_600_000, sampling.GetProperty("min_time_ms").GetDouble());
        Assert.Equal(2, sampling.GetProperty("max_runs").GetInt32());
        Assert.False(sampling.GetProperty("target_met").GetBoolean());
        Assert.Equal("max_runs", sampling.GetProperty("stop_reason").GetString());
        Assert.True(sampling.GetProperty("elapsed_ms").GetDouble() > 0);
    }

    [Fact]
    public void Sampling_Verbose_NamesTargetInsteadOfFixedRuns()
    {
        CliResult r = Run(["-v", "--no-color", "--min-time", "2s", "--max-runs", "20", "--", .. Fixtures.Echo.Tokens()]);
        Assert.Equal(ExitCodes.Success, r.Exit);
        Assert.Contains("自动采样 目标 2s，最多 20 轮", r.StdErr);
        Assert.DoesNotContain("计时 1 轮", r.StdErr);
    }

    [Fact]
    public void Sampling_ExcludeFailures_DoesNotAddSuccessfulRuns()
    {
        CliResult r = Run(["--json", "--min-time", "60m", "--max-runs", "3", "--exclude-failures", "--", .. Fixtures.ExitThree.Tokens()]);
        Assert.Equal(ExitCodes.Success, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(3, result.GetProperty("runs").GetInt32());
        Assert.Equal(3, result.GetProperty("timings").GetArrayLength());
        Assert.Equal(0, result.GetProperty("statistics").GetProperty("count").GetInt32());
        Assert.Equal(3, result.GetProperty("statistics").GetProperty("nonzero_runs").GetInt32());
        Assert.Equal("max_runs", result.GetProperty("sampling").GetProperty("stop_reason").GetString());
        Assert.False(result.GetProperty("sampling").GetProperty("target_met").GetBoolean());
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
