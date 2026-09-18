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
    internal const int TimeoutMs = 30_000;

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

        GitRun head = RunRaw(repoPath, ["rev-parse", "--verify", "--quiet", "HEAD"]);
        string? sha = head.Exit == 0 && !string.IsNullOrWhiteSpace(head.Stdout)
            ? head.Stdout.Trim()
            : null;
        return new GitIdentity(topLevel, string.IsNullOrEmpty(branch) ? "HEAD" : branch, sha);
    }

    internal static string Log(string repoPath, LogQuery query)
    {
        var args = new List<string>
        {
            "log",
            "--pretty=format:" + GitLogParser.PrettyFormat,
            "--name-only",
            "-n",
            GitLogParser.FormatLimit(query.Limit),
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
        if (query.Paths.Length > 0)
        {
            args.Add("--");
            foreach (string path in query.Paths)
            {
                args.Add(path);
            }
        }
        return RunRequired(repoPath, args);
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

    private static bool IsPermission(string detail)
        => detail.Contains("Permission denied", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("Access is denied", StringComparison.OrdinalIgnoreCase);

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
            throw GitrecentException.GitNotFound();
        }
        catch (FileNotFoundException)
        {
            throw GitrecentException.GitNotFound();
        }
        catch (Win32Exception e) when (e.NativeErrorCode is 5)
        {
            throw GitrecentException.PermissionDenied(repoPath);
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
            throw GitrecentException.Timeout();
        }

        string stdout = stdoutTask.GetAwaiter().GetResult();
        string stderr = stderrTask.GetAwaiter().GetResult();
        return new GitRun(process.ExitCode, stdout, stderr);
    }

    private readonly record struct GitRun(int Exit, string Stdout, string Stderr);
}
