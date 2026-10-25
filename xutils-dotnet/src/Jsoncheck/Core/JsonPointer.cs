using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Jsoncheck;

/// <summary>逐段求值的结果。Ambiguous 不携带任一候选节点。</summary>
internal enum PointerEvaluation
{
    /// <summary>命中唯一节点。</summary>
    Found,

    /// <summary>路径不存在，或当前值不能按该 token 下钻。</summary>
    Missing,

    /// <summary>当前对象里被引用的解码成员名出现多次（RFC 6901 §4）。</summary>
    Ambiguous,
}

/// <summary>
/// RFC 6901 JSON Pointer：解析与只读求值（设计文档 §2.2 --get）。纯函数，零 I/O。
/// 对象成员按解码后的名字做 Ordinal 精确匹配；同一名字出现多次则求值失败，不取最后值。
/// </summary>
internal static class JsonPointer
{
    /// <summary>
    /// 解析 pointer。空字符串表示整份文档。非法语法返回 false 并给出英文诊断（error.code 由调用方写成 invalid_pointer）。
    /// </summary>
    internal static bool TryParse(string pointer, out string[] tokens, out string? error)
    {
        tokens = [];
        error = null;
        if (pointer.Length == 0)
        {
            return true;
        }

        if (pointer[0] != '/')
        {
            error = "invalid JSON Pointer (must be empty or start with '/')";
            return false;
        }

        var list = new List<string>();
        int start = 1;
        for (int i = 1; i <= pointer.Length; i++)
        {
            if (i != pointer.Length && pointer[i] != '/')
            {
                continue;
            }

            if (!TryUnescape(pointer.AsSpan(start, i - start), out string token, out error))
            {
                tokens = [];
                return false;
            }

            list.Add(token);
            start = i + 1;
        }

        tokens = list.ToArray();
        return true;
    }

    /// <summary>
    /// 按 token 下钻。空 token 序列返回整份文档，不扫描其中的重复键。
    /// 只在当前对象上统计被引用的那个解码成员名；其它键重复不影响本段。
    /// </summary>
    internal static PointerEvaluation Evaluate(
        JsonElement root,
        ReadOnlySpan<string> tokens,
        out JsonElement value,
        out string? ambiguousMember)
    {
        value = root;
        ambiguousMember = null;
        JsonElement current = root;
        foreach (string token in tokens)
        {
            switch (current.ValueKind)
            {
                case JsonValueKind.Object:
                    PointerEvaluation member = MatchObjectMember(current, token, out JsonElement child, out ambiguousMember);
                    if (member != PointerEvaluation.Found)
                    {
                        value = default;
                        return member;
                    }

                    current = child;
                    break;
                case JsonValueKind.Array:
                    if (!TryArrayIndex(token, out int index) || index >= current.GetArrayLength())
                    {
                        value = default;
                        return PointerEvaluation.Missing;
                    }

                    current = current[index];
                    break;
                default:
                    value = default;
                    return PointerEvaluation.Missing;
            }
        }

        value = current;
        return PointerEvaluation.Found;
    }

    /// <summary>
    /// 枚举当前对象的全部成员。名字相等用 Ordinal，与 JSON 字符串解码后的码元一致，不做规范化。
    /// 第二次命中即失败，不保留第一次或最后一次的值。
    /// </summary>
    private static PointerEvaluation MatchObjectMember(
        JsonElement obj,
        string name,
        out JsonElement value,
        out string? ambiguousMember)
    {
        value = default;
        ambiguousMember = null;
        bool found = false;
        foreach (JsonProperty property in obj.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.Ordinal))
            {
                continue;
            }

            if (found)
            {
                value = default;
                ambiguousMember = name;
                return PointerEvaluation.Ambiguous;
            }

            found = true;
            value = property.Value;
        }

        return found ? PointerEvaluation.Found : PointerEvaluation.Missing;
    }

    private static bool TryUnescape(ReadOnlySpan<char> escaped, out string token, out string? error)
    {
        error = null;
        var sb = new StringBuilder(escaped.Length);
        for (int i = 0; i < escaped.Length; i++)
        {
            char c = escaped[i];
            if (c != '~')
            {
                sb.Append(c);
                continue;
            }

            if (i + 1 >= escaped.Length || (escaped[i + 1] != '0' && escaped[i + 1] != '1'))
            {
                error = "invalid JSON Pointer (bad ~ escape)";
                token = "";
                return false;
            }

            sb.Append(escaped[i + 1] == '0' ? '~' : '/');
            i++;
        }

        token = sb.ToString();
        return true;
    }

    /// <summary>RFC 6901 数组下标：<c>0</c> 或无前导零的正整数。不合规则视为路径不存在，不是语法错误。</summary>
    private static bool TryArrayIndex(string token, out int index)
    {
        index = 0;
        if (token.Length == 0)
        {
            return false;
        }

        if (token[0] == '0')
        {
            return token.Length == 1;
        }

        return int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out index) && index >= 0;
    }
}
