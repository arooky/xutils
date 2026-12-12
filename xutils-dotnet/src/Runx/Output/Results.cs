using System.Text;
using System.Text.Json.Serialization;

namespace Runx;

/// <summary>
/// 一次运行的报告（设计文档 §4.2）。人类轨与机器轨共用此模型（conventions §3.1）。
/// </summary>
internal sealed record RunReport(
    string Command,
    string[] Argv,
    int? ExitCode,
    double? DurationMs,
    long StdoutBytes,
    long StderrBytes,
    string? OutDir,
    double? TimeoutMs,
    bool TimedOut,
    bool Cancelled,
    bool DryRun)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ExecutionDetails? Context { get; init; }

    // 仅保存和核验记录时使用，不进入终端报告。
    internal CaptureDigests? Digests { get; init; }
    internal int RecordVersion => Digests is null ? 1 : RunRecord.FormatVersion;

    /// <summary>
    /// 子进程将继承的环境块；未传 --env 时为 null，JSON 省略该字段（v0.2 形状兼容）。
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Env { get; init; }

    /// <summary>显式 --tail-bytes 的 N。未传时为 null，JSON 省略。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TailBytes { get; init; }

    /// <summary>stdout 尾段。未传 --tail-bytes 或 --dry-run 时为 null，JSON 省略。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TailSegment? StdoutTail { get; init; }

    /// <summary>stderr 尾段。未传 --tail-bytes 或 --dry-run 时为 null，JSON 省略。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TailSegment? StderrTail { get; init; }

    /// <summary>-q 人类轨：仅一行子进程退出码；无正常退出码时为空。</summary>
    internal string ToQuietText() => ExitCode is int c ? c.ToString() + "\n" : "";

    /// <summary>默认 / -v 人类轨摘要块（设计文档 §2.2）。永不打印环境值。</summary>
    internal string ToHumanBlock(bool color, bool verbose)
    {
        var sb = new StringBuilder();
        if (verbose)
        {
            sb.Append($"{Label("command", color)} {Command}\n");
            if (OutDir is not null)
            {
                sb.Append($"{Label("out", color)} {OutDir}\n");
            }

            if (Context is { } context)
            {
                sb.Append($"{Label("platform", color)} {context.Platform}\n");
                sb.Append($"{Label("cwd", color)} {context.WorkingDirectory ?? "未知"}\n");
                sb.Append($"{Label("image", color)} {context.ExecutablePath ?? "未知"}（{context.PathSource}）\n");
            }

            if (Env is not null)
            {
                sb.Append($"{Label("env", color)} {Env.Count} keys\n");
            }
        }

        sb.Append($"{Label("exit", color)} {FormatExit()}\n");
        sb.Append($"{Label("duration", color)} {FormatDuration()}\n");
        sb.Append($"{Label("stdout", color)} {StdoutBytes}\n");
        sb.Append($"{Label("stderr", color)} {StderrBytes}\n");
        if (TailBytes is int limit)
        {
            sb.Append($"{Label("tail_bytes", color, 12)} {limit}\n");
        }

        if (StdoutTail is not null)
        {
            sb.Append($"{Label("stdout_tail", color, 12)} {StdoutTail.ToPreview()}\n");
        }

        if (StderrTail is not null)
        {
            sb.Append($"{Label("stderr_tail", color, 12)} {StderrTail.ToPreview()}\n");
        }

        return sb.ToString();
    }

    private string FormatExit() => ExitCode is int c ? c.ToString() : "-";

    private string FormatDuration()
        => DurationMs is double ms ? $"{ms.ToString("0.000")} ms" : "-";

    private static string Label(string name, bool color, int width = 10)
    {
        string padded = name.PadRight(width);
        return color ? $"\e[36m{padded}\e[0m" : padded;
    }
}
