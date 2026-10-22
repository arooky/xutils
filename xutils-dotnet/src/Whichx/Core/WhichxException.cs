namespace Whichx;

/// <summary>whichx 语义错误：携带机器错误码与退出码。</summary>
public sealed class WhichxException(string code, string message, int exitCode) : Exception(message)
{
    /// <summary>机器可读错误码（设计文档 §4.3）。</summary>
    public string Code { get; } = code;

    /// <summary>对应的进程退出码（conventions §2）。</summary>
    public int ExitCode { get; } = exitCode;

    /// <summary>命令未命中 → 退出码 1（与传统 which 语义一致，设计文档 §2.2）。</summary>
    public static WhichxException NotFound(string name)
        => new("not_found", $"command '{name}' not found in PATH", ExitCodes.ResultNo);

    /// <summary>命令名非法（含路径分隔符/盘符/非法字符或为空串）→ 退出码 3（设计文档 §2.2）。</summary>
    public static WhichxException InvalidCommandName(string message)
        => new("invalid_command_name", message, ExitCodes.InvalidInput);

    /// <summary>--env 快照不存在、是目录、空路径或平台非法路径 → 退出码 4（设计文档 §2.3 / §3）。</summary>
    public static WhichxException EnvFileNotFound(string file)
        => new("env_file_not_found", $"env snapshot file not found: '{file}'", ExitCodes.NotFound);

    /// <summary>--env 快照格式或编码非法（非 JSON、缺 path、畸形/截断字节）→ 退出码 3（设计文档 §2.3）。</summary>
    public static WhichxException InvalidEnvFile(string message)
        => new("invalid_env_file", message, ExitCodes.InvalidInput);
}
