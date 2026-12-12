using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Gitwhy;

/// <summary>git 身份：工作树根；尚无提交时 HasHead 为 false。</summary>
internal sealed record GitIdentity(string TopLevel, bool HasHead);

/// <summary>
/// spawn 本机 git（I/O 层）。不经 shell；超时 30s。
/// 解析不在本类，见 <see cref="GitLogParser"/>。
/// </summary>
internal static class GitProcess
{
    internal static int TimeoutMs = 30_000;
    private static Process? activeProcess;
    private static readonly object startGate = new();
    private static int interrupted;
    internal static bool WasInterrupted => Volatile.Read(ref interrupted) != 0;
    internal static void ResetInterruptState() => Volatile.Write(ref interrupted, 0);
    internal static void ThrowIfInterrupted()
    {
        if (WasInterrupted) throw new OperationCanceledException();
    }

    /// <summary>Main独占生命周期中只清理当前启动的Git树；不取消默认信号、不按进程名扫描。</summary>
    internal static void InterruptActive()
    {
        Volatile.Write(ref interrupted, 1);
        Process? process;
        lock (startGate) process = Volatile.Read(ref activeProcess);
        if (process is not null) KillOurProcess(process);
    }



    /// <summary><c>--lines</c> 区间归属和 <c>--show-files</c> 关联查询的 stdout 与 stderr 合计上限（64MiB）。</summary>
    internal const long MaxCombinedOutputBytes = 64L * 1024 * 1024;

    /// <summary>实际生效的合计上限。测试可暂时调低，生产默认等于 <see cref="MaxCombinedOutputBytes"/>。</summary>
    internal static long CombinedOutputLimit = MaxCombinedOutputBytes;

    /// <summary>仅测试使用：在 spawn 前调整子进程环境，避免继承用户的 Git 配置。生产路径保持 null。</summary>
    internal static Action<ProcessStartInfo>? TestEnvironmentHook;

    // Unix 文件名末尾的 CR 与 LF 也是数据；只去除一份 Git 终止符。
    internal static string TopLevelPath(string output, bool windows)
        => windows && output.EndsWith("\r\n", StringComparison.Ordinal) ? output[..^2]
            : output.EndsWith('\n') ? output[..^1] : output;

    internal static GitIdentity Identify(string startPath)
    {
        string topLevel = TopLevelPath(RunRequired(startPath, ["rev-parse", "--show-toplevel"]), OperatingSystem.IsWindows());
        if (string.IsNullOrEmpty(topLevel))
        {
            throw GitwhyException.NotARepo(startPath);
        }

        GitRun head = RunRaw(topLevel, ["rev-parse", "--verify", "--quiet", "HEAD"]);
        bool hasHead = head.Exit == 0 && !string.IsNullOrWhiteSpace(head.Stdout);
        if (!hasHead)
        {
            GitRun refs = RunRaw(topLevel, ["for-each-ref", "--format=%(objectname)"]);
            if (refs.Exit != 0 || !string.IsNullOrWhiteSpace(refs.Stdout) || !string.IsNullOrWhiteSpace(refs.Stderr) || !string.IsNullOrWhiteSpace(head.Stderr))
                throw GitwhyException.GitFailed("仓库引用无效");
        }
        return new GitIdentity(topLevel, hasHead);
    }

    /// <summary>
    /// 查询路径最近 <paramref name="maxCount"/> 次变更。缺省 <c>git log -1</c>；
    /// <paramref name="follow"/> 为 true 时插入 <c>--follow</c>（I/O）。
    /// </summary>
    internal static string Log(string repoPath, string pathspec, bool follow, int maxCount = 1, string? revision = null)
    {
        var args = new List<string>();
        if (revision is not null)
        {
            args.Add("--literal-pathspecs");
        }

        args.Add("log");
        args.Add("--no-show-signature");
        args.Add("--no-ext-diff");
        args.Add("--no-textconv");
        args.Add("--no-color");
        if (revision is not null)
        {
            args.Add(revision);
        }

        if (follow)
        {
            args.Add("--follow");
        }

        args.Add("-" + maxCount.ToString(System.Globalization.CultureInfo.InvariantCulture));
        args.Add("--pretty=tformat:" + GitLogParser.PrettyFormat);
        args.Add("--numstat");
        args.Add("--");
        args.Add(pathspec);
        return RunRequired(repoPath, args);
    }

    /// <summary>
    /// 查询文件第 <paramref name="line"/> 行最近 <paramref name="maxCount"/> 次变更（I/O）。
    /// spawn <c>git log -L N,N:pathspec -n --pretty=tformat:… -s</c>。不可与 --follow 同用。
    /// </summary>
    internal static string LogLineHistory(string repoPath, string pathspec, int line, int maxCount, string? revision = null)
    {
        string lineToken = line.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string range = lineToken + "," + lineToken + ":" + pathspec;
        var args = new List<string>();
        if (revision is not null)
        {
            args.Add("--literal-pathspecs");
        }

        args.Add("log");
        args.Add("--no-show-signature");
        args.Add("--no-ext-diff");
        args.Add("--no-textconv");
        args.Add("--no-color");
        if (revision is not null)
        {
            args.Add(revision);
        }

        args.Add("-L");
        args.Add(range);
        args.Add("-" + maxCount.ToString(System.Globalization.CultureInfo.InvariantCulture));
        args.Add("--pretty=tformat:" + GitLogParser.PrettyFormat);
        args.Add("-s");
        GitRun result = RunRaw(repoPath, args);
        if (result.Exit == 0)
        {
            return result.Stdout;
        }

        string detail = string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr;
        if (IsInvalidLineRange(detail) || IsInvalidLineTrace(detail))
        {
            throw GitwhyException.InvalidLine(lineToken);
        }

        if (IsNoSuchPath(detail) || IsNoCommits(detail))
        {
            throw GitwhyException.NoHistory(pathspec);
        }

        if (IsBlameDirectory(detail))
        {
            throw GitwhyException.InvalidPath(pathspec);
        }

        ThrowGitError(repoPath, result);
        return "";
    }

    /// <summary>
    /// 查询文件第 <paramref name="line"/> 行的只读 blame（I/O）。
    /// spawn <c>git blame -L N,N --porcelain -- pathspec</c>。
    /// </summary>
    internal static string Blame(string repoPath, string pathspec, int line, string? revision = null)
    {
        string range = line.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var args = new List<string>();
        if (revision is not null)
        {
            args.Add("--literal-pathspecs");
        }

        args.Add("blame");
        args.Add("-L");
        args.Add(range + "," + range);
        args.Add("--porcelain");
        if (revision is not null)
        {
            args.Add(revision);
        }

        args.Add("--");
        args.Add(pathspec);
        GitRun result = RunRaw(repoPath, args);
        if (result.Exit == 0)
        {
            return result.Stdout;
        }

        string detail = string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr;
        if (IsInvalidLineRange(detail))
        {
            throw GitwhyException.InvalidLine(range);
        }

        if (IsNoSuchPath(detail) || IsNoCommits(detail))
        {
            throw GitwhyException.NoHistory(pathspec);
        }

        if (IsBlameDirectory(detail))
        {
            throw GitwhyException.InvalidPath(pathspec);
        }

        ThrowGitError(repoPath, result);
        return "";
    }

    /// <summary>把修订表达式固定成一个提交 OID。失败为非法修订，不把 git 的 stderr 带回结果。</summary>
    internal static string ResolveCommit(string repoPath, string revision)
    {
        GitRun result = RunRaw(repoPath, ["rev-parse", "--verify", "--end-of-options", revision + "^{commit}"]);
        if (result.Exit != 0)
        {
            throw GitwhyException.InvalidRevision(revision);
        }

        string oid = result.Stdout.Trim();
        if (oid.Contains('\n', StringComparison.Ordinal)
            || !GitBlameParser.IsOid(oid)
            || GitBlameParser.IsUncommitted(oid))
        {
            throw GitwhyException.InvalidRevision(revision);
        }

        return oid;
    }

    /// <summary>列出目标树里该字面路径的记录。空输出表示快照中没有这个路径。</summary>
    internal static string ListTree(string repoPath, string oid, string pathspec)
    {
        GitRun result = RunRaw(
            repoPath,
            ["--literal-pathspecs", "ls-tree", "-z", oid, "--", pathspec]);
        if (result.Exit == 0)
        {
            return result.Stdout;
        }

        ThrowGitError(repoPath, result);
        return "";
    }

    /// <summary>
    /// 一次 blame 取闭区间。<c>--line-porcelain</c> 让每一行都带完整元数据。
    /// 合计输出超过上限时抛出 <see cref="GitwhyException.OutputLimit"/>，不返回半截正文。
    /// </summary>
    internal static string BlameRange(string repoPath, string oid, int start, int end, string pathspec)
    {
        string startToken = start.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string endToken = end.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string range = startToken + "," + endToken;
        GitRun result = RunRaw(
            repoPath,
            [
                "--literal-pathspecs",
                "blame",
                "--line-porcelain",
                "-L",
                range,
                oid,
                "--",
                pathspec,
            ],
            limitOutput: true);
        if (result.Exit == 0)
        {
            return result.Stdout;
        }

        string detail = string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr;
        if (IsInvalidLineRange(detail))
        {
            throw GitwhyException.InvalidLines(startToken + ":" + endToken);
        }

        if (IsNoSuchPath(detail) || IsNoCommits(detail))
        {
            throw GitwhyException.NoHistory(pathspec);
        }

        if (IsBlameDirectory(detail))
        {
            throw GitwhyException.InvalidPath(pathspec);
        }

        ThrowGitError(repoPath, result);
        return "";
    }

    /// <summary>比较允许缺行。只接受 Git 明确报告文件行数小于起点，其他失败仍按原错误处理。</summary>
    internal static string? ComparisonBlame(string repoPath, string oid, int start, int end, string pathspec)
    {
        string range = FormattableString.Invariant($"{start},{end}");
        GitRun result = RunRaw(repoPath, ["--literal-pathspecs", "blame", "--no-textconv", "--line-porcelain",
            "-L", range, oid, "--", pathspec], limitOutput: true);
        if (result.Exit == 0) return result.Stdout;
        string message = result.Stderr.TrimEnd('\r', '\n');
        const string marker = " has only ";
        int at = message.LastIndexOf(marker, StringComparison.Ordinal);
        if (result.Exit == 128 && result.Stdout.Length == 0 && at > 0 && message.StartsWith("fatal: file ", StringComparison.Ordinal))
        {
            string suffix = message[(at + marker.Length)..];
            int space = suffix.IndexOf(' ');
            if (space > 0 && suffix[space..] is " line" or " lines"
                && int.TryParse(suffix.AsSpan(0, space), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out int length) && length < start)
                return null;
        }
        ThrowGitError(repoPath, result with { Stdout = "" });
        return null;
    }

    /// <summary>只用定位结果的完整提交号查一次，不把用户修订或路径转发给 diff-tree。</summary>
    internal static string[] ChangedFiles(string repo, string oid)
    {
        if (!GitBlameParser.IsOid(oid) || GitBlameParser.IsUncommitted(oid))
            throw GitwhyException.GitFailed("归属提交号无效");
        GitRun result = RunRaw(repo,
            ["diff-tree", "--root", "--diff-merges=first-parent", "--no-commit-id", "-r",
             "--no-renames", "--no-color", "--no-ext-diff", "--no-textconv", "--name-only", "-z", oid, "--"],
            limitOutput: true);
        if (result.Exit != 0) ThrowGitError(repo, result);
        return GitFileParser.Parse(result.Stdout);
    }

    private static string RunRequired(string repoPath, IReadOnlyList<string> gitArgs)
    {
        GitRun result = RunRaw(repoPath, gitArgs);
        if (result.Exit == 0)
        {
            return result.Stdout;
        }
        ThrowGitError(repoPath, result);
        return "";
    }

    private static void ThrowGitError(string repoPath, GitRun result)
    {
        string detail = string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr;
        if (IsNotAWorkTree(detail) || IsNoCommits(detail))
        {
            throw GitwhyException.NotARepo(repoPath);
        }
        if (IsPermission(detail))
        {
            throw GitwhyException.PermissionDenied(repoPath);
        }
        throw GitwhyException.GitFailed(detail);
    }

    private static bool IsNotAWorkTree(string detail)
    {
        return detail.Contains("not a git repository", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("must be run in a work tree", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNoCommits(string detail)
        => detail.Contains("does not have any commits", StringComparison.OrdinalIgnoreCase);

    private static bool IsPermission(string detail)
        => detail.Contains("Permission denied", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("Access is denied", StringComparison.OrdinalIgnoreCase);

    private static bool IsInvalidLineRange(string detail)
        => detail.Contains("has only", StringComparison.OrdinalIgnoreCase)
            && detail.Contains("line", StringComparison.OrdinalIgnoreCase);

    private static bool IsNoSuchPath(string detail)
        => detail.Contains("no such path", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("cannot stat", StringComparison.OrdinalIgnoreCase);

    private static bool IsBlameDirectory(string detail)
        => detail.Contains("is a directory", StringComparison.OrdinalIgnoreCase);

    private static bool IsInvalidLineTrace(string detail)
        => detail.Contains("-L", StringComparison.OrdinalIgnoreCase)
            && (detail.Contains("could not", StringComparison.OrdinalIgnoreCase)
                || detail.Contains("invalid", StringComparison.OrdinalIgnoreCase)
                || detail.Contains("has only", StringComparison.OrdinalIgnoreCase));

    private static GitRun RunRaw(string repoPath, IReadOnlyList<string> gitArgs, bool limitOutput = false)
    {
        ThrowIfInterrupted();
        using Process process = StartGit(repoPath, gitArgs);
        try
        {
            ThrowIfInterrupted();
            return ReadOutput(process, limitOutput ? CombinedOutputLimit : null);
        }
        finally
        {
            try
            {
                if (!process.HasExited) KillOurProcess(process);
            }
            finally { Interlocked.CompareExchange(ref activeProcess, null, process); }
        }
    }

    private static Process StartGit(string repoPath, IReadOnlyList<string> gitArgs)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
            StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
        };
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(repoPath);
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("core.quotepath=false");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("i18n.logOutputEncoding=utf-8");
        foreach (string arg in gitArgs)
        {
            psi.ArgumentList.Add(arg);
        }
        // 只改子进程环境，不写用户配置。
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        psi.Environment["GCM_INTERACTIVE"] = "Never";
        // 错误分类基于Git稳定的英文诊断；只约束子进程，不修改宿主locale或用户配置。
        psi.Environment["LC_ALL"] = "C";

        TestEnvironmentHook?.Invoke(psi);
        var process = new Process { StartInfo = psi };
        try
        {
            lock (startGate)
            {
                ThrowIfInterrupted();
                process.Start();
                Volatile.Write(ref activeProcess, process);
            }
        }
        catch (Win32Exception e) when (e.NativeErrorCode is 2 or 3)
        {
            process.Dispose();
            throw GitwhyException.GitNotFound();
        }
        catch (FileNotFoundException)
        {
            process.Dispose();
            throw GitwhyException.GitNotFound();
        }
        catch (Win32Exception e) when (e.NativeErrorCode is 5)
        {
            process.Dispose();
            throw GitwhyException.PermissionDenied(repoPath);
        }
        catch
        {
            process.Dispose();
            throw;
        }

        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // 忽略：部分 git 在关闭 stdin 时已退出
        }

        return process;
    }

    /// <summary>进程退出和双管道读取共享原30秒预算；范围仍只限制原stdout+stderr合计上限。</summary>
    private static GitRun ReadOutput(Process process, long? cap)
    {
        using var stdout = new MemoryStream();
        using var stderr = new MemoryStream();
        using var deadline = new CancellationTokenSource(TimeoutMs);
        long total = 0;
        int overflow = 0;
        Task? all = null;
        async Task Pump(Stream source, MemoryStream target)
        {
            byte[] buffer = new byte[8192];
            while (true)
            {
                int count = await source.ReadAsync(buffer.AsMemory(), deadline.Token).ConfigureAwait(false);
                if (count == 0) return;
                deadline.Token.ThrowIfCancellationRequested();
                if (cap is long maximum && Interlocked.Add(ref total, count) > maximum)
                {
                    Interlocked.Exchange(ref overflow, 1);
                    deadline.Cancel();
                    KillOurProcess(process);
                    return;
                }
                target.Write(buffer, 0, count);
            }
        }

        try
        {
            all = Task.WhenAll(Pump(process.StandardOutput.BaseStream, stdout),
                Pump(process.StandardError.BaseStream, stderr), process.WaitForExitAsync(deadline.Token));
            all.GetAwaiter().GetResult();
            ThrowIfInterrupted();
            if (Volatile.Read(ref overflow) != 0) throw GitwhyException.OutputLimit();
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return new GitRun(process.ExitCode,
                utf8.GetString(stdout.GetBuffer().AsSpan(0, checked((int)stdout.Length))),
                utf8.GetString(stderr.GetBuffer().AsSpan(0, checked((int)stderr.Length))));
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
        {
            ThrowIfInterrupted();
            if (Volatile.Read(ref overflow) != 0) throw GitwhyException.OutputLimit();
            if (deadline.IsCancellationRequested) throw GitwhyException.Timeout();
            throw GitwhyException.GitFailed("git output could not be read");
        }
        catch (DecoderFallbackException)
        {
            throw GitwhyException.GitFailed("git output is not valid UTF-8");
        }
        finally
        {
            deadline.Cancel();
            // 父Git即使已退出也关闭本次管道；不等待持有管道的外部进程自然EOF。
            process.StandardOutput.Dispose();
            process.StandardError.Dispose();
            if (all is not null && !all.IsCompleted)
            {
                try { _ = all.Wait(1000); }
                catch (AggregateException) { }
            }
        }
    }

    /// <summary>只结束本次启动的 git 及其子进程，不碰用户另开的 git。</summary>
    private static void KillOurProcess(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            _ = process.WaitForExit(1000);
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
        catch (AggregateException)
        {
        }
    }

    private readonly record struct GitRun(int Exit, string Stdout, string Stderr);
}
