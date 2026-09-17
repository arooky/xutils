namespace Newerx;

/// <summary>哪一侧 mtime 更新（设计文档 §4.2）：第一 / 第二 / 相同。</summary>
internal enum NewerSide
{
    First,
    Second,
    Equal,
}

/// <summary>
/// 比较两个 UTC 时刻（设计文档 §2.2）。纯函数，零 I/O。
/// </summary>
internal static class NewerCompare
{
    /// <summary>第一时刻严格新于第二 → First；更旧 → Second；相等 → Equal。</summary>
    internal static NewerSide Compare(DateTime firstUtc, DateTime secondUtc)
    {
        int c = DateTime.Compare(firstUtc, secondUtc);
        if (c > 0)
        {
            return NewerSide.First;
        }

        if (c < 0)
        {
            return NewerSide.Second;
        }

        return NewerSide.Equal;
    }
}
