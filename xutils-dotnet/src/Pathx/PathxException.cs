namespace Pathx;

/// <summary>pathx 语义错误：携带机器错误码与退出码。</summary>
public sealed class PathxException(string code, string message, int exitCode) : Exception(message)
{
    /// <summary>机器可读错误码（设计文档 §4.3）。</summary>
    public string Code { get; } = code;

    /// <summary>对应的进程退出码（conventions §2）。</summary>
    public int ExitCode { get; } = exitCode;

    /// <summary>输入无效（路径为空、含非法字符等）→ 退出码 3。</summary>
    public static PathxException InvalidPath(string message) => new("invalid_path", message, ExitCodes.InvalidInput);

    /// <summary>跨盘符 / 不同 UNC 根之间不存在相对路径 → 退出码 1（设计文档 §2.2 relative）。</summary>
    public static PathxException NoRelativePath(string rootFrom, string rootTo)
        => new("no_relative_path", $"no relative path exists between roots '{rootFrom}' and '{rootTo}'", ExitCodes.ResultNo);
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
