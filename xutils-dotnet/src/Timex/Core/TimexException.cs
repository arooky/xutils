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

    /// <summary>--timeout / --min-time 时长格式非法，或单段/累计超出 TimeSpan → 退出码 3。</summary>
    internal static TimexException InvalidDuration(string input)
        => new("invalid_duration", $"invalid duration '{input}': expected forms like 500ms, 5s, 1.5s, 1m, 1m30s", ExitCodes.InvalidInput);

    /// <summary>--max-runs 不是 1..100000 的整数 → 退出码 3。</summary>
    internal static TimexException InvalidMaxRuns(string input)
        => new("invalid_max_runs", $"invalid --max-runs '{input}': expected an integer from 1 to 100000", ExitCodes.InvalidInput);

    /// <summary>用法错误（缺少命令、--runs / --warmup 取值非法、采样选项缺项或冲突）→ 退出码 2。</summary>
    internal static TimexException UsageError(string message)
        => new("usage_error", message, ExitCodes.Usage);

    internal static TimexException ChildOutputError()
        => new("child_output_error", "无法创建、写入或收完子进程输出", ExitCodes.Failure);

    /// <summary>单轮执行超时 → 退出码 124（对齐 GNU timeout，conventions §2）。</summary>
    internal static TimexException Timeout(string cmd, TimeSpan duration)
        => new("timeout", $"command '{cmd}' timed out after {FormatDuration(duration)}", ExitCodes.Timeout);

    /// <summary>超时提示中的时长呈现：不足 1 秒用毫秒，否则用秒（与 --timeout 输入形态呼应）。</summary>
    private static string FormatDuration(TimeSpan duration)
        => duration.TotalSeconds < 1
            ? $"{duration.TotalMilliseconds:0.####}ms"
            : $"{duration.TotalSeconds:0.###}s";
}
