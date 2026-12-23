namespace Diffline;

/// <summary>diffline 语义错误：携带机器错误码与退出码。</summary>
internal sealed class DifflineException(string code, string message, int exitCode) : Exception(message)
{
    /// <summary>机器可读错误码（设计文档 §4.3）。</summary>
    public string Code { get; } = code;

    /// <summary>对应的进程退出码（conventions §2）。</summary>
    public int ExitCode { get; } = exitCode;

    public static DifflineException ResourceLimit(long required, long budget, string area = "comparison workspace")
        => new("resource_limit", $"{area} requires {required} bytes; budget is {budget} bytes; compare smaller sections", ExitCodes.ResultNo);

    public static DifflineException Cancelled()
        => new("cancelled", "comparison cancelled", ExitCodes.ResultNo);

    public static DifflineException IoFailure(string message)
        => new("io_error", message, ExitCodes.ResultNo);

    public static DifflineException Usage(string message)
        => new("usage", message, ExitCodes.Usage);

    public static DifflineException InvalidPath(string message)
        => new("invalid_path", message, ExitCodes.InvalidInput);

    public static DifflineException InvalidEncoding(string source)
        => new("invalid_encoding", $"invalid UTF-8 encoding: '{source}'", ExitCodes.InvalidInput);

    public static DifflineException NotAFile(string path)
        => new("not_a_file", $"not a regular file: '{path}'", ExitCodes.InvalidInput);

    public static DifflineException NotFound(string path)
        => new("not_found", $"path does not exist: '{path}'", ExitCodes.NotFound);

    public static DifflineException PermissionDenied(string path)
        => new("permission_denied", $"permission denied: '{path}'", ExitCodes.PermissionDenied);
}
