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

    /// <summary>扩展名非法（非空且含 . / \）→ 退出码 3（设计文档 §2.10 change-extension）。</summary>
    public static PathxException InvalidExtension(string? extension)
        => new("invalid_extension",
            extension is null ? "invalid extension" : $"invalid extension: '{extension}'",
            ExitCodes.InvalidInput);

    /// <summary>跨盘符 / 不同 UNC 根之间不存在相对路径 → 退出码 1（设计文档 §2.2 relative）。</summary>
    public static PathxException NoRelativePath(string rootFrom, string rootTo)
        => new("no_relative_path", $"no relative path exists between roots '{rootFrom}' and '{rootTo}'", ExitCodes.ResultNo);

    /// <summary>多条路径无公共目录（跨根或相对路径无公共组件）→ 退出码 1（设计文档 §2.9 commonpath）。</summary>
    public static PathxException NoCommonPath()
        => new("no_common_path", "paths have no common directory", ExitCodes.ResultNo);

    /// <summary>不可转换的风格组合 → 退出码 3（设计文档 §2.3 convert 转换规则表）。</summary>
    public static PathxException UnsupportedConversion(string message)
        => new("unsupported_conversion", message, ExitCodes.InvalidInput);

    /// <summary>非 file: scheme → 退出码 3（设计文档 §2.3 uri）。</summary>
    public static PathxException NotFileUri(string message)
        => new("not_file_uri", message, ExitCodes.InvalidInput);

    /// <summary>非法 URI（百分号编码非法、含 NUL、含 query/fragment）→ 退出码 3（设计文档 §2.3 uri）。</summary>
    public static PathxException InvalidUri(string message)
        => new("invalid_uri", message, ExitCodes.InvalidInput);

    /// <summary>目标 shell 无法安全表达（如 cmd + 换行符）→ 退出码 3（设计文档 §2.3 quote）。</summary>
    public static PathxException Unquotable(string message)
        => new("unquotable", message, ExitCodes.InvalidInput);

    /// <summary>符号链接循环 → 退出码 3（设计文档 §2.3 resolve）。</summary>
    public static PathxException SymlinkLoop(string path)
        => new("symlink_loop", $"too many levels of symbolic links resolving '{path}'", ExitCodes.InvalidInput);

    /// <summary>路径（含中间组件、悬空链接目标）不存在 → 退出码 4（设计文档 §2.3 resolve / same --physical）。</summary>
    public static PathxException NotFound(string path)
        => new("not_found", $"path does not exist: '{path}'", ExitCodes.NotFound);

    /// <summary>非目录组件无法作为后续路径的父目录，与目录不存在共用错误码。</summary>
    public static PathxException NotDirectory(string path)
        => new("not_found", $"not a directory: '{path}'", ExitCodes.NotFound);

    /// <summary>无权访问 → 退出码 5（设计文档 §2.3 resolve / same --physical）。</summary>
    public static PathxException PermissionDenied(string path)
        => new("permission_denied", $"permission denied: '{path}'", ExitCodes.PermissionDenied);
}
