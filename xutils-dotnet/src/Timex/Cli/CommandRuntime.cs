using System.CommandLine;
using System.CommandLine.Parsing;

namespace Timex;

/// <summary>工具选项集合（--runs / --warmup / --timeout / --resources / 自动采样 与被计时命令参数），供运行骨架统一读值。</summary>
internal sealed record ToolOptions(
    Option<int> Runs,
    Option<int> Warmup,
    Option<string> Timeout,
    Option<bool> Resources,
    Option<bool> ExcludeFailures,
    Option<string> MinTime,
    Option<string> MaxRuns,
    Option<bool> DiscardChildOutput,
    Option<string> ChildOutputDir,
    Argument<string[]> Command);

/// <summary>
/// 命令运行骨架：解析后的执行编排与双轨输出/错误映射（conventions §3）。
/// 装配（选项、命令树）由 Cli/Commands/RootCommand 负责，实际执行统一收敛到本类。
/// </summary>
internal static class CommandRuntime
{
    /// <summary>
    /// 执行计时编排：还原命令 token、校验选项、跑计时、双轨输出，并映射退出码。
    /// 被计时命令非 0 退出时 timex 仍返回 0（退出码透传语义：退出码只进结果数据）。
    /// </summary>
    internal static async Task<int> ExecuteAsync(
        ParseResult parseResult,
        GlobalOptions globals,
        ToolOptions tools,
        string[] rawArgs,
        string[] explicitCommand,
        ResponseFileCache responses,
        CancellationToken ct)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            // -- 分隔优先；未用分隔符时从原始 args 还原命令 token 序列
            string[] tokens = explicitCommand.Length > 0
                ? explicitCommand
                : CommandBinding.Restore(rawArgs, parseResult, tools.Command, responses);
            if (tokens.Length == 0 || tokens[0].Length == 0)
            {
                throw TimexException.UsageError("缺少要计时的命令；用法：timex [options] -- COMMAND [ARGS...]");
            }
            // 未用 -- 分隔时，以 - 开头的首 token 更可能是写错的 flag 而非命令名：
            // 报用法错误（2）而不是当作命令去启动（真要计时此类命令，用 -- 显式分隔）
            if (explicitCommand.Length == 0 && tokens[0].StartsWith('-'))
            {
                throw TimexException.UsageError($"未知选项 '{tokens[0]}'；若它是要计时的命令，请用 -- 分隔：timex [options] -- {tokens[0]} ...");
            }

            // 采样选项在启动子进程之前校验：缺项/重复/冲突为 2，非法时长或轮次上限为 3
            SamplingBinding.Selection? sampling = SamplingBinding.Read(parseResult, tools);
            int runs = parseResult.GetValue(tools.Runs);
            int warmup = parseResult.GetValue(tools.Warmup);
            if (sampling is null && runs < 1)
            {
                throw TimexException.UsageError($"--runs 必须为正整数，收到 {runs}");
            }
            if (warmup < 0)
            {
                throw TimexException.UsageError($"--warmup 不能为负数，收到 {warmup}");
            }
            string? timeoutText = parseResult.GetValue(tools.Timeout);
            TimeSpan? timeout = timeoutText is null ? null : DurationParser.Parse(timeoutText);
            bool collectResources = parseResult.GetValue(tools.Resources);
            bool excludeFailures = parseResult.GetValue(tools.ExcludeFailures);

            ConfigNote(ctx, runs, warmup, timeoutText, collectResources, excludeFailures, sampling);
            // -vv（Verbose≥2）且非 -q 时，每轮结束实时打印资源诊断（Core 仅回调，I/O 在此）
            Action<RunTiming>? onRunCompleted = ctx.Verbose >= 2 && !ctx.Quiet
                ? timing => ResourceRunNote(ctx, timing)
                : null;
            // 环境快照采集（Cli 层副作用）：每次调用尽力捕获一次（异常降级为 null），注入 Core 供 JSON 轨 result.environment 输出
            EnvironmentDto? env = EnvironmentProbe.TryCapture();
            TimexResult result;
            using (ChildOutput? output = OpenChildOutput(parseResult, tools, explicitCommand.Length > 0))
            {
                result = await CommandTimer.ExecuteAsync(
                    tokens[0], tokens[1..], runs, warmup, timeout, ct, collectResources, onRunCompleted, env, excludeFailures,
                    sampling?.Budget, childOutput: output);
            }

            Console.WriteLine(ctx.Json
                ? JsonOut.Envelope(result)
                : ctx.Quiet ? result.ToQuietLine() : result.ToHumanBlock(ctx.Color, collectResources, showEnvironment: ctx.Verbose >= 1));
            FailedRunNote(ctx, result);
            // 计时成功即 0：被计时命令自身的非 0 退出码只体现在结果数据中
            return ExitCodes.Success;
        }
        catch (TimexException e)
        {
            return Fail(ctx, e.Code, e.Message, e.ExitCode);
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C：子进程已被终止，无完整计时结果
            return Fail(ctx, "cancelled", "timing cancelled", ExitCodes.Failure);
        }
    }

    private static ChildOutput? OpenChildOutput(ParseResult parsed, ToolOptions tools, bool separated)
    {
        OptionResult? discard = parsed.GetResult(tools.DiscardChildOutput);
        OptionResult? directory = parsed.GetResult(tools.ChildOutputDir);
        // 布尔选项缺席时 SCL 仍会生成隐式结果，不能把它当作请求丢弃输出。
        bool discardSpecified = discard is { Implicit: false };
        bool directorySpecified = directory is { Implicit: false };
        if (!discardSpecified && !directorySpecified) return null;
        if (!separated || (discardSpecified && directorySpecified)
            || discard is { IdentifierTokenCount: > 1 } || directory is { IdentifierTokenCount: > 1 })
            throw TimexException.UsageError("请只选一次 --discard-child-output 或 --child-output-dir，并使用 -- 分隔命令。");
        if (discardSpecified) return ChildOutput.Discard();
        string? path = parsed.GetValue(tools.ChildOutputDir);
        if (string.IsNullOrEmpty(path)) throw TimexException.UsageError("请指定已有的子进程输出目录。");
        return ChildOutput.Create(path);
    }

    /// <summary>统一错误出口：JSON 轨输出 ok=false 的 envelope，人类轨写 stderr（conventions §3.2）。</summary>
    internal static int Fail(RunContext ctx, string code, string message, int exitCode)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.FailEnvelope(code, message));
        }
        else
        {
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {message}");
            Console.Error.WriteLine(code switch
            {
                "command_not_found" or "command_failed" => "请确认命令是可直接执行的程序；shell 内建需通过其 shell 运行。",
                "invalid_duration" => "请使用至少 0.0001ms 的正时长，例如 500ms、5s 或 1m30s。",
                "invalid_max_runs" => "--max-runs 请使用 1..100000 的整数，并同时提供 --min-time。",
                "child_output_error" => "请确认目录可写、文件名未占用，且后台进程没有继续使用输出管道。",
                "cancelled" => "已取消计时，未生成完整计时结果。",
                "timeout" => "已达到单轮时限；可调整 --timeout 后重新测量。",
                _ => "用 timex --help 检查用法；runner 选项放前，并用 -- 隔离被测命令及参数。",
            });
        }
        return exitCode;
    }

    /// <summary>详细模式：执行前把计时配置写 stderr（-q 时抑制，conventions §3.1）。</summary>
    internal static void ConfigNote(
        RunContext ctx, int runs, int warmup, string? timeoutText, bool collectResources, bool excludeFailures = false,
        SamplingBinding.Selection? sampling = null)
    {
        if (ctx.Verbose == 0 || ctx.Quiet)
        {
            return;
        }
        string timeoutNote = timeoutText is null ? "无超时" : $"单轮超时 {timeoutText}";
        string plan = sampling is null
            ? $"计时 {runs} 轮"
            : $"自动采样 目标 {sampling.Value.MinTimeText}，最多 {sampling.Value.Budget.MaxRuns} 轮";
        Console.Error.WriteLine(
            $"{JsonOut.ToolName}: {plan}，预热 {warmup} 轮，{timeoutNote}，资源采集 {(collectResources ? "开" : "关")}，排除失败轮 {(excludeFailures ? "开" : "关")}");
        // 平台不支持资源采集：已请求时显式提示，避免用户误以为字段丢失（Windows/Linux/macOS 均支持，名单见 ResourceSnapshot.PlatformSupported）
        if (collectResources && !ResourceSnapshot.PlatformSupported)
        {
            Console.Error.WriteLine($"{JsonOut.ToolName}: 当前平台不支持资源采集，字段为 null");
        }
    }

    /// <summary>
    /// -vv 每轮资源诊断：仅 Verbose≥2、非 -q、且该轮成功采到资源（即已开 --resources 且平台支持，Resources 非 null）
    /// 时打印；未开 --resources 或平台不支持/采集降级时 Resources 为 null，自然不打印。
    /// 字段集按平台分派（与人类轨 Resources 段同源）：Windows 报峰值内存，Linux/macOS 报最大常驻集，均以 MiB、1 位小数呈现。
    /// </summary>
    internal static void ResourceRunNote(RunContext ctx, RunTiming timing)
    {
        if (ctx.Verbose < 2 || ctx.Quiet || timing.Resources is null)
        {
            return;
        }
        ResourceSnapshot resources = timing.Resources;
        if (resources.IsUnix)
        {
            string rssNote = resources.MaxRssBytes is long rss
                ? $" / 最大常驻 {rss / (1024.0 * 1024.0):F1} MiB"
                : " / 最大常驻 未知（未创新高）";
            Console.Error.WriteLine(
                $"{JsonOut.ToolName}: 第 {timing.Run} 轮：CPU 用户态 {resources.UserCpuMs:F1} ms / " +
                $"内核态 {resources.PrivilegedCpuMs:F1} ms{rssNote}");
            return;
        }
        // Windows（存活期轮询）：文案与 v0.2 逐字节一致
        double peakMib = resources.PeakWorkingSetBytes / (1024.0 * 1024.0);
        Console.Error.WriteLine(
            $"{JsonOut.ToolName}: 第 {timing.Run} 轮：CPU 用户态 {resources.UserCpuMs:F1} ms / " +
            $"内核态 {resources.PrivilegedCpuMs:F1} ms / 峰值内存 {peakMib:F1} MiB");
    }

    /// <summary>
    /// 被计时命令非 0 退出：人类轨默认写 stderr 摘要（不必 -v；-q 与 --json 抑制）。
    /// -v 时再逐轮标注。timex 自身仍以 0 退出。
    /// </summary>
    internal static void FailedRunNote(RunContext ctx, TimexResult result)
    {
        if (ctx.Quiet || ctx.Json)
        {
            return;
        }
        int nonzero = result.Statistics.NonzeroRuns;
        if (nonzero == 0)
        {
            return;
        }
        Console.Error.WriteLine(
            $"{JsonOut.ToolName}: {nonzero} 轮以非 0 退出（计时本身仍成功；默认计入统计，可用 --exclude-failures 排除）");
        if (ctx.Verbose == 0)
        {
            return;
        }
        foreach (RunTiming timing in result.Timings.Where(t => t.ExitCode != 0))
        {
            Console.Error.WriteLine($"{JsonOut.ToolName}: 第 {timing.Run} 轮以退出码 {timing.ExitCode} 结束（计时本身仍成功）");
        }
    }
}
