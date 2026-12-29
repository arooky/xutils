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

    public static GitwhyException InvalidLines(string value)
        => new("invalid_lines", $"invalid line range '{Truncate(value)}'", ExitCodes.InvalidInput);

    public static GitwhyException InvalidRevision(string value)
        => new("invalid_revision", $"invalid revision '{Truncate(value)}'", ExitCodes.InvalidInput);

    public static GitwhyException OutputLimit()
        => new("output_limit", "git output exceeded 64MiB", ExitCodes.InvalidInput);

    public static GitwhyException NotBlameable(string path)
        => new("invalid_path", $"path is not a blameable file '{path}'", ExitCodes.InvalidInput);

    public static GitwhyException NotInSnapshot(string path)
        => new("no_history", $"path not in revision snapshot '{path}'", ExitCodes.NotFound);

    public static GitwhyException NotARepo(string path)
        => new("not_a_repo", $"not a git work tree: '{path}'", ExitCodes.NotFound);

    public static GitwhyException NoHistory(string path)
        => new("no_history", $"no commit history for path '{path}'", ExitCodes.NotFound);

    public static GitwhyException UncommittedLine(int line)
        => new("no_history", $"工作树第 {line} 行尚未提交。加 --revision HEAD 查看已提交版本，行号可能不同。", ExitCodes.NotFound);

    public static GitwhyException GitNotFound()
        => new("git_not_found", "git executable not found on PATH", ExitCodes.NotFound);

    public static GitwhyException GitFailed(string detail)
    {
        string excerpt = SanitizeDetail(detail);
        return new(
            "git_failed",
            string.IsNullOrWhiteSpace(excerpt) ? "git command failed" : $"git command failed: {excerpt}",
            ExitCodes.ResultNo);
    }

    /// <summary>
    /// 错误摘录去掉以制表符开头的源码行，并截断，避免 blame 正文进入 stderr / JSON。
    /// </summary>
    internal static string SanitizeDetail(string detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            return "";
        }

        string text = detail.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var sb = new System.Text.StringBuilder();
        foreach (string line in text.Split('\n'))
        {
            if (line.Length > 0 && line[0] == '\t')
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            sb.Append(line);
            if (sb.Length >= 512)
            {
                break;
            }
        }

        if (sb.Length > 512)
        {
            sb.Length = 512;
        }

        return sb.ToString().Trim();
    }

    private static string Truncate(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= 200)
        {
            return value;
        }

        return value[..200];
    }

    public static GitwhyException PermissionDenied(string path)
        => new("permission_denied", $"permission denied: '{path}'", ExitCodes.PermissionDenied);

    public static GitwhyException Timeout()
        => new("timeout", "git command timed out after 30s", ExitCodes.Timeout);
}
