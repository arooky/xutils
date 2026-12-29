namespace Runx;

/// <summary>runx 语义错误：携带机器错误码与退出码。</summary>
internal sealed class RunxException(string code, string message, int exitCode) : Exception(message)
{
    /// <summary>机器可读错误码（设计文档 §4.3）。</summary>
    public string Code { get; } = code;

    /// <summary>对应的进程退出码（conventions §2）。</summary>
    public int ExitCode { get; } = exitCode;

    public static RunxException Usage(string message)
        => new("usage", message, ExitCodes.Usage);

    public static RunxException InvalidDuration(string input)
        => new("invalid_duration", $"invalid duration '{input}': expected forms like 500ms, 5s, 1.5s, 1m, 1m30s", ExitCodes.InvalidInput);

    public static RunxException InvalidOut(string path)
        => new("invalid_out", $"invalid --out path '{path}'", ExitCodes.InvalidInput);

    public static RunxException Busy()
        => new("invalid_out", "无法独占记录目录。请改用新目录。", ExitCodes.InvalidInput);

    public static RunxException OutputConflict(string name)
        => new("invalid_out", $"记录目录中已有 {name}。请保留原目录，改用新目录。", ExitCodes.InvalidInput);

    // 即使 result 为空，也要告诉调用者外部动作是否可能已发生。保持原错误码和退出码。
    internal RunxException ForRecording(RecordingStage stage)
    {
        string detail = stage switch
        {
            RecordingStage.Prepare => "准备记录目录或捕获文件失败，命令未启动。",
            RecordingStage.Start => "命令启动失败，请保留现场并核对执行情况。",
            RecordingStage.Capture => "命令已启动，捕获输出失败。",
            RecordingStage.Verify => "命令已启动，校验捕获文件失败。",
            RecordingStage.Publish => "命令已启动，发布记录失败。",
            RecordingStage.Complete => "命令已启动，记录已保存，终端输出失败。",
            _ => throw new ArgumentOutOfRangeException(nameof(stage)),
        };
        if (stage is RecordingStage.Capture or RecordingStage.Verify or RecordingStage.Publish)
            detail += "请保留现场并核对执行结果，不要自动重跑。";
        return new(Code, detail + Message, ExitCode);
    }

    public static RunxException RecordTooLarge()
        => new("invalid_out", "命令已执行，run.json 超过 1 MiB，未保存本次记录。两路捕获已写入，重试前请检查执行结果。", ExitCodes.InvalidInput);

    public static RunxException InvalidRecord(string message)
        => new("invalid_record", message, ExitCodes.InvalidInput);

    public static RunxException RecordNotFound(string path)
        => new("record_not_found", $"record not found: '{path}'", ExitCodes.NotFound);

    public static RunxException InvalidTailBytes(string input)
        => new(
            "invalid_tail_bytes",
            $"invalid --tail-bytes '{ShowToken(input)}': expected a decimal integer from 1 to 1048576",
            ExitCodes.InvalidInput);

    public static RunxException CommandNotFound(string cmd)
        => new("command_not_found", $"command '{cmd}' not found or not executable", ExitCodes.NotFound);

    public static RunxException CommandFailed(string cmd, string reason)
        => new("command_failed", $"failed to start command '{cmd}': {reason}", ExitCodes.ResultNo);

    public static RunxException PermissionDenied(string path)
        => new("permission_denied", $"permission denied: '{path}'", ExitCodes.PermissionDenied);

    public static RunxException Nonzero(int childExit)
        => new("nonzero_exit", $"command exited with code {childExit}", ExitCodes.ResultNo);

    public static RunxException Timeout(string cmd, TimeSpan duration)
        => new("timeout", $"command '{cmd}' timed out after {FormatDuration(duration)}", ExitCodes.Timeout);

    public static RunxException Cancelled()
        => new("cancelled", "command cancelled", ExitCodes.ResultNo);

    /// <summary>超时提示中的时长呈现：不足 1 秒用毫秒，否则用秒（与 --timeout 输入形态呼应）。</summary>
    internal static string FormatDuration(TimeSpan duration)
        => duration.TotalSeconds < 1
            ? $"{duration.TotalMilliseconds:0.###}ms"
            : $"{duration.TotalSeconds:0.###}s";

    /// <summary>错误信息里回显 token 时截断过长输入，避免把整段垃圾参数写进 stderr。</summary>
    private static string ShowToken(string input)
        => input.Length <= 64 ? input : input[..64] + "...";
}
