using System.Text;
using System.Text.Json.Serialization;

namespace Runx;

// 保留可解释的枚举和计数，报告原文、命令与选择路径不进入输出模型。
internal sealed record DriftSummary(
    string[] Scope, bool Identical, bool OsChanged, bool ArchChanged,
    bool? PathChanged, bool? PathReordered, int? PathAdded, int? PathRemoved,
    int? ToolChanges, int? EnvChanges, bool? EnvStateOnly, string[] ScopeGaps, string[] ScopeMismatch);

internal sealed record ResolutionSide(bool Found, int CandidateCount, int? PathIndex, bool? MatchesRecordedPath);

internal sealed record ResolutionSummary(ResolutionSide Before, ResolutionSide After, bool? SelectedChanged);

internal sealed record ComparisonDiagnostics(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DriftSummary? Drift,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ResolutionSummary? Resolution)
{
    internal void AppendTo(StringBuilder text)
    {
        static string Change(bool? value) => value switch { true => "不同", false => "相同", null => "不可比" };
        static string Describe(ResolutionSide side)
        {
            if (!side.Found) return "未找到";
            string match = side.MatchesRecordedPath switch { true => "相符", false => "不符", null => "无法核对" };
            return $"列出 {side.CandidateCount} 个候选，选中 PATH 第 {side.PathIndex} 项，与记录路径{match}";
        }

        text.Append("离线诊断  仅依据所给报告，不影响执行记录比较结论\n");
        if (Drift is { } drift)
        {
            text.Append($"环境报告  {Change(!drift.Identical)}，系统{Change(drift.OsChanged)}，架构{Change(drift.ArchChanged)}\n");
            if (drift.PathChanged is bool changed)
                text.Append($"PATH      {Change(changed)}，新增 {drift.PathAdded} 项，移除 {drift.PathRemoved} 项"
                    + (drift.PathReordered == true ? "，仅顺序变化" : "") + "\n");
            if (drift.ToolChanges is int tools) text.Append($"工具      {tools} 项变化\n");
            if (drift.EnvChanges is int variables)
                text.Append($"环境变量  {variables} 项变化" + (drift.EnvStateOnly == true ? "（仅比较状态）" : "") + "\n");
            if (drift.ScopeGaps.Length != 0)
                text.Append($"采集缺口  {string.Join("、", drift.ScopeGaps)}，两侧范围不一致 {drift.ScopeMismatch.Length} 项\n");
        }
        if (Resolution is { } lookup)
        {
            string selection = lookup.SelectedChanged switch
            {
                null => "命令名不同，不比较选中路径",
                false when !lookup.Before.Found => "两次均未找到",
                _ => $"选中路径按原文比较{Change(lookup.SelectedChanged)}",
            };
            text.Append($"查找结果  {selection}\n");
            text.Append($"前次      {Describe(lookup.Before)}\n后次      {Describe(lookup.After)}\n");
        }
    }
}
