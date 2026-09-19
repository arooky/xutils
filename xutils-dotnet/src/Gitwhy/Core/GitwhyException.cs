namespace Gitwhy;

/// <summary>gitwhy 语义错误：携带机器错误码与退出码。</summary>
internal sealed class GitwhyException(string code, string message, int exitCode) : Exception(message)
{
    /// <summary>机器可读错误码（设计文档 §4.3）。</summary>
    public string Code { get; } = code;

    /// <summary>对应的进程退出码（conventions §2）。</summary>
    public int ExitCode { get; } = exitCode;

    public static GitwhyException Usage(string message)
        => new("usage", message, ExitCodes.Usage);

    public static GitwhyException InvalidPath(string path)
        => new("invalid_path", $"invalid path '{path}'", ExitCodes.InvalidInput);

    public static GitwhyException InvalidLine(string value)
        => new("invalid_line", $"invalid line '{value}'", ExitCodes.InvalidInput);

    public static GitwhyException InvalidHistory(string value)
        => new("invalid_history", $"invalid history count '{value}'", ExitCodes.InvalidInput);

    public static GitwhyException NotARepo(string path)
        => new("not_a_repo", $"not a git work tree: '{path}'", ExitCodes.NotFound);

    public static GitwhyException NoHistory(string path)
        => new("no_history", $"no commit history for path '{path}'", ExitCodes.NotFound);

    public static GitwhyException GitNotFound()
        => new("git_not_found", "git executable not found on PATH", ExitCodes.NotFound);

    public static GitwhyException GitFailed(string detail)
        => new("git_failed", string.IsNullOrWhiteSpace(detail) ? "git command failed" : $"git command failed: {detail.Trim()}", ExitCodes.ResultNo);

    public static GitwhyException PermissionDenied(string path)
        => new("permission_denied", $"permission denied: '{path}'", ExitCodes.PermissionDenied);

    public static GitwhyException Timeout()
        => new("timeout", "git command timed out after 30s", ExitCodes.Timeout);
}
