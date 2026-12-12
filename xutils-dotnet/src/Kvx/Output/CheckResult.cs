using System.Text;

namespace Kvx;

internal sealed record CheckDuplicate(string Key, int TemplateCount, int ActualCount);
internal sealed record TypeMismatch(string Key, string ExpectedType);

/// <summary>报告本身不持有配置值、行原文或输入路径。</summary>
internal sealed record CheckResult(string[] Missing, CheckDuplicate[] Duplicates, string[] Empty,
    string[] Extra, TypeMismatch[] TypeMismatches)
{
    public bool Valid => Missing.Length == 0 && Duplicates.Length == 0 && Empty.Length == 0
        && Extra.Length == 0 && TypeMismatches.Length == 0;

    internal string Format(bool quiet)
    {
        if (quiet) return Valid ? "valid\n" : "invalid\n";
        if (Valid) return "配置检查通过\n";
        var output = new StringBuilder("配置检查未通过\n");
        foreach (string key in Missing) output.Append($"缺失  {key}\n");
        foreach (var item in Duplicates)
            output.Append($"重复  {item.Key}  模板 {item.TemplateCount} 次  目标 {item.ActualCount} 次\n");
        foreach (string key in Empty) output.Append($"空值  {key}\n");
        foreach (string key in Extra) output.Append($"多余  {key}\n");
        foreach (var item in TypeMismatches) output.Append($"类型不符  {item.Key}  要求 {item.ExpectedType}\n");
        return output.ToString();
    }
}
