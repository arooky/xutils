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

    // Unix 文件名末尾的 CR 与 LF 也是数据；只去除一份 Git 终止符。
    internal static string TopLevelPath(string output, bool windows)
        => windows && output.EndsWith("\r\n", StringComparison.Ordinal) ? output[..^2]
            : output.EndsWith('\n') ? output[..^1] : output;

    internal static GitIdentity Identify(string repoPath, bool beforeCommit = false)
    {
        string topLevel = TopLevelPath(RunRequired(repoPath, ["rev-parse", "--show-toplevel"]), OperatingSystem.IsWindows());
        if (string.IsNullOrEmpty(topLevel))
        {
            throw GitrecentException.NotARepo(repoPath);
        }

        // 尚未提交时 symbolic-ref 仍能给出未诞生分支名；rev-parse --abbrev-ref HEAD 会失败。
        GitRun symbolic = RunRaw(repoPath, beforeCommit ? ["symbolic-ref", "HEAD"] : ["symbolic-ref", "--short", "HEAD"]);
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
            if (beforeCommit && (!IsFullOid(sha) || head.Stderr.Length != 0))
                throw GitrecentException.GitFailed("无法确认 HEAD 提交号");
        }
        else if (!IsCleanUnborn(repoPath, symbolic, head, beforeCommit))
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

    internal static FileItem[] NetFiles(string repoPath, LogQuery query, ResolvedRange range)
    {
        var parser = new NetPaths(query.Extensions);
        ReadDiff(repoPath, query, range, false, "--name-only", parser);
        return parser.Complete();
    }

    internal static void Changes(string repoPath, LogQuery query, ResolvedRange range, bool renames, NetChanges parser)
    {
        ReadDiff(repoPath, query, range, renames, "--name-status", parser);
    }

    internal static void WorkingChanges(GitIdentity repo, LogQuery query, string source, bool renames, NetChanges parser)
    {
        bool untracked = source == "untracked";
        string[] args;
        if (untracked)
        {
            args = ["ls-files", "--others", "--exclude-standard", "-z", "--", .. query.Paths];
        }
        else
        {
            // 未诞生分支让 Git 自行选空树，已有 HEAD 则固定刚核实的端点。
            string[] cached = source == "staged" ? ["--cached"] : [];
            string[] head = source == "staged" && repo.Head is not null ? [repo.Head] : [];
            args = ["diff", .. cached, "--name-status", "-z", "--no-ext-diff", "--no-textconv", "--no-color",
                renames ? "--find-renames=50%" : "--no-renames", .. head, "--", .. query.Paths];
        }
        GitRun run = RunRaw(repo.TopLevel, args, boundOutput: true, parser);
        // Git 遇到不可读目录、跳过改名检测等情况仍可能返回 0，不能把部分结果作为完整清单。
        if (run.Exit != 0 || run.Stderr.Length != 0) ThrowGitError(repo.TopLevel, run);
    }

    private static void ReadDiff(string repoPath, LogQuery query, ResolvedRange range, bool renames,
        string format, IGitStream parser)
    {
        string[] args = ["diff-tree", "--no-commit-id", renames ? "--find-renames=50%" : "--no-renames",
            "--no-ext-diff", "--no-textconv", "--no-color", "-r", format, "-z", range.FromSha, range.ToSha, "--", .. query.Paths];
        GitRun run = RunRaw(repoPath, args, boundOutput: true, parser);
        if (run.Exit != 0) ThrowGitError(repoPath, run);
    }

    internal static ParsedCommit[] Log(string repoPath, LogQuery query, ResolvedRange? range)
        => ReadLog(repoPath, query, range, filesOnly: false).Complete();

    internal static FileItem[] HistoryFiles(string repoPath, LogQuery query, ResolvedRange? range)
        => ReadLog(repoPath, query, range, filesOnly: true).CompleteFiles();

    private static GitLogParser.Incremental ReadLog(string repoPath, LogQuery query, ResolvedRange? range, bool filesOnly)
    {
        int fetch = range is null
            ? query.Limit ?? GitLogParser.DefaultLimit
            : query.Limit is int limit
                ? limit + 1
                : GitLogParser.MaxRangeCommits + 1;
        var args = new List<string>
        {
            "log",
            "--no-show-signature",
            "--no-ext-diff",
            "--no-textconv",
            "--no-color",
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
        var parser = new GitLogParser.Incremental(fetch, listQuery: filesOnly ? query : null);
        GitRun run = RunRaw(repoPath, args, boundOutput: range is not null, parser);
        if (run.Exit != 0) ThrowGitError(repoPath, run);
        return parser;
    }

    internal static ReadOnlyMemory<byte> StagedContent(string repoPath, string path)
    {
        GitRun root = RunRaw(repoPath, ["rev-parse", "--show-toplevel"], localOnly: true);
        if (root.Exit != 0 || root.Stderr.Length != 0) ThrowGitError(repoPath, root);
        string repo = TopLevelPath(root.Stdout, OperatingSystem.IsWindows());
        if (!Path.IsPathFullyQualified(repo)) throw GitrecentException.NotARepo(repoPath);

        GitRun index = RunRaw(repo, ["--literal-pathspecs", "ls-files", "--stage", "-z", "--debug", "--", path],
            boundOutput: true, localOnly: true);
        if (index.Exit != 0 || index.Stderr.Length != 0) ThrowGitError(repo, index);
        string oid = StagedEntry.ObjectId(index.Stdout, path);

        // 只提交完整对象号。批协议同时确认类型和长度，失败或有诊断时不写出部分内容。
        using var response = new MemoryStream();
        GitRun blob = RunRaw(repo, ["--no-replace-objects", "cat-file", "--batch"],
            localOnly: true, objectId: oid, binary: response);
        if (blob.Exit != 0 || blob.Stderr.Length != 0) ThrowGitError(repo, blob);
        return StagedEntry.Blob(response.GetBuffer().AsMemory(0, (int)response.Length), oid);
    }

    internal static bool IsFullOid(string value)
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
    private static bool IsCleanUnborn(string repoPath, GitRun symbolic, GitRun head, bool beforeCommit)
    {
        if (symbolic.Exit != 0 || string.IsNullOrWhiteSpace(symbolic.Stdout))
        {
            return false;
        }
        if (!IsUnbornMessage(head.Exit, head.Stdout, head.Stderr))
        {
            return false;
        }
        // 孤立分支也可首次暂存。只检查当前完整引用，损坏的引用会产生诊断。
        string[] filter = beforeCommit ? ["--count=1", "--", symbolic.Stdout.Trim()] : [];
        GitRun listed = RunRaw(repoPath, ["for-each-ref", "--format=%(objectname)", .. filter]);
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

    private static GitRun RunRaw(string repoPath, IReadOnlyList<string> gitArgs, bool boundOutput = false, IGitStream? parser = null,
        bool localOnly = false, string? objectId = null, MemoryStream? binary = null)
    {
        ThrowIfInterrupted();
        using Process process = StartGit(repoPath, gitArgs, localOnly);
        try
        {
            ThrowIfInterrupted();
            try
            {
                // 单行对象号小于管道容量，不读取调用者的 stdin。
                if (objectId is not null) process.StandardInput.Write(objectId + "\n");
                process.StandardInput.Close();
            }
            catch (IOException) { /* Git 可能已退出，以下读取原始退出码和诊断。 */ }
            int? cap = binary is not null ? MaxRangeOutputBytes + 102 : boundOutput ? MaxRangeOutputBytes : null;
            return ReadOutput(process, cap, parser, binary);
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

    private static Process StartGit(string repoPath, IReadOnlyList<string> gitArgs, bool localOnly)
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
        if (localOnly)
        {
            // 查询稀疏目录下的普通文件本来就需要 Git 展开索引。只关闭这条性能提示。
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("advice.sparseIndexExpanded=false");
            psi.StandardInputEncoding = Encoding.ASCII;
            psi.Environment["GIT_NO_REPLACE_OBJECTS"] = "1";
            foreach (string variable in new[] { "GIT_GLOB_PATHSPECS", "GIT_NOGLOB_PATHSPECS", "GIT_ICASE_PATHSPECS" })
                psi.Environment.Remove(variable);
        }
        if (localOnly || gitArgs[0] is "diff" or "ls-files")
        {
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("diff.autoRefreshIndex=false");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("core.fsmonitor=false");
            psi.Environment["GIT_NO_LAZY_FETCH"] = "1";
            psi.Environment["GIT_ALLOW_PROTOCOL"] = "";
        }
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

        return process;
    }

    /// <summary>进程退出和双管道读取共享原30秒预算；范围仍只限制原stdout+stderr合计上限。</summary>
    private static GitRun ReadOutput(Process process, int? cap, IGitStream? parser, MemoryStream? binary)
    {
        using var deadline = new CancellationTokenSource(TimeoutMs);
        long total = 0;
        int overflow = 0;
        Task? all = null;
        var stdout = new GitOutput(parser);
        var stderr = new GitOutput();
        void CheckLimit()
        {
            if (Volatile.Read(ref overflow) == 0) return;
            throw binary is null ? GitrecentException.RangeTooLarge()
                : new GitrecentException("range_too_large", "暂存内容查询超过 64 MiB。", ExitCodes.InvalidInput);
        }

        async Task Pump(Stream source, GitOutput target)
        {
            byte[] buffer = new byte[8192];
            while (true)
            {
                int count = await source.ReadAsync(buffer.AsMemory(), deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                if (cap is int maximum && Interlocked.Add(ref total, count) > maximum)
                {
                    Interlocked.Exchange(ref overflow, 1);
                    deadline.Cancel();
                    KillOurProcess(process);
                    return;
                }
                if (binary is not null && target == stdout) binary.Write(buffer, 0, count);
                else target.Append(buffer.AsSpan(0, count), flush: count == 0);
                if (count == 0) return;
            }
        }

        try
        {
            all = Task.WhenAll(Pump(process.StandardOutput.BaseStream, stdout),
                Pump(process.StandardError.BaseStream, stderr), process.WaitForExitAsync(deadline.Token));
            all.GetAwaiter().GetResult();
            ThrowIfInterrupted();
            CheckLimit();
            if (stdout.InvalidEncoding || stderr.InvalidEncoding)
                throw GitrecentException.GitFailed("git output is not valid UTF-8");
            if (process.ExitCode == 0)
            {
                if (stdout.ParseError is { } error) throw error;
                if (parser is null && stdout.Truncated)
                    throw GitrecentException.GitFailed("Git 元数据输出超过长度限制");
            }
            return new GitRun(process.ExitCode, parser is not null && process.ExitCode == 0 ? "" : stdout.Text, stderr.Text);
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException)
        {
            ThrowIfInterrupted();
            CheckLimit();
            if (deadline.IsCancellationRequested) throw GitrecentException.Timeout();
            throw GitrecentException.GitFailed("git output could not be read");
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
