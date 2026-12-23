using System.CommandLine;
using System.CommandLine.Parsing;

namespace Runx;

/// <summary>
/// 命令运行骨架：校验 -- 分隔、准备 --out、spawn、双轨输出与异常映射（conventions §3）。
/// 装配由 Cli/Commands/RootCommand 负责。子进程是 I/O。
/// </summary>
internal static class CommandRuntime
{
    /// <summary>执行一次运行并写出人类轨或 envelope；返回进程退出码。</summary>
    internal static async Task<int> ExecuteAsync(
        ParseResult parseResult,
        GlobalOptions globals,
        ToolOptions tools,
        string[] explicitCommand,
        bool hadSeparator,
        CancellationToken ct)
    {
        RunContext ctx = RunContext.From(parseResult, globals);
        try
        {
            if (!hadSeparator)
            {
                throw RunxException.Usage("缺少 -- 分隔符；用法：runx [options] -- COMMAND [ARGS...]");
            }

            if (explicitCommand.Length == 0)
            {
                throw RunxException.Usage("缺少要执行的命令；用法：runx [options] -- COMMAND [ARGS...]");
            }

            // 尾段上限在创建捕获文件或 spawn 之前校验。缺值/重复为用法错误，非法值为输入无效。
            int? tailBytes = TailBytes.Read(parseResult, tools.TailBytes);
            string? timeoutText = parseResult.GetValue(tools.Timeout);
            TimeSpan? timeout = timeoutText is null ? null : DurationParser.Parse(timeoutText);
            string? outDir = parseResult.GetValue(tools.OutDir);
            bool tee = parseResult.GetValue(tools.Tee);
            if (timeout?.TotalMilliseconds >= uint.MaxValue)
                throw RunxException.InvalidDuration(timeoutText!);
            bool context = parseResult.GetValue(tools.Context);
            bool snapshotEnv = parseResult.GetValue(tools.Env);
            string? stdoutFile = null;
            string? stderrFile = null;
            bool persistOut = false;

            if (ctx.DryRun)
            {
                if (outDir is not null)
                {
                    ValidateOutPath(outDir);
                }

                return WriteCompleted(ctx, CommandRunner.DryRun(explicitCommand, outDir, timeout, snapshotEnv, tailBytes, context));
            }

            using OutputDirectory? outputDirectory = outDir is null ? null : PrepareOutDirectory(outDir);
            if (outDir is not null)
            {
                outputDirectory!.BeginPublication();
                persistOut = true;
                stdoutFile = Path.Combine(outputDirectory!.FullName, "stdout");
                stderrFile = Path.Combine(outputDirectory.FullName, "stderr");
            }
            else
            {
                stdoutFile = Path.GetTempFileName();
                stderrFile = Path.GetTempFileName();
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            ConsoleCancelEventHandler? handler = (_, e) =>
            {
                e.Cancel = true;
                linked.Cancel();
            };
            try
            {
                Console.CancelKeyPress += handler;
            }
            catch (IOException)
            {
                handler = null;
            }

            try
            {
                RunReport report = await CommandRunner.ExecuteAsync(
                    explicitCommand, outDir, stdoutFile, stderrFile, timeout, linked.Token, tee, snapshotEnv, tailBytes, outputDirectory, context: context);
                if (persistOut)
                {
                    // 捕获文件已在 CommandRunner 内刷盘并关闭。记录写失败改为 5 或 3，不再沿用本次运行的退出码。
                    RunRecordStore.Write(outputDirectory!, report, Classify(report));
                    outputDirectory!.CompletePublication();
                }

                return WriteCompleted(ctx, report);
            }
            finally
            {
                if (handler is not null)
                {
                    try
                    {
                        Console.CancelKeyPress -= handler;
                    }
                    catch (IOException)
                    {
                        // 测试重定向或无控制台
                    }
                }

                if (!persistOut)
                {
                    TryDelete(stdoutFile);
                    TryDelete(stderrFile);
                }
            }
        }
        catch (RunxException e)
        {
            return Fail(ctx, e);
        }
        catch (UnauthorizedAccessException e)
        {
            return Fail(ctx, RunxException.PermissionDenied(e.Message));
        }
        catch (IOException)
        {
            return Fail(ctx, new RunxException("output_io", "捕获或输出读写失败", ExitCodes.ResultNo));
        }
    }

    /// <summary>预演只做既有路径检查。实际写入由 OutputDirectory 逐段检查，不探测折叠后的另一条路径。</summary>
    internal static void ValidateOutPath(string outDir, bool dryRun = true)
    {
        if (string.IsNullOrWhiteSpace(outDir))
        {
            throw RunxException.InvalidOut(outDir);
        }

        string full;
        try
        {
            full = Path.GetFullPath(outDir);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw RunxException.InvalidOut(outDir);
        }

        if (dryRun && File.Exists(full) && !Directory.Exists(full))
        {
            throw RunxException.InvalidOut(outDir);
        }
    }

    /// <summary>创建 --out 目录（已存在则复用）。</summary>
    internal static OutputDirectory PrepareOutDirectory(string outDir)
    {
        ValidateOutPath(outDir, dryRun: false);
        try
        {
            return OutputDirectory.Open(outDir, create: true);
        }
        catch (UnauthorizedAccessException)
        {
            throw RunxException.PermissionDenied(outDir);
        }
        catch (IOException)
        {
            throw RunxException.PermissionDenied(outDir);
        }
    }

    private static int WriteCompleted(RunContext ctx, RunReport report)
    {
        RunxException? error = Classify(report);
        int exit = error?.ExitCode ?? ExitCodes.Ok;

        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.Envelope(report, error));
        }
        else if (ctx.Quiet)
        {
            // dry-run 没有子进程退出码：quiet 结果就是将要执行的命令行
            Console.Write(report.DryRun ? report.Command + "\n" : report.ToQuietText());
            if (error is not null)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {error.Message}");
            }
        }
        else
        {
            Console.Write(report.ToHumanBlock(ctx.Color, verbose: ctx.Verbose >= 1));
            if (error is not null)
            {
                Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {error.Message}");
            }
        }

        return exit;
    }

    /// <summary>与终端 --json 使用同一套成功 / 非 0 / 超时 / 取消判定，供 run.json 复用。</summary>
    private static RunxException? Classify(RunReport report)
    {
        if (report.DryRun)
        {
            return null;
        }

        if (report.TimedOut)
        {
            TimeSpan duration = report.TimeoutMs is double ms
                ? TimeSpan.FromMilliseconds(ms)
                : TimeSpan.Zero;
            return RunxException.Timeout(report.Argv.Length > 0 ? report.Argv[0] : report.Command, duration);
        }

        if (report.Cancelled)
        {
            return RunxException.Cancelled();
        }

        if (report.ExitCode is int child && child != 0)
        {
            return RunxException.Nonzero(child);
        }

        return null;
    }

    private static int Fail(RunContext ctx, RunxException e)
    {
        if (ctx.Json)
        {
            Console.WriteLine(JsonOut.FailEnvelope(e));
        }
        else
        {
            Console.Error.WriteLine($"{ConsoleMode.ErrorPrefix(ctx.ErrorColor)} {e.Message}");
        }

        return e.ExitCode;
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // 临时文件清理失败不改变退出码
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
