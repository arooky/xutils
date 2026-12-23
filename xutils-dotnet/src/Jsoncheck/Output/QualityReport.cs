using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jsoncheck;

internal sealed record QualityEnvelope(string Tool, string Version, string Command, bool Ok,
    QualityReport? Result, ErrorDto? Error);

internal sealed record QualitySample(int SourceIndex, long? RecordLine, string? Pointer, string Code);

internal sealed class PointerQuality(PointerAssertion assertion)
{
    public string Pointer { get; } = assertion.Pointer;
    public string? ExpectedType { get; } = assertion.ExpectedType;
    public long Passed { get; private set; }
    public long Missing { get; private set; }
    public long Ambiguous { get; private set; }
    public long TypeMismatches { get; private set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? EmptyStrings { get; private set; } = assertion.NonEmpty ? 0 : null;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? EnumMismatches { get; private set; } = assertion.Allowed is not null ? 0 : null;
    public Dictionary<string, long> Types { get; } = new(StringComparer.Ordinal)
    {
        ["object"] = 0, ["array"] = 0, ["string"] = 0, ["number"] = 0, ["boolean"] = 0, ["null"] = 0,
    };

    internal void Count(AssertionResult item)
    {
        if (item.ActualType is string kind) Types[kind]++;
        switch (item.ErrorCode)
        {
            case null: Passed++; break;
            case "not_found": Missing++; break;
            case "ambiguous_pointer": Ambiguous++; break;
            case "type_mismatch": TypeMismatches++; break;
            case "empty_string": EmptyStrings++; break;
            case "enum_mismatch": EnumMismatches++; break;
        }
    }
}

/// <summary>只保留固定计数、声明的指针和限定数量的样本。不持有记录、路径或异常文本。</summary>
internal sealed class QualityReport(IReadOnlyList<PointerAssertion> assertions, int limit, long? minRecords = null)
{
    public long Records { get; private set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? MinRecordsMet => minRecords is long minimum ? Records >= minimum : null;
    public long Valid { get; private set; }
    public long Invalid => Records - Valid;
    public long InvalidJson { get; private set; }
    public long InvalidEncoding { get; private set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long OversizedRecords { get; private set; }
    public long DuplicateKeys { get; private set; }
    public long RootTypeMismatches { get; private set; }
    public long AssertionFailures { get; private set; }
    public long InputErrors { get; private set; }
    public PointerQuality[] Pointers { get; } = assertions.Select(a => new PointerQuality(a)).ToArray();
    public List<QualitySample> Samples { get; } = [];
    public long Omitted { get; private set; }
    // 批量条件只参与最终判定，无对应输入行，不挤占行样本或覆盖更高优先级错误。
    private int _exitCode;
    private string? _errorCode;
    internal int ExitCode => _exitCode == 0 && MinRecordsMet == false ? ExitCodes.ResultNo : _exitCode;
    internal string? ErrorCode => ExitCode == ExitCodes.ResultNo ? "quality_failed" : _errorCode;

    private void Issue(int index, long? line, string? pointer, string code, int exit)
    {
        if (Samples.Count < limit) Samples.Add(new(index, line, pointer, code));
        else Omitted++;
        if (exit <= _exitCode) return;
        _exitCode = exit;
        _errorCode = code;
    }

    internal void InputError(int index, JsoncheckException error)
    {
        InputErrors++;
        Issue(index, null, null, error.Code, error.ExitCode);
    }

    internal void Count(int index, CheckResult result)
    {
        Records++;
        if (result.Valid) Valid++;
        if (result.Assertions is { } items)
        {
            if (!result.Valid) AssertionFailures++;
            for (int i = 0; i < items.Length; i++)
            {
                var item = items[i];
                Pointers[i].Count(item);
                if (!item.Passed)
                    Issue(index, result.RecordLine, item.Pointer, item.ErrorCode!, ExitCodes.ResultNo);
            }
            return;
        }

        // 先前的校验没有通过，本行的所有指针均未求值，不计入缺失。
        string code = result.Duplicates is { Length: > 0 } ? "duplicate_keys" : result.ErrorCode ?? "invalid_json";
        switch (code)
        {
            case "invalid_encoding": InvalidEncoding++; break;
            case "input_too_large": OversizedRecords++; break;
            case "duplicate_keys": DuplicateKeys++; break;
            case "type_mismatch": RootTypeMismatches++; break;
            default: InvalidJson++; break;
        }
        Issue(index, result.RecordLine, null, code,
            code is "invalid_encoding" or "input_too_large" ? ExitCodes.InvalidInput : ExitCodes.ResultNo);
    }

    internal string Format(bool quiet)
    {
        if (quiet) return ExitCode == 0 ? "valid\n" : "invalid\n";
        static string Quote(string pointer)
            => "\"" + JsonEncodedText.Encode(pointer, JavaScriptEncoder.UnsafeRelaxedJsonEscaping) + "\"";
        var text = new StringBuilder();
        text.Append($"记录 {Records}，通过 {Valid}，失败 {Invalid}，输入错误 {InputErrors}\n");
        if (MinRecordsMet is bool met) text.Append(met ? "最低记录数已达标\n" : "最低记录数未达标\n");
        text.Append($"语法错误 {InvalidJson}，编码错误 {InvalidEncoding}，重复键 {DuplicateKeys}，根类型不符 {RootTypeMismatches}，断言失败 {AssertionFailures}\n");
        if (OversizedRecords > 0) text.Append($"超长记录 {OversizedRecords}\n");
        foreach (PointerQuality p in Pointers)
        {
            text.Append($"指针 {Quote(p.Pointer)}，预期 {p.ExpectedType ?? "存在"}，通过 {p.Passed}，缺失 {p.Missing}，歧义 {p.Ambiguous}，类型不符 {p.TypeMismatches}");
            if (p.EmptyStrings is long empty) text.Append($"，空字符串 {empty}");
            if (p.EnumMismatches is long mismatch) text.Append($"，枚举不符 {mismatch}");
            text.Append('\n');
            text.Append("  实际类型 ").AppendJoin("，", p.Types.Select(entry => $"{entry.Key} {entry.Value}")).Append('\n');
        }
        foreach (QualitySample sample in Samples)
        {
            text.Append($"输入 {sample.SourceIndex}");
            if (sample.RecordLine is long line) text.Append($" 第 {line} 行");
            if (sample.Pointer is string pointer) text.Append($" {Quote(pointer)}");
            text.Append($"  {sample.Code}\n");
        }
        if (Omitted != 0) text.Append($"另有 {Omitted} 个问题未展示\n");
        return text.ToString();
    }
}
