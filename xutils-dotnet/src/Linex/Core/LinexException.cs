namespace Linex;

/// <summary>linex 语义错误：携带机器错误码与退出码。</summary>
internal sealed class LinexException(string code, string message, int exitCode) : Exception(message)
{
    /// <summary>机器可读错误码（设计文档 §4.3）。</summary>
    public string Code { get; } = code;

    /// <summary>对应的进程退出码（conventions §2）。</summary>
    public int ExitCode { get; } = exitCode;

    public static LinexException Usage(string message)
        => new("usage", message, ExitCodes.Usage);

    public static LinexException InvalidPath(string message)
        => new("invalid_path", message, ExitCodes.InvalidInput);

    public static LinexException InvalidExtensions(string message)
        => new("invalid_extensions", message, ExitCodes.InvalidInput);

    public static LinexException InvalidLongerThan(int value)
        => new("invalid_longer_than", $"invalid --longer-than '{value}'", ExitCodes.InvalidInput);

    public static LinexException InvalidEncoding(string source)
        => new("invalid_encoding", $"invalid UTF-8 encoding: '{source}'", ExitCodes.InvalidInput);

    public static LinexException CountOverflow()
        => new("metrics_overflow", "单文件行数或行长超出 Int32 范围", ExitCodes.InvalidInput);

    public static LinexException MetricsOverflow()
        => new("metrics_overflow", "text metrics exceed Int64", ExitCodes.InvalidInput);

    public static LinexException NotAFile(string path)
        => new("not_a_file", $"not a regular file: '{path}'", ExitCodes.InvalidInput);

    public static LinexException NotFound(string path)
        => new("not_found", $"path does not exist: '{path}'", ExitCodes.NotFound);

    public static LinexException PermissionDenied(string path)
        => new("permission_denied", $"permission denied: '{path}'", ExitCodes.PermissionDenied);
}
