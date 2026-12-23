using System.Text.Json;

namespace Jsoncheck;

/// <summary>读取输入前解析一次，同一组条件用于每个文档或 JSONL 记录。</summary>
internal sealed record PointerAssertion(string Pointer, string? ExpectedType, string[] Tokens)
{
    internal bool NonEmpty { get; init; }
    internal IReadOnlySet<string>? Allowed { get; init; }

    internal static PointerAssertion Parse(string value)
    {
        string pointer = value;
        string? expectedType = null;
        // 以 / 开头时整个参数都是指针，键名可以包含冒号。
        int colon = value.StartsWith('/') ? -1 : value.IndexOf(':');
        if (colon >= 0)
        {
            expectedType = value[..colon];
            if (!JsonChecker.IsRootTypeName(expectedType))
            {
                throw JsoncheckException.Usage("--assert 类型须为 object、array、string、number、boolean 或 null");
            }
            pointer = value[(colon + 1)..];
        }

        if (!JsonPointer.TryParse(pointer, out string[] tokens, out string? error))
        {
            throw JsoncheckException.InvalidPointer(error ?? "无效的 JSON Pointer");
        }

        return new PointerAssertion(pointer, expectedType, tokens);
    }

    internal AssertionResult Result(PointerEvaluation status, JsonElement node)
        => Evaluate(status, status == PointerEvaluation.Found ? JsonChecker.RootKind(node.ValueKind) : null, node);

    internal AssertionResult RootTypeResult(string kind) => Evaluate(PointerEvaluation.Found, kind, default);

    private AssertionResult Evaluate(PointerEvaluation status, string? actual, JsonElement node)
    {
        string? error = status switch
        {
            PointerEvaluation.Missing => "not_found",
            PointerEvaluation.Ambiguous => "ambiguous_pointer",
            _ when ExpectedType is not null && ExpectedType != actual => "type_mismatch",
            _ when NonEmpty && node.ValueEquals("") => "empty_string",
            _ when Allowed is not null && !Allowed.Contains(node.GetString()!) => "enum_mismatch",
            _ => null,
        };
        return new AssertionResult(Pointer, ExpectedType, actual, error is null, error);
    }
}
