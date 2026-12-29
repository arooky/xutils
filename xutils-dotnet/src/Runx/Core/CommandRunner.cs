using System.ComponentModel;
using System.Diagnostics;

namespace Runx;

/// <summary>
/// 子进程执行骨架（I/O）：spawn、墙钟计时、捕获 stdout/stderr 原始字节、超时/取消时树杀。
/// 报告组装为数据，格式化见 <see cref="RunReport"/>。
/// </summary>
internal static class CommandRunner
{
    /// <summary>空格拼接命令行；含空白的 token 加双引号（纯函数）。</summary>
    internal static string FormatCommand(string fileName, ReadOnlySpan<string> args)
    {
        if (args.Length == 0)
        {
            return Quote(fileName);
        }

        var parts = new string[args.Length + 1];
        parts[0] = Quote(fileName);
        for (int i = 0; i < args.Length; i++)
        {
            parts[i + 1] = Quote(args[i]);
        }
        return string.Join(' ', parts);
    }

    internal static string FormatCommand(string[] argv)
        => argv.Length == 0 ? "" : FormatCommand(argv[0], argv.AsSpan(1));

    private static string Quote(string token)
        => token.Length == 0 || token.AsSpan().ContainsAny(' ', '\t') ? $"\"{token}\"" : token;

    /// <summary>
    /// 运行 argv[0] 及其参数。stdout/stderr 以原始字节写入 <paramref name="stdoutFile"/> / <paramref name="stderrFile"/>。
    /// <paramref name="tee"/> 为真时同时实时转发到 <see cref="Console.Error"/>（不加前缀，两路加锁）。
    /// <paramref name="snapshotEnv"/> 为真时把当前进程环境块（子进程将继承）挂到报告。
    /// <paramref name="tailBytes"/> 非空时，在 drain/flush 之后从捕获句柄读取每一路末尾至多 N 字节。
    /// 超时或取消时终止整个进程树；<c>exit_code</c> 为 null。
    /// 正常路径等待两路捕获排空；超时或取消时树杀并取消拷贝、关闭本次读端，避免后代持管道而无限等待。
    /// </summary>
    internal static async Task<RunReport> ExecuteAsync(
        string[] argv,
        string? outDir,
        string stdoutFile,
        string stderrFile,
        TimeSpan? timeout,
        CancellationToken ct,
        bool tee = false,
        bool snapshotEnv = false,
        int? tailBytes = null,
        OutputDirectory? outputDirectory = null,
        Func<string, Stream>? captureFactory = null,
        bool context = false)
    {
        try
        {
            return await ExecuteCoreAsync(argv, outDir, stdoutFile, stderrFile, timeout, ct,
                tee, snapshotEnv, tailBytes, outputDirectory, captureFactory, context);
        }
        catch (ArgumentOutOfRangeException e) when (e.ParamName == "value")
        {
            // .NET 将 Unix EFBIG（含进程文件限额）映射成 value 越界，而非 IOException。
            throw new IOException("捕获文件超出文件系统或进程大小限额", e);
        }
    }

    private static async Task<RunReport> ExecuteCoreAsync(
        string[] argv, string? outDir, string stdoutFile, string stderrFile,
        TimeSpan? timeout, CancellationToken ct, bool tee, bool snapshotEnv,
        int? tailBytes, OutputDirectory? outputDirectory, Func<string, Stream>? captureFactory, bool context)
    {
        string fileName = argv[0];
        string[] args = argv.Length > 1 ? argv[1..] : [];
        string command = FormatCommand(fileName, args);
        Dictionary<string, string>? env = snapshotEnv ? EnvironmentSnapshot.Capture() : null;

        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = startInfo };
        using CancellationTokenSource? timeoutSource = timeout is null
            ? null
            : CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutSource?.CancelAfter(timeout!.Value);
        CancellationToken effective = timeoutSource?.Token ?? ct;

        double? timeoutMs = timeout is TimeSpan t ? Math.Round(t.TotalMilliseconds, 3) : null;

        object? liveLock = tee ? new object() : null;
        await using Stream stdout = OpenCapture(stdoutFile, tee, liveLock, outputDirectory, captureFactory);
        await using Stream stderr = OpenCapture(stderrFile, tee, liveLock, outputDirectory, captureFactory);

        var details = context ? ExecutionDetails.Prepare(fileName) : null;
        outputDirectory?.CheckReportName();
        var stopwatch = Stopwatch.StartNew();
        if (outputDirectory is not null) outputDirectory.Stage = RecordingStage.Start;
        try
        {
            process.Start();
        }
        catch (Win32Exception e)
        {
            throw e.NativeErrorCode switch
            {
                2 or 3 => RunxException.CommandNotFound(fileName),
                5 => RunxException.PermissionDenied(fileName),
                _ => RunxException.CommandFailed(fileName, e.Message),
            };
        }
        catch (FileNotFoundException)
        {
            throw RunxException.CommandNotFound(fileName);
        }
        catch (UnauthorizedAccessException)
        {
            throw RunxException.PermissionDenied(fileName);
        }
        catch (PlatformNotSupportedException e)
        {
            throw RunxException.CommandFailed(fileName, e.Message);
        }

        if (outputDirectory is not null) outputDirectory.Stage = RecordingStage.Capture;
        using var copyCancellation = new CancellationTokenSource();
        Task copyOut = CopyCaptureAsync(process.StandardOutput.BaseStream, stdout, copyCancellation.Token);
        Task copyErr = CopyCaptureAsync(process.StandardError.BaseStream, stderr, copyCancellation.Token);

        try
        {
            details = details?.Observe(process);
            // 报告必须等待两路捕获；父先退出、后代仍持管道时也受用户timeout/cancel约束。
            Task exited = process.WaitForExitAsync(effective);
            var pending = new List<Task> { exited, copyOut, copyErr };
            while (pending.Count > 0)
            {
                Task completed = await Task.WhenAny(pending).WaitAsync(effective);
                await completed;
                pending.Remove(completed);
            }
        }
        catch (OperationCanceledException)
        {
            KillProcessTree(process);
            // 已退出父进程不能再可靠枚举其脱离后代；关闭本次读端，避免无期限等待持管道者。
            copyCancellation.Cancel();
            process.StandardOutput.Dispose();
            process.StandardError.Dispose();
            await DrainCopiesAsync(copyOut, copyErr);
            CompleteTee(stdout, stderr);
            stopwatch.Stop();
            await stdout.FlushAsync(CancellationToken.None);
            await stderr.FlushAsync(CancellationToken.None);
            bool cancelled = ct.IsCancellationRequested;
            return Finish(null, timedOut: !cancelled, cancelled);
        }
        catch
        {
            KillProcessTree(process);
            copyCancellation.Cancel();
            process.StandardOutput.Dispose(); process.StandardError.Dispose();
            await DrainCopiesAsync(copyOut, copyErr);
            throw;
        }

        CompleteTee(stdout, stderr);
        stopwatch.Stop();
        await stdout.FlushAsync(CancellationToken.None);
        await stderr.FlushAsync(CancellationToken.None);
        return Finish(process.ExitCode, timedOut: false, cancelled: false);

        RunReport Finish(int? exitCode, bool timedOut, bool cancelled)
        {
            if (outputDirectory is not null) outputDirectory.Stage = RecordingStage.Verify;
            TailSegment? stdoutTail = null;
            TailSegment? stderrTail = null;
            if (tailBytes is int limit)
            {
                long stdoutLength = stdout.Length;
                long stderrLength = stderr.Length;
                stdoutTail = TailSegment.From(ReadCaptureTail(stdout, limit), stdoutLength, limit);
                stderrTail = TailSegment.From(ReadCaptureTail(stderr, limit), stderrLength, limit);
            }

            return new RunReport(
                command,
                argv,
                exitCode,
                Math.Round(stopwatch.Elapsed.TotalMilliseconds, 3),
                stdout.Length,
                stderr.Length,
                outDir,
                timeoutMs,
                timedOut,
                cancelled,
                DryRun: false)
            {
                Digests = outputDirectory is null ? null : new CaptureDigests(
                    CaptureDigests.Compute(stdout), CaptureDigests.Compute(stderr)),
                Context = details,
                Env = env,
                TailBytes = tailBytes,
                StdoutTail = stdoutTail,
                StderrTail = stderrTail,
            };
        }
    }

    private static Stream OpenCapture(string path, bool tee, object? liveLock, OutputDirectory? directory,
        Func<string, Stream>? captureFactory)
    {
        // 无 --out 时使用随句柄关闭清理的临时捕获。测试也可在此注入写入/刷盘/关闭失败。
        if (captureFactory is not null)
        {
            Stream capture = captureFactory(path);
            return tee ? new TeeStream(capture, Console.Error, liveLock!) : capture;
        }
        using OutputDirectory? temporaryDirectory = directory is null
            ? OutputDirectory.Open(Path.GetDirectoryName(Path.GetFullPath(path))!) : null;
        FileStream file = (directory ?? temporaryDirectory!).CreateCapture(Path.GetFileName(path));
        return tee ? new TeeStream(file, Console.Error, liveLock!) : file;
    }

    private static Task CopyCaptureAsync(Stream source, Stream dest, CancellationToken cancellationToken)
        => dest is TeeStream
            ? source.CopyToAsync(dest, TeeStream.CopyBufferSize, cancellationToken)
            : source.CopyToAsync(dest, cancellationToken);

    private static void CompleteTee(Stream stdout, Stream stderr)
    {
        if (stdout is TeeStream teeOut)
        {
            teeOut.CompleteForward();
        }

        if (stderr is TeeStream teeErr)
        {
            teeErr.CompleteForward();
        }
    }

    internal static RunReport DryRun(
        string[] argv,
        string? outDir,
        TimeSpan? timeout,
        bool snapshotEnv = false,
        int? tailBytes = null,
        bool context = false)
    {
        double? timeoutMs = timeout is TimeSpan t ? Math.Round(t.TotalMilliseconds, 3) : null;
        return new RunReport(
            FormatCommand(argv),
            argv,
            ExitCode: null,
            DurationMs: null,
            StdoutBytes: 0,
            StderrBytes: 0,
            outDir,
            timeoutMs,
            TimedOut: false,
            Cancelled: false,
            DryRun: true)
        {
            Context = context ? ExecutionDetails.Prepare(argv[0]) : null,
            Env = snapshotEnv ? EnvironmentSnapshot.Capture() : null,
            TailBytes = tailBytes,
        };
    }

    /// <summary>解开 TeeStream 后读内层捕获句柄，避免按路径再打开文件。</summary>
    private static byte[] ReadCaptureTail(Stream stream, int limit)
        => stream is TeeStream tee ? tee.ReadTail(limit) : TailCapture.Read(stream, limit);

    private static async Task DrainCopiesAsync(Task copyOut, Task copyErr)
    {
        try
        {
            await Task.WhenAll(copyOut, copyErr);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // 本次主动关闭读端后的管道任务收尾；正常路径的IO失败不能吞掉
        }
    }

    /// <summary>超时/取消终止：连带子进程一并杀死。已退出或句柄失效属于竞态常态。</summary>
    private static void KillProcessTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }
        catch (InvalidOperationException)
        {
            // 进程已退出
        }
        catch (Win32Exception)
        {
            // 终止失败（权限或已消失）
        }
    }
}
