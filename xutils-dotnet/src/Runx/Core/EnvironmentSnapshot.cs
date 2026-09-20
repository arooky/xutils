using System.Collections;

namespace Runx;

/// <summary>
/// 读取当前进程环境块（子进程默认继承此块）。按键 Ordinal 排序后插入字典。
/// 环境块是 I/O，不是纯函数；不读 user/machine，不写文件。
/// </summary>
internal static class EnvironmentSnapshot
{
    /// <summary>快照当前进程环境变量；值为 null 时记为空串。</summary>
    internal static Dictionary<string, string> Capture()
    {
        IDictionary raw = Environment.GetEnvironmentVariables();
        var pairs = new List<KeyValuePair<string, string>>(raw.Count);
        foreach (DictionaryEntry entry in raw)
        {
            if (entry.Key is not string key)
            {
                continue;
            }

            pairs.Add(new KeyValuePair<string, string>(key, entry.Value as string ?? ""));
        }

        pairs.Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key));
        var dict = new Dictionary<string, string>(pairs.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> pair in pairs)
        {
            dict[pair.Key] = pair.Value;
        }

        return dict;
    }
}
