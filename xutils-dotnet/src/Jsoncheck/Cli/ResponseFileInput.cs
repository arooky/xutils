namespace Jsoncheck;

/// <summary>底层打开共享；保留本工具的用法异常类型及错误呈现。</summary>
internal static class ResponseFileInput
{
    internal static Stream Open(string path) =>
        XUtils.Cli.ResponseFileInput.Open(path, static message => JsoncheckException.Usage(message));
}
