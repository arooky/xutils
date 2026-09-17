using System.Text;

namespace Envx;

/// <summary>
/// PATH 类值拆分与词法重复判定（设计文档 §2.2 --split）。纯函数，零 I/O。
/// 存在性探测由调用方注入，核心内不读文件系统、不读环境块。
/// </summary>
internal static class PathLikeSplit
{
    /// <summary>平台 PATH 分隔符：Windows ';'，Unix ':'。</summary>
    internal static char Separator(bool isWindows) => isWindows ? ';' : ':';

    /// <summary>
    /// 拆出非空条目。Windows：引号内的 ';' 不拆，并剥离条目两端双引号。
    /// Unix：按 ':' 硬拆。连续分隔符产生的空项跳过。
    /// </summary>
    internal static IReadOnlyList<string> Tokenize(string raw, bool isWindows)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return [];
        }

        List<string> entries = [];
        if (isWindows)
        {
            var current = new StringBuilder();
            bool inQuotes = false;
            foreach (char c in raw)
            {
                if (c == '"')
                {
                    inQuotes = !inQuotes;
                }
                else if (c == ';' && !inQuotes)
                {
                    AddIfNotEmpty(entries, current);
                }
                else
                {
                    current.Append(c);
                }
            }

            AddIfNotEmpty(entries, current);
        }
        else
        {
            foreach (string part in raw.Split(':'))
            {
                if (part.Length > 0)
                {
                    entries.Add(part);
                }
            }
        }

        return entries;
    }

    /// <summary>
    /// 为每个条目计算 duplicate_of（1-based；非重复为 null）。
    /// 规范化：去尾部分隔符；Windows 忽略大小写与 / \ 差异，保留 C: 与 C:\ 区别。
    /// </summary>
    internal static IReadOnlyList<int?> DuplicateOf(IReadOnlyList<string> entries, bool isWindows)
    {
        var firstSeen = new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new int?[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            string normalized = NormalizeForComparison(entries[i], isWindows);
            if (firstSeen.TryGetValue(normalized, out int firstIndex))
            {
                result[i] = firstIndex;
            }
            else
            {
                firstSeen[normalized] = i + 1;
            }
        }

        return result;
    }

    /// <summary>
    /// 重复判定的纯词法规范化：去尾部分隔符（整项皆为分隔符时保留一个，如根 "/"）；
    /// Windows 额外忽略大小写与 / \ 差异；不解析符号链接、不展开环境变量。
    /// </summary>
    internal static string NormalizeForComparison(string entry, bool isWindows)
    {
        string s = isWindows ? entry.Replace('/', '\\') : entry;
        char separator = isWindows ? '\\' : '/';
        string trimmed = s.TrimEnd(separator);
        if (trimmed.Length == 0)
        {
            trimmed = s[..1];
        }
        else if (isWindows && trimmed.Length == 2 && trimmed[1] == ':' && trimmed.Length < s.Length)
        {
            // 盘符特例：C:（盘符当前目录）与 C:\（盘根）语义不同，去尾归一化不得使其同值
            trimmed += '\\';
        }

        return isWindows ? trimmed.ToUpperInvariant() : trimmed;
    }

    private static void AddIfNotEmpty(List<string> entries, StringBuilder current)
    {
        if (current.Length > 0)
        {
            entries.Add(current.ToString());
        }

        current.Clear();
    }
}
