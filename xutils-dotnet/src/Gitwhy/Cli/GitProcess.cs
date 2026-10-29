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
    internal const int TimeoutMs = 30_000;

    /// <summary><c>--lines</c> 的 stdout 与 stderr 合计上限（64MiB）。</summary>
    internal const long MaxCombinedOutputBytes = 64L * 1024 * 1024;

    /// <summary>实际生效的合计上限。测试可暂时调低，生产默认等于 <see cref="MaxCombinedOutputBytes"/>。</summary>
    internal static long CombinedOutputLimit = MaxCombinedOutputBytes;

    /// <summary>仅测试使用：在 spawn 前调整子进程环境，避免继承用户的 Git 配置。生产路径保持 null。</summary>
    internal static Action<ProcessStartInfo>? TestEnvironmentHook;

    internal static GitIdentity Identify(string startPath)
    {
        string topLevel = RunRequired(startPath, ["rev-parse", "--show-toplevel"]).Trim();
        if (string.IsNullOrEmpty(topLevel))
        {
            throw GitwhyException.NotARepo(startPath);
        }

        GitRun head = RunRaw(topLevel, ["rev-parse", "--verify", "--quiet", "HEAD"]);
        bool hasHead = head.Exit == 0 && !string.IsNullOrWhiteSpace(head.Stdout);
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
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
        };
        if (!limitOutput)
        {
            psi.StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            psi.StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(repoPath);
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("core.quotepath=false");
        // 命令行 -c 盖过仓库或用户的 i18n.logOutputEncoding，且必须在子命令之前。
        // quotepath 仍在前；log / blame 参数顺序不改。只作用于本次进程，不写配置。
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("i18n.logOutputEncoding=utf-8");
        foreach (string arg in gitArgs)
        {
            psi.ArgumentList.Add(arg);
        }
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        TestEnvironmentHook?.Invoke(psi);

        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Win32Exception e) when (e.NativeErrorCode is 2 or 3)
        {
            throw GitwhyException.GitNotFound();
        }
        catch (FileNotFoundException)
        {
            throw GitwhyException.GitNotFound();
        }
        catch (Win32Exception e) when (e.NativeErrorCode is 5)
        {
            throw GitwhyException.PermissionDenied(repoPath);
        }

        OutputBudget? budget = null;
        Task<string>? stdoutText = null;
        Task<string>? stderrText = null;
        Task<byte[]?>? stdoutBytes = null;
        Task<byte[]?>? stderrBytes = null;
        if (limitOutput)
        {
            budget = new OutputBudget(CombinedOutputLimit);
            stdoutBytes = ReadCappedAsync(process.StandardOutput.BaseStream, budget, process);
            stderrBytes = ReadCappedAsync(process.StandardError.BaseStream, budget, process);
        }
        else
        {
            stdoutText = process.StandardOutput.ReadToEndAsync();
            stderrText = process.StandardError.ReadToEndAsync();
        }

        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // 忽略：部分 git 在关闭 stdin 时已退出
        }

        if (!process.WaitForExit(TimeoutMs))
        {
            TryKill(process);
            _ = process.WaitForExit(1000);
            if (budget is { Exceeded: true })
            {
                throw GitwhyException.OutputLimit();
            }

            throw GitwhyException.Timeout();
        }

        if (budget is { Exceeded: true })
        {
            throw GitwhyException.OutputLimit();
        }

        if (limitOutput)
        {
            byte[]? stdoutRaw = stdoutBytes!.GetAwaiter().GetResult();
            byte[]? stderrRaw = stderrBytes!.GetAwaiter().GetResult();
            if (budget!.Exceeded || stdoutRaw is null || stderrRaw is null)
            {
                throw GitwhyException.OutputLimit();
            }

            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            return new GitRun(process.ExitCode, utf8.GetString(stdoutRaw), utf8.GetString(stderrRaw));
        }

        string stdout = stdoutText!.GetAwaiter().GetResult();
        string stderr = stderrText!.GetAwaiter().GetResult();
        return new GitRun(process.ExitCode, stdout, stderr);
    }

    private static async Task<byte[]?> ReadCappedAsync(Stream stream, OutputBudget budget, Process process)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        try
        {
            while (true)
            {
                int read = await stream.ReadAsync(chunk).ConfigureAwait(false);
                if (read == 0)
                {
                    return budget.Exceeded ? null : buffer.ToArray();
                }

                if (!budget.TryAdd(read))
                {
                    TryKill(process);
                    return null;
                }

                buffer.Write(chunk, 0, read);
            }
        }
        catch (IOException) when (budget.Exceeded)
        {
            return null;
        }
        catch (ObjectDisposedException) when (budget.Exceeded)
        {
            return null;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
        }
    }

    /// <summary>stdout 与 stderr 共用的字节预算。超限后不再保留已读内容作为结果。</summary>
    private sealed class OutputBudget(long limit)
    {
        private long _used;
        private int _exceeded;

        internal bool Exceeded => Volatile.Read(ref _exceeded) != 0;

        internal bool TryAdd(int count)
        {
            long now = Interlocked.Add(ref _used, count);
            if (now > limit)
            {
                Interlocked.Exchange(ref _exceeded, 1);
                return false;
            }

            return true;
        }
    }

    private readonly record struct GitRun(int Exit, string Stdout, string Stderr);
}
