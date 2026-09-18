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

    public static EnvxException InvalidTarget(string message)
        => new("invalid_target", message, ExitCodes.InvalidInput);

    public static EnvxException UnsupportedTarget(string message)
        => new("unsupported_target", message, ExitCodes.InvalidInput);
}
