using System.Text;
using System.Text.Json.Serialization;

namespace Whichx;

/// <summary>resolve 的候选项（JSON schema：path, directory, path_index，设计文档 §4.2）。</summary>
public sealed record ResolveCandidate(string Path, string Directory, int PathIndex);

/// <summary>
/// --trace 的判定结果（JSON schema：type, target, chain，设计文档 §4.2）。
/// type ∈ binary|symlink|shim|script|unknown；target 为直接转发/链接目标（无法解析 → null）；
/// chain 为完整解析链（首元素为候选自身，无转发 → []）。
/// </summary>
public sealed record TraceDto(string Type, string? Target, IReadOnlyList<string> Chain);

/// <summary>
/// v0.2 扩展候选项：--trace / --probe-version 时替代 ResolveCandidate（设计文档 §4.2）。
/// 序列化由手写转换器完成：未请求的扩展字段整体省略，与 v0.1 输出保持字节级兼容；
/// VersionProbed 区分"未请求探测（省略字段）"与"探测无结果（file_version 输出显式 null）"。
/// </summary>
[JsonConverter(typeof(ExtendedCandidateConverter))]
public sealed record ExtendedCandidate(
    string Path, string Directory, int PathIndex, TraceDto? Trace, bool VersionProbed, string? FileVersion);

/// <summary>
/// v0.2 扩展 result：结构与 ResolveResult 同构，候选项为 ExtendedCandidate（设计文档 §4.2）。
/// </summary>
public sealed record ExtendedResolveResult(string Command, string? Selected, ExtendedCandidate[] Candidates)
{
    /// <summary>
    /// 人类轨三段报告（与 ResolveResult.ToHumanBlock 同一格式），候选行下追加缩进的注解行：
    /// "trace: {type}" + 链的后续跳（chain 首元素为候选自身，已在上一行展示，不重复）；
    /// "version: {版本|(none)}"（仅 --probe-version 时）。
    /// </summary>
    public string ToHumanBlock()
    {
        var sb = new StringBuilder();
        sb.Append($"Command: {Command}\n\n");
        sb.Append("Selected:\n");
        sb.Append($"  {Selected}\n\n");
        sb.Append("Candidates:\n");
        for (int i = 0; i < Candidates.Length; i++)
        {
            sb.Append($"  {i + 1}. {Candidates[i].Path}\n");
            if (Candidates[i].Trace is TraceDto trace)
            {
                string arrows = trace.Chain.Count > 1
                    ? " -> " + string.Join(" -> ", trace.Chain.Skip(1))
                    : "";
                sb.Append($"     trace: {trace.Type}{arrows}\n");
            }
            if (Candidates[i].VersionProbed)
            {
                sb.Append($"     version: {Candidates[i].FileVersion ?? "(none)"}\n");
            }
        }
        sb.Append("\nPATH precedence:\n");
        var seen = new HashSet<int>();
        foreach (ExtendedCandidate candidate in Candidates)
        {
            if (seen.Add(candidate.PathIndex))
            {
                sb.Append($"  [{candidate.PathIndex:00}] {candidate.Directory}\n");
            }
        }
        return sb.ToString().TrimEnd('\n');
    }
}

/// <summary>
/// resolve 的 result（JSON schema：command, selected, candidates[]，设计文档 §4.2）。
/// 未命中时 Selected 为 null、Candidates 为空数组（设计文档 §4.1 定稿决策）。
/// </summary>
public sealed record ResolveResult(string Command, string? Selected, ResolveCandidate[] Candidates)
{
    /// <summary>
    /// 人类轨三段报告：Selected / Candidates / PATH precedence（设计文档 §2.2）。
    /// PATH precedence 段由 candidates 的 directory / path_index 去重派生（人类轨与机器轨同一数据模型）。
    /// </summary>
    public string ToHumanBlock()
    {
        var sb = new StringBuilder();
        sb.Append($"Command: {Command}\n\n");
        sb.Append("Selected:\n");
        sb.Append($"  {Selected}\n\n");
        sb.Append("Candidates:\n");
        for (int i = 0; i < Candidates.Length; i++)
        {
            sb.Append($"  {i + 1}. {Candidates[i].Path}\n");
        }
        sb.Append("\nPATH precedence:\n");
        var seen = new HashSet<int>();
        foreach (ResolveCandidate candidate in Candidates)
        {
            if (seen.Add(candidate.PathIndex))
            {
                sb.Append($"  [{candidate.PathIndex:00}] {candidate.Directory}\n");
            }
        }
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>stdin 批处理的人类轨紧凑单行形态（设计文档 §2.4）。</summary>
    public string ToBatchLine() => $"{Command} -> {Selected}";
}

/// <summary>
/// stdin 批处理 JSONL 的出错行（设计文档 §2.4）：命令名非法等异常行仍输出一行，
/// 保证“一行输入一行输出”契约；selected=null、candidates=[]，附 error 对象（code/message）。
/// </summary>
public sealed record BatchErrorLine(
    string Command, string? Selected, ResolveCandidate[] Candidates, ErrorDto Error);

/// <summary>path 的单个 PATH 目录项（JSON schema：index, directory, exists, duplicate_of，设计文档 §4.2）。</summary>
public sealed record PathEntry(int Index, string Directory, bool Exists, int? DuplicateOf);

/// <summary>
/// path 的 result（JSON schema：separator, entries[], missing_count, duplicate_count，设计文档 §4.2）。
/// --missing / --duplicates 只过滤 Entries，两个计数恒为全量统计。
/// </summary>
public sealed record PathReportResult(
    string Separator,
    PathEntry[] Entries,
    int MissingCount,
    int DuplicateCount)
{
    /// <summary>人类轨报告：每项序号、目录与 missing / duplicate 标注（设计文档 §2.2）。</summary>
    public string ToHumanReport()
    {
        if (Entries.Length == 0)
        {
            return "";
        }
        // 标注列按当前显示条目的最长目录对齐（+2 空格间距）
        int width = Entries.Max(e => e.Directory.Length);
        var sb = new StringBuilder();
        foreach (PathEntry entry in Entries)
        {
            string annotation = Annotation(entry);
            sb.Append(annotation.Length == 0
                ? $"[{entry.Index:00}] {entry.Directory}\n"
                : $"[{entry.Index:00}] {entry.Directory.PadRight(width + 2)}{annotation}\n");
        }
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>-q 形态：仅目录路径本身，无序号与标注（设计文档 §2.1）。</summary>
    public string ToQuietLines() => string.Join('\n', Entries.Select(e => e.Directory));

    /// <summary>目录项标注：missing / duplicate of [NN]（同时命中时逗号并列）。</summary>
    private static string Annotation(PathEntry entry)
    {
        List<string> parts = [];
        if (!entry.Exists)
        {
            parts.Add("missing");
        }
        if (entry.DuplicateOf is int first)
        {
            parts.Add($"duplicate of [{first:00}]");
        }
        return string.Join(", ", parts);
    }
}
