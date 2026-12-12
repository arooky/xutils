using System.Globalization;

namespace Kvx;

/// <summary>所有方言都按现有投影文本检查，不读取模板的示例值或推断原始类型。</summary>
internal sealed record CheckRules(bool NonEmpty, bool RejectExtra, Dictionary<string, string> Types)
{
    internal static bool IsSupportedType(string? type) => type is "integer" or "number" or "boolean" or "string";

    internal void ValidateTemplate(KvDocument template)
    {
        if (Types.Count == 0) return;
        var keys = template.Entries.Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
        foreach (string key in Types.Keys)
            if (!keys.Contains(key))
                throw KvxException.Usage("--type 指定的键必须在模板中声明，请检查限定名及大小写。");
    }

    internal CheckResult Evaluate(KvDocument template, KvDocument actual)
    {
        // 复用同一份按首次出现顺序构建的键集合及次数差异，重复次数相同也属于问题。
        KeyDiffResult keys = KeyDiffResult.Compare(template, actual);
        var duplicates = keys.Duplicates.Select(item =>
            new CheckDuplicate(item.Key, item.LeftCount, item.RightCount)).ToArray();
        List<string> empty = [];
        List<TypeMismatch> mismatches = [];
        if (NonEmpty || Types.Count > 0)
        {
            var entries = actual.Entries.ToDictionary(e => e.Key, StringComparer.Ordinal);
            foreach (KvAssignment requested in template.Entries)
            {
                if (!entries.TryGetValue(requested.Key, out var entry)) continue;
                if (NonEmpty && string.IsNullOrWhiteSpace(entry.Value)) empty.Add(entry.Key);
                if (Types.TryGetValue(entry.Key, out string? type) && !Matches(entry.Value, type))
                    mismatches.Add(new TypeMismatch(entry.Key, type));
            }
        }
        return new CheckResult(keys.OnlyLeft, duplicates, [.. empty], RejectExtra ? keys.OnlyRight : [], [.. mismatches]);
    }

    private static bool Matches(string value, string type)
    {
        if (type == "string") return true;
        if (type == "boolean") return value is "true" or "false";
        if (value.Contains('\0')) return false;
        const NumberStyles sign = NumberStyles.AllowLeadingSign;
        if (type == "integer") return long.TryParse(value, sign, CultureInfo.InvariantCulture, out _);
        return double.TryParse(value, sign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out double number) && double.IsFinite(number);
    }
}
