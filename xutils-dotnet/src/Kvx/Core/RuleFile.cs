using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kvx;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class RuleFile
{
    [JsonRequired]
    public string[] Required { get; set; } = [];
    public Dictionary<string, string> Types { get; set; } = new(StringComparer.Ordinal);
    public bool NonEmpty { get; set; }
    public bool RejectExtra { get; set; }

    internal static (KvDocument Template, CheckRules Rules) Parse(ReadOnlySpan<byte> utf8)
    {
        RuleFile? file;
        try
        {
            file = JsonSerializer.Deserialize(utf8, KvxJsonContext.Default.RuleFile);
        }
        catch (JsonException) { throw Invalid(); }

        if (file?.Required is null || file.Types is null) throw Invalid();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (string key in file.Required)
            if (key is null || !KvParser.IsValidKey(key) || !keys.Add(key)) throw Invalid();
        foreach ((string key, string type) in file.Types)
            if (!keys.Contains(key) || !CheckRules.IsSupportedType(type)) throw Invalid();

        // 每个必需键只声明一次，保留数组顺序。与模板共用重复、缺失、空值和类型检查。
        var template = new KvDocument([.. file.Required.Select(key => new KvAssignment(key, "", "", 0, 1))]);
        return (template, new CheckRules(file.NonEmpty, file.RejectExtra, file.Types));
    }

    private static KvxException Invalid() => new("invalid_rules", "检查规则无效", ExitCodes.InvalidInput);
}
