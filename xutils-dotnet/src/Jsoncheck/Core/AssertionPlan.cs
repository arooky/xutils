using System.Text.Json;

namespace Jsoncheck;

/// <summary>不同记录共用路径树，只把命中状态留在当前一次求值中。节点按原序号回填结果。</summary>
internal sealed class AssertionPlan
{
    private sealed class Node
    {
        internal Dictionary<string, Node> Children { get; } = new(StringComparer.Ordinal);
        internal List<int> Ends { get; } = [];
        internal List<int> Descendants { get; } = [];
    }

    private readonly Node _root = new();
    private readonly PointerAssertion[] _assertions;

    internal IReadOnlyList<PointerAssertion> Assertions => _assertions;
    internal bool RootTypesOnly { get; }

    internal AssertionPlan(PointerAssertion[] assertions)
    {
        _assertions = assertions;
        RootTypesOnly = assertions.All(a => a.Tokens.Length == 0 && !a.NonEmpty && a.Allowed is null);
        for (int i = 0; i < assertions.Length; i++)
        {
            Node node = _root;
            foreach (string token in assertions[i].Tokens)
            {
                if (!node.Children.TryGetValue(token, out Node? next))
                    node.Children.Add(token, next = new Node());
                node = next;
                node.Descendants.Add(i);
            }
            node.Ends.Add(i);
        }
    }

    internal CheckResult CheckRoot(CheckResult result)
    {
        if (!result.Valid) return result;
        if (!RootTypesOnly) throw new InvalidOperationException("节点断言或内容检查需要完整文档。");
        return JsonChecker.WithAssertions(result, Array.ConvertAll(_assertions, a => a.RootTypeResult(result.RootKind!)));
    }

    internal AssertionResult[] Evaluate(JsonElement root)
    {
        var results = new AssertionResult[_assertions.Length];
        Visit(_root, root);
        return results;

        void Resolve(Node node, PointerEvaluation status, JsonElement value)
        {
            if (status == PointerEvaluation.Found)
                Visit(node, value);
            else
                foreach (int i in node.Descendants)
                    results[i] = _assertions[i].Result(status, default);
        }

        void Visit(Node node, JsonElement value)
        {
            foreach (int i in node.Ends)
                results[i] = _assertions[i].Result(PointerEvaluation.Found, value);
            if (node.Children.Count == 0) return;
            if (node.Children.Count == 1)
            {
                // 单路径沿用既有求值器，避免为每个属性解码分配字符串。
                var (token, child) = node.Children.First();
                var status = JsonPointer.Evaluate(value, [token], out JsonElement match, out _);
                Resolve(child, status, match);
                return;
            }

            // 只缓存请求的成员。缺项、重名及唯一命中分别用无记录、Undefined 和实际值表达。
            var matches = new Dictionary<Node, JsonElement>();
            if (value.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in value.EnumerateObject())
                    if (node.Children.TryGetValue(property.Name, out Node? child)
                        && !matches.TryAdd(child, property.Value))
                        matches[child] = default;
            }
            else if (value.ValueKind == JsonValueKind.Array)
            {
                var indices = new Dictionary<int, Node>();
                foreach (var (token, child) in node.Children)
                    if (JsonPointer.TryArrayIndex(token, out int index))
                        indices.Add(index, child);
                int pos = 0;
                foreach (JsonElement item in value.EnumerateArray())
                {
                    if (indices.TryGetValue(pos++, out Node? child)) matches.Add(child, item);
                    if (matches.Count == indices.Count) break;
                }
            }
            foreach (Node child in node.Children.Values)
            {
                var status = !matches.TryGetValue(child, out JsonElement found) ? PointerEvaluation.Missing
                    : found.ValueKind == JsonValueKind.Undefined ? PointerEvaluation.Ambiguous : PointerEvaluation.Found;
                Resolve(child, status, found);
            }
        }
    }
}
