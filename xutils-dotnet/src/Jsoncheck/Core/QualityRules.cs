using System.Text.Json;

namespace Jsoncheck;

/// <summary>只把声明转换为已有检查项。所有内容错误均隐藏原文，避免泄露键名和异常上下文。</summary>
internal sealed record QualityRules(AssertionPlan Plan, string? ExpectType, bool DuplicateKeys)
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
                MaxDepth = 2,
            });
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Invalid();
            string? expectType = null;
            bool duplicateKeys = false;
            bool versioned = false;
            JsonElement assertions = default;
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
            var pointers = new HashSet<string>(StringComparer.Ordinal);
            int index = 0;
            foreach (var item in assertions.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) throw Invalid();
                var assertion = PointerAssertion.Parse(item.GetString()!);
                if (assertion.Tokens.Length > 64 || !pointers.Add(assertion.Pointer)) throw Invalid();
                items[index++] = assertion;
            }
            return new(new AssertionPlan(items), expectType, duplicateKeys);
        }
        catch (JsonException) { throw Invalid(); }
        catch (JsoncheckException error) when (error.Code is "usage" or "invalid_pointer") { throw Invalid(); }
    }
}
