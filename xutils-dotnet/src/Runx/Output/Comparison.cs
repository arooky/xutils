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

internal sealed record StreamDifference(long BeforeBytes, long AfterBytes, bool ContentChanged,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TextDifference? TextDiff);

internal sealed record Comparison(bool CommandChanged, bool ArgvChanged, Outcome Before, Outcome After,
    double? DurationDeltaMs, StreamDifference Stdout, StreamDifference Stderr)
{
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
        if (verbose)
            text.Append($"记录格式  v{Before.RecordVersion} → v{After.RecordVersion}（v1 仅核对长度，v2 校验内容）\n");
        return text.ToString();

        static string Change(bool changed) => changed ? "不同" : "相同";
        static string Ms(double? value) => value?.ToString("0.###", CultureInfo.InvariantCulture) is string s ? s + " ms" : "未知";
        void AddStream(string name, StreamDifference stream)
        {
            text.Append($"{name}    {stream.BeforeBytes} → {stream.AfterBytes} 字节，内容{Change(stream.ContentChanged)}");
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
