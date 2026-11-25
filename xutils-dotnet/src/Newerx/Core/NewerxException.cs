namespace Newerx;

/// <summary>newerx 语义错误：携带机器错误码与退出码。</summary>
internal sealed class NewerxException(string code, string message, int exitCode) : Exception(message)
{
    /// <summary>机器可读错误码（设计文档 §4.3）。</summary>
    public string Code { get; } = code;

    /// <summary>对应的进程退出码（conventions §2）。</summary>
    public int ExitCode { get; } = exitCode;

    public static NewerxException Usage(string message)
        => new("usage", message, ExitCodes.Usage);

    public static NewerxException InvalidPath(string message)
        => new("invalid_path", message, ExitCodes.InvalidInput);

    public static NewerxException RecursiveRequiresDirectory(string path)
        => new("invalid_path", $"--recursive需要两个目录：'{path}'", ExitCodes.InvalidInput);

    public static NewerxException InvalidDuration(string input)
        => new("invalid_duration", $"时长无效：'{input}'；可用500ms、1s、1.5s或1m30s", ExitCodes.InvalidInput);

    public static NewerxException NotAFile(string path)
        => new("not_a_file", $"不接受链接或重解析点：'{path}'", ExitCodes.InvalidInput);

    public static NewerxException NotFound(string path)
        => new("not_found", $"路径不存在：'{path}'", ExitCodes.NotFound);

    public static NewerxException PermissionDenied(string path)
        => new("permission_denied", $"无权读取路径元数据或目录项：'{path}'", ExitCodes.PermissionDenied);
}
