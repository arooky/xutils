using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Jsoncheck;

/// <summary>
/// RFC 6901 JSON Pointer：解析与只读求值（设计文档 §2.2 --get）。纯函数，零 I/O。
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

    /// <summary>按 token 下钻。找不到或不能下钻返回 false（调用方映射 not_found）。</summary>
    internal static bool TryEvaluate(JsonElement root, ReadOnlySpan<string> tokens, out JsonElement value)
    {
        JsonElement current = root;
        foreach (string token in tokens)
        {
            switch (current.ValueKind)
            {
                case JsonValueKind.Object:
                    if (!current.TryGetProperty(token, out current))
                    {
                        value = default;
                        return false;
                    }
                    break;
                case JsonValueKind.Array:
                    if (!TryArrayIndex(token, out int index) || index >= current.GetArrayLength())
                    {
                        value = default;
                        return false;
                    }
                    current = current[index];
                    break;
                default:
                    value = default;
                    return false;
            }
        }

        value = current;
        return true;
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
