using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Gitrecent;

/// <summary>git 身份：工作树根、当前分支名、HEAD sha（尚无提交时 Head 为 null）。</summary>
internal sealed record GitIdentity(string TopLevel, string Branch, string? Head);

/// <summary>
/// spawn 本机 git（I/O 层）。不经 shell；超时 30s。
/// 解析与聚合不在本类，见 <see cref="GitLogParser"/>。
/// </summary>
internal static class GitProcess
{
    /// <summary>子进程超时毫秒。产品默认 30 秒；测试可临时改小后必须还原。</summary>
    internal static int TimeoutMs = 30_000;

    /// <summary>范围查询 stdout 与 stderr 合计字节上限。测试可临时改小后必须还原。</summary>
    internal const int DefaultMaxRangeOutputBytes = 64 * 1024 * 1024;

    internal static int MaxRangeOutputBytes = DefaultMaxRangeOutputBytes;

    internal static GitIdentity Identify(string repoPath)
    {
        string topLevel = RunRequired(repoPath, ["rev-parse", "--show-toplevel"]).Trim();
        if (string.IsNullOrEmpty(topLevel))
        {
            throw GitrecentException.NotARepo(repoPath);
        }

        // 尚未提交时 symbolic-ref 仍能给出未诞生分支名；rev-parse --abbrev-ref HEAD 会失败。
        GitRun symbolic = RunRaw(repoPath, ["symbolic-ref", "--short", "HEAD"]);
        string branch;
        if (symbolic.Exit == 0 && !string.IsNullOrWhiteSpace(symbolic.Stdout))
        {
            branch = symbolic.Stdout.Trim();
        }
        else
        {
            branch = RunRequired(repoPath, ["rev-parse", "--abbrev-ref", "HEAD"]).Trim();
        }

        // 不用 --quiet：空仓与坏对象的 stderr 不同，静默失败不能当成空仓。
        GitRun head = RunRaw(repoPath, ["rev-parse", "--verify", "HEAD"]);
        string? sha = null;
        if (head.Exit == 0 && !string.IsNullOrWhiteSpace(head.Stdout))
        {
            sha = head.Stdout.Trim();
        }
        else if (!IsCleanUnborn(repoPath, symbolic, head))
        {
            ThrowGitError(repoPath, head);
        }
        return new GitIdentity(topLevel, string.IsNullOrEmpty(branch) ? "HEAD" : branch, sha);
    }

    /// <summary>
    /// 把端点解析成提交 OID。<c>^{commit}</c> 会剥开附注标签。
    /// 语法正确但 git 不认为是提交时返回 invalid_range，不把原始修订传给 log。
    /// </summary>
    internal static string ResolveCommit(string repoPath, string endpoint)
    {
        GitRun result = RunRaw(
            repoPath,
            ["rev-parse", "--verify", "--end-of-options", endpoint + "^{commit}"],
            boundOutput: true);
        if (result.Exit == 0)
        {
            string sha = result.Stdout.Trim();
            if (IsFullOid(sha))
            {
                return sha;
            }
        }
        else
        {
            string detail = string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr;
            if (IsNotAWorkTree(detail))
            {
                throw GitrecentException.NotARepo(repoPath);
            }

            if (IsPermission(detail))
            {
                throw GitrecentException.PermissionDenied(repoPath);
            }
        }

        throw GitrecentException.InvalidRangeEndpoint();
    }

    internal static string Log(string repoPath, LogQuery query, ResolvedRange? range)
    {
        int fetch = range is null
            ? query.Limit ?? GitLogParser.DefaultLimit
            : query.Limit is int limit
                ? limit + 1
                : GitLogParser.MaxRangeCommits + 1;
        var args = new List<string>
        {
            "log",
            "--pretty=format:" + GitLogParser.PrettyFormat,
            "--name-only",
            "-n",
            GitLogParser.FormatLimit(fetch),
        };
        if (query.Days is int d)
        {
            args.Add($"--since={GitLogParser.FormatDays(d)} days ago");
        }
        else if (!string.IsNullOrEmpty(query.Since))
        {
            args.Add($"--since={query.Since}");
        }
        if (!string.IsNullOrEmpty(query.Author))
        {
            args.Add($"--author={query.Author}");
        }
        if (query.FirstParent)
        {
            args.Add("--first-parent");
        }
        if (range is not null)
        {
            args.Add(range.ToSha);
            args.Add("--not");
            args.Add(range.FromSha);
        }
        if (query.Paths.Length > 0)
        {
            args.Add("--");
            foreach (string path in query.Paths)
            {
                args.Add(path);
            }
        }
        return range is null ? RunRequired(repoPath, args) : RunBoundedRequired(repoPath, args);
    }

    private static bool IsFullOid(string value)
    {
        if (value.Length is not (40 or 64))
        {
            return false;
        }

        foreach (char c in value)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F')))
            {
                return false;
            }
        }

        return true;
    }

    private static string RunRequired(string repoPath, IReadOnlyList<string> gitArgs)
        => Finish(repoPath, RunRaw(repoPath, gitArgs, boundOutput: false));

    private static string RunBoundedRequired(string repoPath, IReadOnlyList<string> gitArgs)
        => Finish(repoPath, RunRaw(repoPath, gitArgs, boundOutput: true));

    private static string Finish(string repoPath, GitRun result)
    {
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
        if (IsNotAWorkTree(detail))
        {
            throw GitrecentException.NotARepo(repoPath);
        }
        if (IsPermission(detail))
        {
            throw GitrecentException.PermissionDenied(repoPath);
        }
        throw GitrecentException.GitFailed(detail);
    }

    private static bool IsNotAWorkTree(string detail)
    {
        return detail.Contains("not a git repository", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("must be run in a work tree", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// verify 失败后，再用只读 <c>for-each-ref</c> 区分未诞生分支和损坏引用。
    /// 未诞生分支没有任何 ref 对象，且该命令无诊断；出现警告或对象名就不是空仓。
    /// </summary>
    private static bool IsCleanUnborn(string repoPath, GitRun symbolic, GitRun head)
    {
        if (symbolic.Exit != 0 || string.IsNullOrWhiteSpace(symbolic.Stdout))
        {
            return false;
        }
        if (!IsUnbornMessage(head.Exit, head.Stdout, head.Stderr))
        {
            return false;
        }
        GitRun listed = RunRaw(repoPath, ["for-each-ref", "--format=%(objectname)"]);
        return listed.Exit == 0
            && string.IsNullOrWhiteSpace(listed.Stdout)
            && string.IsNullOrWhiteSpace(listed.Stderr);
    }

    /// <summary>
    /// verify 的 stderr 必须整段就是未诞生分支的那一行。
    /// 混有其它诊断（例如损坏引用警告）时不能当成空仓。
    /// </summary>
    internal static bool IsUnbornHead(int exitCode, string stdout, string stderr)
        => IsUnbornMessage(exitCode, stdout, stderr);

    private static bool IsUnbornMessage(int exitCode, string stdout, string stderr)
    {
        if (exitCode == 0 || !string.IsNullOrWhiteSpace(stdout))
        {
            return false;
        }
        string text = stderr.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        return text.Equals("fatal: Needed a single revision", StringComparison.Ordinal)
            || (text.StartsWith("fatal:", StringComparison.OrdinalIgnoreCase)
                && text.Contains("does not have any commits yet", StringComparison.OrdinalIgnoreCase)
                && text.IndexOf('\n') < 0);
    }

    private static bool IsPermission(string detail)
        => detail.Contains("Permission denied", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("Access is denied", StringComparison.OrdinalIgnoreCase);

    private static GitRun RunRaw(string repoPath, IReadOnlyList<string> gitArgs, bool boundOutput = false)
    {
        using Process process = StartGit(repoPath, gitArgs);
        try
        {
            return boundOutput ? ReadCapped(process, MaxRangeOutputBytes) : ReadAll(process);
        }
        finally
        {
            if (!process.HasExited)
            {
                KillOurProcess(process);
            }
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
            StandardOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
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

        var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Win32Exception e) when (e.NativeErrorCode is 2 or 3)
        {
            process.Dispose();
            throw GitrecentException.GitNotFound();
        }
        catch (FileNotFoundException)
        {
            process.Dispose();
            throw GitrecentException.GitNotFound();
        }
        catch (Win32Exception e) when (e.NativeErrorCode is 5)
        {
            process.Dispose();
            throw GitrecentException.PermissionDenied(repoPath);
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

    /// <summary>非范围查询仍整段读取。范围查询走 <see cref="ReadCapped"/>。</summary>
    private static GitRun ReadAll(Process process)
    {
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeoutMs))
        {
            KillOurProcess(process);
            throw GitrecentException.Timeout();
        }

        string stdout = stdoutTask.GetAwaiter().GetResult();
        string stderr = stderrTask.GetAwaiter().GetResult();
        return new GitRun(process.ExitCode, stdout, stderr);
    }

    /// <summary>
    /// 按块累计 stdout 与 stderr。超过上限立刻终止本次 git，不把已读内容当成完整摘要。
    /// </summary>
    private static GitRun ReadCapped(Process process, int cap)
    {
        Stream stdout = process.StandardOutput.BaseStream;
        Stream stderr = process.StandardError.BaseStream;
        var stdoutBytes = new MemoryStream();
        var stderrBytes = new MemoryStream();
        int total = 0;
        int overflow = 0;

        async Task Pump(Stream source, MemoryStream dest)
        {
            byte[] buffer = new byte[8192];
            try
            {
                while (true)
                {
                    int n = await source.ReadAsync(buffer).ConfigureAwait(false);
                    if (n == 0)
                    {
                        return;
                    }

                    if (Interlocked.Add(ref total, n) > cap)
                    {
                        Interlocked.Exchange(ref overflow, 1);
                        KillOurProcess(process);
                        return;
                    }

                    dest.Write(buffer, 0, n);
                }
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        Task stdoutTask = Pump(stdout, stdoutBytes);
        Task stderrTask = Pump(stderr, stderrBytes);
        if (!process.WaitForExit(TimeoutMs))
        {
            KillOurProcess(process);
            try
            {
                _ = Task.WhenAll(stdoutTask, stderrTask).Wait(1000);
            }
            catch (AggregateException)
            {
            }
            throw GitrecentException.Timeout();
        }

        bool finished;
        try
        {
            finished = Task.WhenAll(stdoutTask, stderrTask).Wait(5000);
        }
        catch (AggregateException)
        {
            if (Volatile.Read(ref overflow) == 1)
            {
                throw GitrecentException.RangeTooLarge();
            }
            throw;
        }

        if (Volatile.Read(ref overflow) == 1)
        {
            throw GitrecentException.RangeTooLarge();
        }

        if (!finished)
        {
            KillOurProcess(process);
            throw GitrecentException.GitFailed("git output was not fully read");
        }

        process.WaitForExit();
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        return new GitRun(
            process.ExitCode,
            utf8.GetString(stdoutBytes.ToArray()),
            utf8.GetString(stderrBytes.ToArray()));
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
    }

    private readonly record struct GitRun(int Exit, string Stdout, string Stderr);
}
