namespace Kvx;

/// <summary>kvx 语义错误：携带机器错误码与退出码。</summary>
internal sealed class KvxException(string code, string message, int exitCode) : Exception(message)
{
    /// <summary>机器可读错误码（设计文档 §4.3）。</summary>
    public string Code { get; } = code;

    /// <summary>对应的进程退出码（conventions §2）。</summary>
    public int ExitCode { get; } = exitCode;
    internal int? Line { get; private init; }

    public static KvxException Usage(string message)
        => new("usage", message, ExitCodes.Usage);

    public static KvxException InvalidPath(string message)
        => new("invalid_path", message, ExitCodes.InvalidInput);

    public static KvxException InvalidKey(string message)
        => new("invalid_key", message, ExitCodes.InvalidInput);

    public static KvxException InvalidSection(string message)
        => new("invalid_section", message, ExitCodes.InvalidInput);

    public static KvxException InvalidLine(int line, string reason)
        => new("invalid_line", $"invalid line {line}: {reason}", ExitCodes.InvalidInput) { Line = line };

    public static KvxException InvalidEncoding(string source)
        => new("invalid_encoding", $"invalid UTF-8 encoding: '{source}'", ExitCodes.InvalidInput);

    public static KvxException NotAFile(string path)
        => new("not_a_file", $"not a regular file: '{path}'", ExitCodes.InvalidInput);

    public static KvxException UnsupportedFormat(string path)
        => new("unsupported_format", $"--format auto cannot infer a dialect from file name: '{path}'", ExitCodes.InvalidInput);

    public static KvxException NotFound(string path)
        => new("not_found", $"path does not exist: '{path}'", ExitCodes.NotFound);

    public static KvxException PermissionDenied(string path)
        => new("permission_denied", $"permission denied: '{path}'", ExitCodes.PermissionDenied);

    public static KvxException MissingKey(string key)
        => new("missing_key", $"key is not set: '{key}'", ExitCodes.ResultNo);

    public static KvxException IoError() => new("io_error", "标准流读写失败", ExitCodes.ResultNo);

    public static KvxException NotIdentical()
        => new("not_identical", "key-value maps differ", ExitCodes.ResultNo);
}
