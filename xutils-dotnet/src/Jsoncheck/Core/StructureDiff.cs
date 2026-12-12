using System.Text.Json;

namespace Jsoncheck;

/// <summary>沿相同指针比较两份文档，只产生路径和类型，不复制或格式化标量值。</summary>
internal static class StructureDiff
{
    internal static JsonDocument Parse(ReadOnlyMemory<byte> input, string side, bool jsonl = false)
    {
        JsonChecker.EnsureUtf8(input.Span, side);
        try
        {
            if (JsonChecker.HasBom(input.Span))
            {
                if (jsonl) throw Invalid("invalid_json", "JSONL 记录不能以 BOM 开头。");
                input = input[3..];
            }
            UnicodeScalars.Validate(input.Span);
            return JsonDocument.Parse(input, JsonChecker.ParseOptions);
        }
        catch (JsonException error)
        {
            // 官方解析器的异常消息可能带原值片段，只取位置。
            throw Invalid("invalid_json", $"{side} JSON 语法错误，第 {JsonChecker.ToOneBased(error.LineNumber)} 行，"
                + $"第 {JsonChecker.ToOneBased(error.BytePositionInLine)} 字节。");
        }
    }

    internal static DiffResult Compare(JsonElement before, JsonElement after, string pointer, string[] tokens)
    {
        var changes = new List<StructureChange>();
        try
        {
            JsonElement left = Select(before, tokens, "原文件");
            JsonElement right = Select(after, tokens, "新文件");
            if (left.ValueKind == JsonValueKind.Undefined && right.ValueKind == JsonValueKind.Undefined)
                throw Invalid("pointer_not_found", "两份文件中都没有指定节点。");
            Visit(left, right, pointer, new Segment[JsonChecker.ParseOptions.MaxDepth], 0, changes);
        }
        catch (InvalidOperationException)
        {
            throw Invalid("invalid_json", "无法解码对象成员名。");
        }
        return new DiffResult(pointer, changes.Count == 0, changes.ToArray());
    }

    internal static void ValidateBaseline(JsonElement root, string[] tokens)
    {
        var selected = Select(root, tokens, "基准文件");
        if (selected.ValueKind == JsonValueKind.Undefined)
            throw Invalid("pointer_not_found", "基准文件中没有指定节点。");
        EnsureUnique(selected, "基准文件");
    }

    private static JsoncheckException Invalid(string code, string message)
        => new(code, message, ExitCodes.InvalidInput);

    private static JsonElement Select(JsonElement root, string[] tokens, string side)
    {
        if (JsonPointer.Evaluate(root, tokens, out JsonElement node, out _) == PointerEvaluation.Ambiguous)
            throw Invalid("ambiguous_pointer", $"{side}中指定路径引用了重名成员。");
        return node;
    }

    private static string? TypeName(JsonElement node)
        => node.ValueKind == JsonValueKind.Undefined ? null : JsonChecker.RootKind(node.ValueKind);

    private readonly record struct Segment(string? Key, int Index);
    private readonly record struct Member(string Key, JsonElement Value);

    private static string Pointer(string root, ReadOnlySpan<Segment> segments)
    {
        if (segments.IsEmpty) return root;
        var path = new System.Text.StringBuilder(root);
        foreach (var segment in segments)
        {
            path.Append('/');
            if (segment.Key is string key) path.Append(JsonChecker.EscapePointerSegment(key));
            else path.Append(segment.Index);
        }
        return path.ToString();
    }

    private static void Visit(JsonElement left, JsonElement right, string root, Segment[] path, int depth,
        List<StructureChange> changes)
    {
        string? oldType = TypeName(left);
        string? newType = TypeName(right);
        if (oldType != newType)
        {
            // 未配对及异型分支只报告最上层，内部重名仍会使整个比较无效。
            EnsureUnique(left, "原文件");
            EnsureUnique(right, "新文件");
            string kind = oldType is null ? "added" : newType is null ? "missing" : "type_changed";
            changes.Add(new StructureChange(Pointer(root, path.AsSpan(0, depth)), kind, oldType, newType));
        }
        else if (left.ValueKind == JsonValueKind.Object)
        {
            var first = Members(left, "原文件");
            var second = Members(right, "新文件");
            int i = 0, j = 0;
            while (i < first.Length || j < second.Length)
            {
                int order = i == first.Length ? 1 : j == second.Length ? -1
                    : string.CompareOrdinal(first[i].Key, second[j].Key);
                path[depth] = new(order <= 0 ? first[i].Key : second[j].Key, 0);
                Visit(order <= 0 ? first[i++].Value : default, order >= 0 ? second[j++].Value : default,
                    root, path, depth + 1, changes);
            }
        }
        else if (left.ValueKind == JsonValueKind.Array)
        {
            var first = left.EnumerateArray();
            var second = right.EnumerateArray();
            int index = 0;
            while (true)
            {
                bool hasFirst = first.MoveNext();
                bool hasSecond = second.MoveNext();
                if (!hasFirst && !hasSecond) break;
                path[depth] = new(null, index++);
                Visit(hasFirst ? first.Current : default, hasSecond ? second.Current : default,
                    root, path, depth + 1, changes);
            }
        }
    }

    private static Member[] Members(JsonElement node, string side)
    {
        var members = new Member[node.GetPropertyCount()];
        int at = 0;
        foreach (var property in node.EnumerateObject()) members[at++] = new(property.Name, property.Value);
        Array.Sort(members, static (a, b) => string.CompareOrdinal(a.Key, b.Key));
        for (int i = 1; i < members.Length; i++)
            if (members[i - 1].Key == members[i].Key)
                throw Invalid("duplicate_keys", $"{side}中所选子树有重复对象键。");
        return members;
    }

    private static void EnsureUnique(JsonElement node, string side)
    {
        if (node.ValueKind == JsonValueKind.Object)
            foreach (Member member in Members(node, side)) EnsureUnique(member.Value, side);
        if (node.ValueKind == JsonValueKind.Array)
            foreach (JsonElement child in node.EnumerateArray()) EnsureUnique(child, side);
    }
}
