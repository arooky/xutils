namespace Kvx;

/// <summary>
/// 人类轨敏感值投影（设计文档 §2.5）。纯函数，零 I/O。
/// 机器轨始终输出原文；本类只服务人类轨格式化。
/// </summary>
internal static class KvRedact
{
    internal const int TruncateAt = 24;
    internal const string Mask = "********";

    private static readonly string[] Markers =
    [
        "password",
        "secret",
        "token",
        "apikey",
        "api_key",
        "private",
        "credential",
        "passwd",
        "auth",
    ];

    /// <summary>键名（忽略大小写）是否含敏感子串。</summary>
    internal static bool IsSensitive(string key)
    {
        foreach (string marker in Markers)
        {
            if (key.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 人类轨值投影。reveal 输出原文；非 verbose 返回 null（调用方不打印值）；
    /// 敏感键固定掩码；其余超过 24 字符截断并加省略号。
    /// </summary>
    internal static string? Project(string key, string value, bool verbose, bool reveal)
    {
        if (reveal)
        {
            return value;
        }

        if (!verbose)
        {
            return null;
        }

        if (IsSensitive(key))
        {
            return Mask;
        }

        if (value.Length <= TruncateAt)
        {
            return value;
        }

        int count = TruncateAt;
        if (char.IsHighSurrogate(value[count - 1]) && char.IsLowSurrogate(value[count])) count--;
        return string.Concat(value.AsSpan(0, count), "…");
    }
}
