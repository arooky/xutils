namespace Envx;

/// <summary>envx 语义错误：携带机器错误码与退出码。</summary>
internal sealed class EnvxException(string code, string message, int exitCode) : Exception(message)
{
    /// <summary>机器可读错误码（设计文档 §4.3）。</summary>
    public string Code { get; } = code;

    /// <summary>对应的进程退出码（conventions §2）。</summary>
    public int ExitCode { get; } = exitCode;

    public static EnvxException Usage(string message)
        => new("usage", message, ExitCodes.Usage);

    public static EnvxException InvalidName(string message)
        => new("invalid_name", message, ExitCodes.InvalidInput);

    public static EnvxException InvalidInput(string message)
        => new("invalid_input", message, ExitCodes.InvalidInput);

    public static EnvxException InvalidTarget(string message)
        => new("invalid_target", message, ExitCodes.InvalidInput);

    public static EnvxException UnsupportedTarget(string message)
        => new("unsupported_target", message, ExitCodes.InvalidInput);

    public static EnvxException InvalidPath(string message)
        => new("invalid_path", message, ExitCodes.InvalidInput);

    public static EnvxException InvalidLine(int line, string message)
        => new("invalid_line", $"line {line}: {message}", ExitCodes.InvalidInput);

    public static EnvxException InvalidEncoding(string message)
        => new("invalid_encoding", message, ExitCodes.InvalidInput);

    public static EnvxException NotFound(string message)
        => new("not_found", message, ExitCodes.NotFound);

    public static EnvxException PermissionDenied(string message)
        => new("permission_denied", message, ExitCodes.PermissionDenied);

    /// <summary>读取 stdin 失败。退出码 1，与「变量未设置」同码，但 result 为 null。</summary>
    public static EnvxException IoError(string message)
        => new("io_error", message, ExitCodes.ResultNo);
}
