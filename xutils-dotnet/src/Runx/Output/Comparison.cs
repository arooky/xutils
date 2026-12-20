using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace Runx;

internal sealed record ComparisonEnvelope(
    string Tool, string Version, string Command, bool Ok, Comparison Result, ErrorDto? Error);

internal sealed record Outcome(int RecordVersion, int? ExitCode, bool TimedOut, bool Cancelled, double? DurationMs)
{
    internal static Outcome From(RunReport report)
        => new(report.RecordVersion, report.ExitCode, report.TimedOut, report.Cancelled, report.DurationMs);

    internal string Describe() => TimedOut ? "超时" : Cancelled ? "取消" : ExitCode?.ToString() ?? "未知";
}

internal sealed record TextDifference(string Status, int? FirstChangedLine, bool Truncated);

internal sealed record ByteDifference(long? FirstChangedOffset);

internal sealed record StreamDifference(long BeforeBytes, long AfterBytes, bool ContentChanged,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TextDifference? TextDiff,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ByteDifference? ByteDiff = null);

internal sealed record ContextDifference(string? BeforeSource, string? AfterSource,
    bool? WorkingDirectoryChanged, bool? PlatformChanged, bool? ExecutablePathChanged)
{
    internal static ContextDifference? Between(ExecutionDetails? before, ExecutionDetails? after)
        => before is null && after is null ? null : new(before?.PathSource, after?.PathSource,
            Changed(before?.WorkingDirectory, after?.WorkingDirectory),
            Changed(before?.Platform, after?.Platform),
            before?.PathSource == after?.PathSource ? Changed(before?.ExecutablePath, after?.ExecutablePath) : null);

    private static bool? Changed(string? before, string? after)
        => before is null || after is null ? null : before != after;

    internal string Describe()
    {
        static string Label(bool? changed) => changed switch { true => "不同", false => "相同", _ => "未知" };
        return $"上下文    目录{Label(WorkingDirectoryChanged)}，平台{Label(PlatformChanged)}，路径{Label(ExecutablePathChanged)}"
            + $"（{BeforeSource ?? "未采集"} → {AfterSource ?? "未采集"}，不影响结论）\n";
    }
}

internal sealed record Comparison(bool CommandChanged, bool ArgvChanged, Outcome Before, Outcome After,
    double? DurationDeltaMs, StreamDifference Stdout, StreamDifference Stderr)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ContextDifference? Context { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ComparisonDiagnostics? Diagnostics { get; init; }

    public bool Equal => !CommandChanged && !ArgvChanged && Before.ExitCode == After.ExitCode
        && Before.TimedOut == After.TimedOut && Before.Cancelled == After.Cancelled
        && !Stdout.ContentChanged && !Stderr.ContentChanged;

    internal string Render(bool quiet, bool verbose)
    {
        string verdict = Equal ? "一致\n" : "有差异\n";
        if (quiet) return verdict;
        var text = new StringBuilder(verdict);
        text.Append($"命令{Change(CommandChanged)}，参数{Change(ArgvChanged)}\n");
        text.Append($"退出状态  {Before.Describe()} → {After.Describe()}\n");
        text.Append($"耗时      {Ms(Before.DurationMs)} → {Ms(After.DurationMs)}（差值 {Ms(DurationDeltaMs)}，不影响结论）\n");
        AddStream("stdout", Stdout);
        AddStream("stderr", Stderr);
        if (Context is not null) text.Append(Context.Describe());
        Diagnostics?.AppendTo(text);
        if (verbose)
            text.Append($"记录格式  v{Before.RecordVersion} → v{After.RecordVersion}（v1 仅核对长度，v2 校验内容）\n");
        return text.ToString();

        static string Change(bool changed) => changed ? "不同" : "相同";
        static string Ms(double? value) => value?.ToString("0.###", CultureInfo.InvariantCulture) is string s ? s + " ms" : "未知";
        void AddStream(string name, StreamDifference stream)
        {
            text.Append($"{name}    {stream.BeforeBytes} → {stream.AfterBytes} 字节，内容{Change(stream.ContentChanged)}");
            if (stream.ByteDiff?.FirstChangedOffset is long offset)
                text.Append($"，首差字节偏移 {offset}（从 0 开始）");
            if (stream.TextDiff is { } diff)
            {
                text.Append(diff.Status switch
                {
                    "different" => $"，首处差异在第 {diff.FirstChangedLine} 行",
                    "binary" => "，含 NUL 或无效 UTF-8，略过文本比较",
                    "prefix_equal" => "，已检查前缀相同",
                    _ => "，文本相同",
                });
                if (diff.Truncated) text.Append("（仅检查前 65536 字节）");
            }
            text.Append('\n');
        }
    }
}
