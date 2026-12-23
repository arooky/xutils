namespace Jsoncheck;

/// <summary>jsoncheck 语义错误：携带机器错误码与退出码。</summary>
internal sealed class JsoncheckException(string code, string message, int exitCode) : Exception(message)
{
    /// <summary>机器可读错误码（设计文档 §4.3）。</summary>
    public string Code { get; } = code;

    /// <summary>对应的进程退出码（conventions §2）。</summary>
    public int ExitCode { get; } = exitCode;

    public static JsoncheckException Usage(string message)
        => new("usage", message, ExitCodes.Usage);

    public static JsoncheckException InvalidPath(string message)
        => new("invalid_path", message, ExitCodes.InvalidInput);

    public static JsoncheckException InvalidPointer(string message)
        => new("invalid_pointer", message, ExitCodes.InvalidInput);

    public static JsoncheckException InvalidEncoding(string source)
        => new("invalid_encoding", $"invalid UTF-8 encoding: '{source}'", ExitCodes.InvalidInput);

    public static JsoncheckException InputTooLarge()
        => new("input_too_large", $"当前操作需要连续缓冲，不能超过 {Array.MaxLength} 字节。请拆分输入或只校验语法。", ExitCodes.InvalidInput);

    public static JsoncheckException NotAFile(string path)
        => new("not_a_file", $"not a regular file: '{path}'", ExitCodes.InvalidInput);

    public static JsoncheckException NotFound(string path)
        => new("not_found", $"path does not exist: '{path}'", ExitCodes.NotFound);

    public static JsoncheckException PermissionDenied(string path)
        => new("permission_denied", $"permission denied: '{path}'", ExitCodes.PermissionDenied);
}
