namespace Diffline;

/// <summary>两侧已保留行、当前长行和输出的估算预算。独立于算法工作区，不按源文件大小拒绝。</summary>
internal sealed class ComparisonStorage(long limit = ComparisonStorage.DefaultLimit)
{
    internal const long DefaultLimit = 1024L * 1024 * 1024;
    private long retained;

    // 按实际容量核算引用表。扩容时先计入新旧两份，复制完成后只累计新容量的净增加。
    internal void RetainLine(List<string> lines, int newChars, long temporary)
    {
        long text = newChars == 0 ? 0 : 32 + 2L * newChars;
        long capacity = lines.Capacity;
        long growth = lines.Count < capacity ? 0 : Math.Max(4, 2 * capacity);
        Check(text + temporary + growth * IntPtr.Size);
        retained += text + (growth == 0 ? 0 : (growth - capacity) * IntPtr.Size);
    }

    // 仅跨块的行才有临时缓冲。为 StringBuilder 的分段和尾块余量留出估算空间。
    internal long CheckPending(int chars)
    {
        long size = 2L * chars + 32 * 1024 + 128L * (chars / 8000);
        Check(size);
        return size;
    }

    // 每块含五个定长字段。计入差异块、序列化暂存和文本输出，不计操作系统写缓冲。
    internal void CheckResult(int hunks) => Check(512L * hunks);

    private void Check(long additional)
    {
        long required = retained + additional;
        if (required > limit)
            throw DifflineException.ResourceLimit(required, limit, "estimated input and result storage");
    }
}
