namespace Timex;

/// <summary>timex 语义错误：携带机器错误码与退出码（conventions §2 / §3.2）。</summary>
internal sealed class TimexException(string code, string message, int exitCode) : Exception(message)
{
    /// <summary>机器可读错误码（写入 JSON envelope 的 error.code）。</summary>
    internal string Code { get; } = code;

    /// <summary>对应的进程退出码（conventions §2）。</summary>
    internal int ExitCode { get; } = exitCode;

    /// <summary>被计时命令找不到或不可执行 → 退出码 1（命令未能启动，未产生任何计时结果）。</summary>
    internal static TimexException CommandNotFound(string cmd)
        => new("command_not_found", $"command '{cmd}' not found or not executable", ExitCodes.Failure);

    /// <summary>被计时命令启动失败（权限、非法可执行文件等）→ 退出码 1。</summary>
    internal static TimexException CommandFailed(string cmd, string reason)
        => new("command_failed", $"failed to start command '{cmd}': {reason}", ExitCodes.Failure);

    /// <summary>--timeout 时长格式非法 → 退出码 3（格式正确但内容无法处理）。</summary>
    internal static TimexException InvalidDuration(string input)
        => new("invalid_duration", $"invalid duration '{input}': expected forms like 500ms, 5s, 1.5s, 1m, 1m30s", ExitCodes.InvalidInput);

    /// <summary>用法错误（缺少命令、--runs / --warmup 取值非法）→ 退出码 2。</summary>
    internal static TimexException UsageError(string message)
        => new("usage_error", message, ExitCodes.Usage);

    /// <summary>单轮执行超时 → 退出码 124（对齐 GNU timeout，conventions §2）。</summary>
    internal static TimexException Timeout(string cmd, TimeSpan duration)
        => new("timeout", $"command '{cmd}' timed out after {FormatDuration(duration)}", ExitCodes.Timeout);

    /// <summary>超时提示中的时长呈现：不足 1 秒用毫秒，否则用秒（与 --timeout 输入形态呼应）。</summary>
    private static string FormatDuration(TimeSpan duration)
        => duration.TotalSeconds < 1
            ? $"{duration.TotalMilliseconds:0.###}ms"
            : $"{duration.TotalSeconds:0.###}s";
}

/// <summary>timex 退出码（conventions §2；无工具自定义码段）。</summary>
internal static class ExitCodes
{
    public const int Success = 0;
    public const int Failure = 1;
    public const int Usage = 2;
    public const int InvalidInput = 3;
    public const int Timeout = 124;
}
