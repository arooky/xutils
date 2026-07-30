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

    /// <summary>--env 快照文件不存在 → 退出码 4（资源不存在，设计文档 §2.3 / §3）。</summary>
    public static WhichxException EnvFileNotFound(string file)
        => new("env_file_not_found", $"env snapshot file not found: '{file}'", ExitCodes.NotFound);

    /// <summary>--env 快照格式非法（非 JSON 或缺 path 字段）→ 退出码 3（设计文档 §2.3）。</summary>
    public static WhichxException InvalidEnvFile(string message)
        => new("invalid_env_file", message, ExitCodes.InvalidInput);
}

/// <summary>全局契约退出码（docs/conventions.md §2）。</summary>
public static class ExitCodes
{
    public const int Ok = 0;
    public const int ResultNo = 1;
    public const int Usage = 2;
    public const int InvalidInput = 3;
    public const int NotFound = 4;
    public const int PermissionDenied = 5;
    public const int Timeout = 124;
}
