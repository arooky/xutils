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
    internal static string Log(string repoPath, string pathspec, bool follow, int maxCount = 1)
    {
        var args = new List<string> { "log" };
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
    internal static string LogLineHistory(string repoPath, string pathspec, int line, int maxCount)
    {
        string lineToken = line.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string range = lineToken + "," + lineToken + ":" + pathspec;
        GitRun result = RunRaw(
            repoPath,
            [
                "log",
                "-L",
                range,
                "-" + maxCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--pretty=tformat:" + GitLogParser.PrettyFormat,
                "-s",
            ]);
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
    internal static string Blame(string repoPath, string pathspec, int line)
    {
        string range = line.ToString(System.Globalization.CultureInfo.InvariantCulture);
        GitRun result = RunRaw(repoPath, ["blame", "-L", range + "," + range, "--porcelain", "--", pathspec]);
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

    private static GitRun RunRaw(string repoPath, IReadOnlyList<string> gitArgs)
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
        // 命令行 -c 盖过仓库或用户的 i18n.logOutputEncoding，且必须在子命令之前。
        // quotepath 仍在前；log / blame 参数顺序不改。只作用于本次进程，不写配置。
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("i18n.logOutputEncoding=utf-8");
        foreach (string arg in gitArgs)
        {
            psi.ArgumentList.Add(arg);
        }
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";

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

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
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
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
            catch (Win32Exception)
            {
            }
            _ = process.WaitForExit(1000);
            throw GitwhyException.Timeout();
        }

        string stdout = stdoutTask.GetAwaiter().GetResult();
        string stderr = stderrTask.GetAwaiter().GetResult();
        return new GitRun(process.ExitCode, stdout, stderr);
    }

    private readonly record struct GitRun(int Exit, string Stdout, string Stderr);
}
