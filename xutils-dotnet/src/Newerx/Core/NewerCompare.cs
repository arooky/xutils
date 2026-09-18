namespace Newerx;

/// <summary>哪一侧 mtime 更新（设计文档 §4.2）：第一 / 第二 / 相同。</summary>
internal enum NewerSide
{
    First,
    Second,
    Equal,
}

/// <summary>
/// 比较两个 UTC 时刻（设计文档 §2.1.1 / §2.2）。纯函数，零 I/O。
/// </summary>
internal static class NewerCompare
{
    /// <summary>
    /// <paramref name="tolerance"/> 内（含边界）视为 Equal；超出容差时第一时刻更大 → First，否则 Second。
    /// 缺省 <paramref name="tolerance"/> 为零，与 v0.1 严格比较一致。
    /// </summary>
    internal static NewerSide Compare(DateTime firstUtc, DateTime secondUtc, TimeSpan tolerance = default)
    {
        TimeSpan delta = firstUtc - secondUtc;
        if (delta.Duration() <= tolerance)
        {
            return NewerSide.Equal;
        }

        return delta > TimeSpan.Zero ? NewerSide.First : NewerSide.Second;
    }
}
