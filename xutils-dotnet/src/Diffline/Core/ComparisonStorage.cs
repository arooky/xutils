namespace Diffline;

/// <summary>两侧已保留行、当前长行和输出的估算预算。独立于算法工作区，不按源文件大小拒绝。</summary>
internal sealed class ComparisonStorage(long limit = ComparisonStorage.DefaultLimit)
{
    internal const long DefaultLimit = 1024L * 1024 * 1024;
    private long retained;

    // 按实际容量核算引用表。扩容时先计入新旧两份，复制完成后只累计新容量的净增加。
    internal void RetainLine(List<LineText> lines, int newChars)
    {
        long text = newChars == 0 ? 0 : 32 + 2L * newChars;
        // 分段行直接保留已计过的文本，不再另建整行。补计各段对象头和引用数组。
        if (newChars > LineSplitter.BlockChars) text += 64L * (1 + newChars / LineSplitter.BlockChars);
        long capacity = lines.Capacity;
        long growth = lines.Count < capacity ? 0 : Math.Max(4, 2 * capacity);
        Check(text + growth * IntPtr.Size);
        retained += text + (growth == 0 ? 0 : (growth - capacity) * IntPtr.Size);
    }

    // 一块可复用的尾段，及已完成各段的字符串、引用和扩容余量。
    internal void CheckPending(int chars)
        => Check(2L * chars + 32 * 1024 + 128L * (chars / 8000));

    // 每块含五个定长字段。计入差异块、序列化暂存和文本输出，不计操作系统写缓冲。
    internal void CheckResult(int hunks) => Check(512L * hunks);

    private void Check(long additional)
    {
        long required = retained + additional;
        if (required > limit)
            throw DifflineException.ResourceLimit(required, limit, "estimated input and result storage");
    }
}
