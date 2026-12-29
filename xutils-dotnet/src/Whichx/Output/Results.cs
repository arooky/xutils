using System.Text;
using System.Text.Json.Serialization;

namespace Whichx;

/// <summary>resolve 的候选项（JSON schema：path, directory, path_index，设计文档 §4.2）。</summary>
public sealed record ResolveCandidate(string Path, string Directory, int PathIndex);

/// <summary>--why 非首项遮蔽原因（JSON schema：kind, by，设计文档 §2.8.3）。</summary>
public sealed record ShadowDto(string Kind, int By);

/// <summary>--why 选中原因（JSON schema：path_index, extension，设计文档 §2.8.4）。</summary>
public sealed record SelectionDto(int PathIndex, string? Extension);

/// <summary>--why 查找范围（JSON schema：scope, skipped，设计文档 §2.8.4）。</summary>
public sealed record LookupDto(string Scope, IReadOnlyList<string> Skipped);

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
    string Path, string Directory, int PathIndex,
    TraceDto? Trace, bool VersionProbed, string? FileVersion,
    bool StatProbed, long? SizeBytes, string? ModifiedUtc,
    bool HashProbed, string? ContentHash,
    bool RelativeRequested, string? Relative,
    bool WhyRequested, ShadowDto? Shadow);

/// <summary>
/// v0.2 扩展 result：结构与 ResolveResult 同构，候选项为 ExtendedCandidate（设计文档 §4.2）。
/// v0.6 --why 时追加 Selection / Lookup（未请求时为 null，序列化整体省略）。
/// </summary>
[JsonConverter(typeof(ExtendedResolveResultConverter))]
public sealed record ExtendedResolveResult(
    string Command, string? Selected, ExtendedCandidate[] Candidates,
    SelectionDto? Selection, LookupDto? Lookup)
{
    /// <summary>
    /// 人类轨三段报告（与 ResolveResult.ToHumanBlock 同一格式），候选行下追加缩进的注解行：
    /// "trace: {type}" + 链的后续跳（chain 首元素为候选自身，已在上一行展示，不重复）；
    /// "version: {版本|(none)}"（仅 --probe-version 时）。
    /// --all 时候选行尾追加对齐标注 selected / shadowed by 1（设计文档 §2.5，v0.3）。
    /// </summary>
    public string ToHumanBlock(bool all = false)
    {
        var sb = new StringBuilder();
        sb.Append($"Command: {Command}\n\n");
        sb.Append("Selected:\n");
        sb.Append($"  {Selected}\n");
        if (Selection is SelectionDto selection)
        {
            sb.Append($"     why: {ShadowClassifier.HumanSelection(selection)}\n");
        }
        sb.Append('\n');
        sb.Append("Candidates:\n");
        int width = all && Candidates.Length > 0 ? Candidates.Max(c => c.Path.Length) : 0;
        for (int i = 0; i < Candidates.Length; i++)
        {
            sb.Append(all
                ? $"  {i + 1}. {Candidates[i].Path.PadRight(width + 2)}{ResolveResult.AllAnnotation(i, Candidates[i].Shadow)}\n"
                : $"  {i + 1}. {Candidates[i].Path}\n");
            if (!all && Candidates[i].Shadow is ShadowDto shadow)
            {
                sb.Append($"     why: shadowed by {shadow.By} ({ShadowClassifier.HumanKind(shadow.Kind)})\n");
            }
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
            if (Candidates[i].StatProbed)
            {
                sb.Append(Candidates[i].SizeBytes is long size
                    ? $"     stat: {size} bytes, modified {Candidates[i].ModifiedUtc}\n"
                    : "     stat: (inaccessible)\n");
            }
            if (Candidates[i].HashProbed)
            {
                sb.Append(Candidates[i].ContentHash is string hash
                    ? $"     hash: {hash}\n"
                    : "     hash: (inaccessible)\n");
            }
            if (Candidates[i].RelativeRequested && Candidates[i].Relative is string rel)
            {
                sb.Append($"     relative: {rel}\n");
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
        if (Lookup is LookupDto lookup)
        {
            // 与 Selected / Candidates / PATH precedence 相同：上一行已带换行，这里再补一个换行即一段空白
            sb.Append("\nLookup:\n");
            string scope = ShadowClassifier.HumanScope(lookup.Scope);
            sb.Append($"  scope: {scope}\n");
            sb.Append($"  not searched: {ShadowClassifier.HumanSkipped(lookup.Skipped)}\n");
            sb.Append($"  note: {scope} query; not caller-shell resolution\n");
            sb.Append($"  shell: {HelpText.ShellCheck}");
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
    /// --all 时候选行尾追加对齐标注 selected / shadowed by 1（设计文档 §2.5，v0.3）。
    /// </summary>
    public string ToHumanBlock(bool all = false)
    {
        var sb = new StringBuilder();
        sb.Append($"Command: {Command}\n\n");
        sb.Append("Selected:\n");
        sb.Append($"  {Selected}\n\n");
        sb.Append("Candidates:\n");
        int width = all && Candidates.Length > 0 ? Candidates.Max(c => c.Path.Length) : 0;
        for (int i = 0; i < Candidates.Length; i++)
        {
            sb.Append(all
                ? $"  {i + 1}. {Candidates[i].Path.PadRight(width + 2)}{AllAnnotation(i)}\n"
                : $"  {i + 1}. {Candidates[i].Path}\n");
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

    /// <summary>--all 批处理人类轨：每个命中一行，PATH 序，首行即 selected（设计文档 §2.5，v0.3）。</summary>
    public string ToBatchAllLines() => string.Join('\n', Candidates.Select(c => $"{Command} -> {c.Path}"));

    /// <summary>--all -q 形态：全部命中每行一个绝对路径，PATH 序（GNU which -a 形态，设计文档 §2.5）。</summary>
    public string ToQuietAllLines() => string.Join('\n', Candidates.Select(c => c.Path));

    /// <summary>--all 的候选行尾标注：首项是 PATH 首选，其余被它遮蔽（设计文档 §2.5）。
    /// --why 时附加遮蔽分类短语（§2.8.4）；shadow 为 null 时与 v0.3 逐字一致。</summary>
    internal static string AllAnnotation(int index, ShadowDto? shadow = null)
        => index == 0
            ? "selected"
            : shadow is null
                ? "shadowed by 1"
                : $"shadowed by 1 ({ShadowClassifier.HumanKind(shadow.Kind)})";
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
    /// <summary>
    /// 人类轨报告：每项序号、目录与 missing / duplicate 标注（设计文档 §2.2）。
    /// grouped=true（仅全量报告）且存在任何 missing / duplicate 时按严重性分组：
    /// 组序 Missing: > Duplicates: > Notes:（相对目录项）> OK:，组内 PATH 原序，空组省略，
    /// 组间空行分隔；条目行格式与平铺形态逐字相同（设计文档 §2.5，v0.3）。
    /// </summary>
    public string ToHumanReport(bool grouped = false)
    {
        if (Entries.Length == 0)
        {
            return "";
        }
        // 标注列按当前显示条目的最长目录对齐（+2 空格间距；分组模式下仍按全部显示条目统一计算）
        int width = Entries.Max(e => e.Directory.Length);
        if (!grouped || (MissingCount == 0 && DuplicateCount == 0))
        {
            // 平铺形态：健康 PATH（即使含相对项）与过滤模式保持 v0.1/v0.2 输出零变化
            var sb = new StringBuilder();
            foreach (PathEntry entry in Entries)
            {
                sb.Append(EntryLine(entry, Annotation(entry), width));
                sb.Append('\n');
            }
            return sb.ToString().TrimEnd('\n');
        }
        // 分组形态：多类条目归最高严重性组，行内保留完整标注；Notes: 收纳相对目录项（不计入 problems）
        bool isWindows = Separator == ";";
        (string Header, List<string> Lines)[] groups =
            [("Missing:", []), ("Duplicates:", []), ("Notes:", []), ("OK:", [])];
        foreach (PathEntry entry in Entries)
        {
            int severity = !entry.Exists ? 0
                : entry.DuplicateOf is not null ? 1
                : PathDiagnostics.IsRelativeEntry(entry.Directory, isWindows) ? 2
                : 3;
            string annotation = severity == 2 ? "relative entry" : Annotation(entry);
            groups[severity].Lines.Add(EntryLine(entry, annotation, width));
        }
        return string.Join("\n\n", groups
            .Where(g => g.Lines.Count > 0)
            .Select(g => $"{g.Header}\n{string.Join('\n', g.Lines)}"));
    }

    /// <summary>-q 形态：仅目录路径本身，无序号与标注（设计文档 §2.1）。</summary>
    public string ToQuietLines() => string.Join('\n', Entries.Select(e => e.Directory));

    /// <summary>单条目行：序号 + 目录，有标注时目录列 PadRight 对齐（平铺与分组两形态共用，行格式逐字一致）。</summary>
    private static string EntryLine(PathEntry entry, string annotation, int width)
        => annotation.Length == 0
            ? $"[{entry.Index:00}] {entry.Directory}"
            : $"[{entry.Index:00}] {entry.Directory.PadRight(width + 2)}{annotation}";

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
