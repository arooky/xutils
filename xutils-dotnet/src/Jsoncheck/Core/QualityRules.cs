using System.Text.Json;

namespace Jsoncheck;

/// <summary>读取输入前把规则编译到断言计划。所有内容错误均隐藏原文，避免泄露键名和异常上下文。</summary>
internal sealed record QualityRules(AssertionPlan Plan, string? ExpectType, bool DuplicateKeys, long? MinRecords)
{
    internal const int MaxBytes = 64 * 1024;

    private static JsoncheckException Invalid()
        => new("invalid_rules", "质量规则无效。", ExitCodes.InvalidInput);

    internal static QualityRules Parse(ReadOnlyMemory<byte> data)
    {
        if (data.Length > MaxBytes) throw Invalid();
        JsonChecker.EnsureUtf8(data.Span, "--rules");
        if (JsonChecker.HasBom(data.Span)) data = data[3..];

        try
        {
            UnicodeScalars.Validate(data.Span);
            using var doc = JsonDocument.Parse(data, new JsonDocumentOptions
            {
                AllowDuplicateProperties = false,
                MaxDepth = 3,
            });
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Invalid();
            string? expectType = null;
            bool duplicateKeys = false;
            bool versioned = false;
            long? minRecords = null;
            JsonElement assertions = default, nonEmpty = default, enums = default;
            foreach (var field in root.EnumerateObject())
            {
                var value = field.Value;
                switch (field.Name)
                {
                    case "schema" when value.ValueKind == JsonValueKind.String && value.ValueEquals("jsoncheck.rules.v1"):
                        versioned = true;
                        break;
                    case "assertions" when value.ValueKind == JsonValueKind.Array:
                        assertions = value;
                        break;
                    case "min_records" when value.ValueKind == JsonValueKind.Number
                        && value.TryGetInt64(out long minimum) && minimum >= 0:
                        minRecords = minimum;
                        break;
                    case "non_empty" when value.ValueKind == JsonValueKind.Array:
                        nonEmpty = value;
                        break;
                    case "enums" when value.ValueKind == JsonValueKind.Object:
                        enums = value;
                        break;
                    case "expect_type" when value.ValueKind == JsonValueKind.String:
                        expectType = value.GetString()!;
                        if (!JsonChecker.IsRootTypeName(expectType)) throw Invalid();
                        break;
                    case "duplicate_keys" when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                        duplicateKeys = value.GetBoolean();
                        break;
                    default:
                        throw Invalid();
                }
            }
            if (!versioned || assertions.ValueKind != JsonValueKind.Array || assertions.GetArrayLength() is < 1 or > 256)
                throw Invalid();

            var items = new PointerAssertion[assertions.GetArrayLength()];
            var pointers = new Dictionary<string, int>(StringComparer.Ordinal);
            int index = 0;
            foreach (var item in assertions.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) throw Invalid();
                var assertion = PointerAssertion.Parse(item.GetString()!);
                if (assertion.Tokens.Length > 64 || !pointers.TryAdd(assertion.Pointer, index)) throw Invalid();
                items[index++] = assertion;
            }

            // 只引用已验证、已分段的字符串指针，不另建路径树或重复求值。
            int StringIndex(string pointer)
            {
                if (!pointers.TryGetValue(pointer, out int i) || items[i].ExpectedType != "string")
                    throw Invalid();
                return i;
            }

            if (nonEmpty.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in nonEmpty.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String) throw Invalid();
                    int i = StringIndex(item.GetString()!);
                    if (items[i].NonEmpty) throw Invalid();
                    items[i] = items[i] with { NonEmpty = true };
                }
            }
            if (enums.ValueKind == JsonValueKind.Object)
            {
                foreach (var field in enums.EnumerateObject())
                {
                    int i = StringIndex(field.Name);
                    if (field.Value.ValueKind != JsonValueKind.Array || field.Value.GetArrayLength() == 0)
                        throw Invalid();
                    var allowed = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var item in field.Value.EnumerateArray())
                        if (item.ValueKind != JsonValueKind.String || !allowed.Add(item.GetString()!))
                            throw Invalid();
                    items[i] = items[i] with { Allowed = allowed };
                }
            }
            return new(new AssertionPlan(items), expectType, duplicateKeys, minRecords);
        }
        catch (JsonException) { throw Invalid(); }
        catch (JsoncheckException error) when (error.Code is "usage" or "invalid_pointer") { throw Invalid(); }
    }
}
