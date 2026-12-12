using System.Text;

namespace Kvx;

/// <summary>只保存键名和出现次数，缺失侧为零。</summary>
internal sealed record DuplicateKey(string Key, int LeftCount, int RightCount);

/// <summary>只比键的双轨结果。不经过 DiffChange，避免收集、比较或序列化值。</summary>
internal sealed record KeyDiffResult(
    bool Identical,
    string[] OnlyLeft,
    string[] OnlyRight,
    DuplicateKey[] Duplicates)
{
    public bool KeysOnly => true;

    internal static KeyDiffResult Compare(KvDocument left, KvDocument right)
    {
        var leftCounts = left.Entries.ToDictionary(e => e.Key, e => e.Occurrences, StringComparer.Ordinal);
        var rightCounts = right.Entries.ToDictionary(e => e.Key, e => e.Occurrences, StringComparer.Ordinal);
        var onlyLeft = new List<string>();
        var onlyRight = new List<string>();
        var duplicates = new List<DuplicateKey>();

        foreach (KvAssignment entry in left.Entries)
        {
            int other = rightCounts.GetValueOrDefault(entry.Key);
            if (other == 0) onlyLeft.Add(entry.Key);
            if (entry.Occurrences > 1 || other > 1)
            {
                duplicates.Add(new DuplicateKey(entry.Key, entry.Occurrences, other));
            }
        }

        foreach (KvAssignment entry in right.Entries)
        {
            if (leftCounts.ContainsKey(entry.Key)) continue;
            onlyRight.Add(entry.Key);
            if (entry.Occurrences > 1) duplicates.Add(new DuplicateKey(entry.Key, 0, entry.Occurrences));
        }

        bool identical = onlyLeft.Count == 0 && onlyRight.Count == 0 &&
                         duplicates.TrueForAll(d => d.LeftCount == d.RightCount);
        return new KeyDiffResult(identical, [.. onlyLeft], [.. onlyRight], [.. duplicates]);
    }

    internal string ToText(bool quiet, bool color)
    {
        var text = new StringBuilder();
        if (!quiet)
        {
            string label = color ? "\e[36m仅比较键名和出现次数\e[0m" : "仅比较键名和出现次数";
            text.Append(label).Append(Identical ? "，一致\n" : "，有差异\n");
        }

        foreach (string key in OnlyLeft) text.Append(quiet ? "-" : "右侧缺少  ").Append(key).Append('\n');
        foreach (string key in OnlyRight) text.Append(quiet ? "+" : "左侧缺少  ").Append(key).Append('\n');
        foreach (DuplicateKey item in Duplicates)
        {
            if (!quiet)
            {
                text.Append($"重复键  {item.Key}  左 {item.LeftCount} 次  右 {item.RightCount} 次\n");
            }
            else if (item.LeftCount > 0 && item.RightCount > 0 && item.LeftCount != item.RightCount)
            {
                text.Append('~').Append(item.Key).Append('\n');
            }
        }

        return text.ToString();
    }
}
