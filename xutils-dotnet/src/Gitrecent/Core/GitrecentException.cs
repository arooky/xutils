namespace Gitrecent;

/// <summary>gitrecent 语义错误：携带机器错误码与退出码。</summary>
internal sealed class GitrecentException(string code, string message, int exitCode) : Exception(message)
{
    /// <summary>机器可读错误码（设计文档 §4.3）。</summary>
    public string Code { get; } = code;

    /// <summary>对应的进程退出码（conventions §2）。</summary>
    public int ExitCode { get; } = exitCode;

    // 错误已指向可行的下一步，不要再建议用户检查无关的仓库或 PATH。
    public bool HasGuidance { get; init; }

    public static GitrecentException Usage(string message)
        => new("usage", message, ExitCodes.Usage);

    public static GitrecentException InvalidLimit(int limit)
        => new("invalid_limit", $"invalid --limit '{limit}' (expected 1-1000)", ExitCodes.InvalidInput);

    public static GitrecentException InvalidDays(int days)
        => new("invalid_days", $"invalid --days '{days}' (expected 1-36500)", ExitCodes.InvalidInput);

    public static GitrecentException InvalidSince()
        => new("invalid_since", "invalid --since (expected a non-empty git date string)", ExitCodes.InvalidInput);

    public static GitrecentException InvalidGroup(string group)
        => new("invalid_group", $"invalid --group '{group}' (expected directory)", ExitCodes.InvalidInput);

    public static GitrecentException InvalidExtensions()
        => new("invalid_extensions", "invalid --extensions (expected comma-separated extensions like cs,.md)", ExitCodes.InvalidInput);

    public static GitrecentException InvalidRangeSyntax()
        => new("invalid_range", "invalid --range (expected one A..B with two non-empty endpoints)", ExitCodes.InvalidInput);

    public static GitrecentException InvalidRangeEndpoint()
        => new("invalid_range", "invalid --range (endpoint did not resolve to a commit)", ExitCodes.InvalidInput);

    public static GitrecentException RangeTooLarge()
        => new("range_too_large", "range exceeds 100000 commits or 64MiB of git output", ExitCodes.InvalidInput);

    public static GitrecentException DaysAndSince()
        => new("usage", "--days and --since cannot be used together", ExitCodes.Usage);

    public static GitrecentException NotADirectory(string path, bool contentRepo)
        => new("not_a_directory", $"not a directory: '{path}' " + (contentRepo
            ? "--repo 需要仓库目录，文件名请放在 --staged-content 后。"
            : "第一个位置参数应是仓库目录。按文件筛选请把文件名放在 -- 后，例如 gitrecent -- README.md。"),
            ExitCodes.InvalidInput) { HasGuidance = true };

    public static GitrecentException InvalidPath(string path)
        => new("invalid_path", $"invalid repository path: '{path}'", ExitCodes.InvalidInput);

    public static GitrecentException NotFound(string path)
        => new("not_found", $"path does not exist: '{path}'", ExitCodes.NotFound);

    public static GitrecentException NotARepo(string path)
        => new("not_a_repo", $"not a git work tree: '{path}'", ExitCodes.NotFound);

    public static GitrecentException GitNotFound()
        => new("git_not_found", "git executable not found on PATH", ExitCodes.NotFound);

    public static GitrecentException GitFailed(string detail)
        => new("git_failed", string.IsNullOrWhiteSpace(detail) ? "git command failed" : $"git command failed: {detail.Trim()}", ExitCodes.ResultNo);

    public static GitrecentException PermissionDenied(string path)
        => new("permission_denied", $"permission denied: '{path}'", ExitCodes.PermissionDenied);

    public static GitrecentException Timeout()
        => new("timeout", "git command timed out after 30s", ExitCodes.Timeout);
}
