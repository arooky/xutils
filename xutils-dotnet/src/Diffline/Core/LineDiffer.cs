using System.Text.Json.Serialization;

namespace Diffline;

/// <summary>差异块种类（设计文档 §2.2）：增 / 删 / 改。JSON 词与人类轨 <c>-v</c> 相同。</summary>
internal enum HunkKind
{
    [JsonStringEnumMemberName("add")]
    Add,

    [JsonStringEnumMemberName("delete")]
    Delete,

    [JsonStringEnumMemberName("change")]
    Change,
}

/// <summary>一块连续差异。起始行为 1-based；纯插入时 <see cref="LeftCount"/> 为 0。</summary>
internal readonly record struct DiffHunk(
    HunkKind Kind,
    int LeftStart,
    int LeftCount,
    int RightStart,
    int RightCount);

/// <summary>两份行序列的 Myers 摘要。纯函数结果，零 I/O。</summary>
internal sealed record LineDiff(
    bool Identical,
    int Added,
    int Deleted,
    int Changed,
    int? FirstLine,
    DiffHunk[] Hunks);

/// <summary>
/// Myers 最短编辑脚本 + 连续非相等编辑收块（设计文档 §2.2）。
/// 行相等缺省使用 Ordinal；<c>--ignore-case</c> 时为 OrdinalIgnoreCase。纯函数，零 I/O。
/// </summary>
internal static class LineDiffer
{
    // 允许纯核心直接比较已有字符串序列，不为测试或调用者复制整张行表。
    private sealed class StringRows(IReadOnlyList<string> source) : IReadOnlyList<LineText>
    {
        public int Count => source.Count;
        public LineText this[int index] => new(source[index]);
        public IEnumerator<LineText> GetEnumerator() => source.Select(s => new LineText(s)).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>比较两份行序列，返回增/删/改块摘要。</summary>
    internal static LineDiff Compare(
        IReadOnlyList<string> left,
        IReadOnlyList<string> right,
        StringComparison comparison = StringComparison.Ordinal,
        CancellationToken cancellationToken = default,
        long workspaceBudget = DefaultWorkspaceBudget,
        ComparisonStorage? storage = null)
        => CompareRows(new StringRows(left), new StringRows(right), comparison, cancellationToken, workspaceBudget, storage);

    internal static LineDiff CompareRows(
        IReadOnlyList<LineText> left,
        IReadOnlyList<LineText> right,
        StringComparison comparison = StringComparison.Ordinal,
        CancellationToken cancellationToken = default,
        long workspaceBudget = DefaultWorkspaceBudget,
        ComparisonStorage? storage = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // 单侧为空时编辑脚本只有一种：整段插入或整段删除。
        // 两侧都空仍是相同，不制造块。这里不改变两侧都非空时的 tie-break。
        if (left.Count == 0 && right.Count == 0)
        {
            return new LineDiff(true, 0, 0, 0, null, []);
        }

        if (left.Count == 0)
        {
            storage?.CheckResult(1);
            return new LineDiff(false, 1, 0, 0, 1, [new DiffHunk(HunkKind.Add, 1, 0, 1, right.Count)]);
        }

        if (right.Count == 0)
        {
            storage?.CheckResult(1);
            return new LineDiff(false, 0, 1, 0, 1, [new DiffHunk(HunkKind.Delete, 1, left.Count, 1, 0)]);
        }

        LineDiff? ordered = TryOrdered(left, right, comparison, cancellationToken, workspaceBudget, storage);
        if (ordered is not null) return ordered;

        var (script, count) = Myers(left, right, comparison, cancellationToken, workspaceBudget);
        cancellationToken.ThrowIfCancellationRequested();
        storage?.CheckResult(count);
        return Coalesce(script, count, cancellationToken);
    }

    internal const long DefaultWorkspaceBudget = 64L * 1024 * 1024;

    private static LineDiff? TryOrdered(IReadOnlyList<LineText> left, IReadOnlyList<LineText> right,
        StringComparison comparison, CancellationToken token, long budget, ComparisonStorage? storage)
    {
        if (comparison is not (StringComparison.Ordinal or StringComparison.OrdinalIgnoreCase)) return null;
        bool swapped = left.Count > right.Count;
        var smaller = swapped ? right : left;
        var larger = swapped ? left : right;

        // 开放寻址表最多装一半。64 MiB 下行号只需 23 位，另用 8 位哈希筛掉明显不同的行。
        // 最高位标记重复，0 为空槽。通过短哈希后仍须比较整行。
        // 失败时整个索引退出作用域，Myers 单独按原预算核算。
        const int stackCapacity = 16;
        const int rowMask = (1 << 23) - 1;
        long slots = 2L * smaller.Count + 1;
        if (smaller.Count > rowMask || slots * sizeof(int) + 256 + stackCapacity * 5 * sizeof(int) > budget)
            return null;
        var index = new int[(int)slots];
        for (int i = 0; i < smaller.Count; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            int slot = Find(smaller[i], out int tag);
            index[slot] = index[slot] == 0 ? tag | (i + 1) : index[slot] | int.MinValue;
        }

        // 只有可匹配行全部唯一且顺序一致，才确定唯一的最长公共子序列。
        // 首遍统计真实间隙数。小结果直接复制，大结果复扫填充，避免维护可增长的匹配表。
        Span<DiffHunk> first = stackalloc DiffHunk[stackCapacity];
        int count = Scan(first);
        token.ThrowIfCancellationRequested();
        if (count < 0) return null;
        storage?.CheckResult(count);
        var hunks = new DiffHunk[count];
        if (count <= first.Length) first[..count].CopyTo(hunks);
        else Scan(hunks);
        return Summarize(hunks, token);

        int Find(LineText line, out int tag)
        {
            uint hash = (uint)line.GetHashCode(comparison, token);
            int slot = (int)(((ulong)hash * (uint)index.Length) >> 32);
            tag = (int)(hash & 255) << 23;
            while (index[slot] != 0)
            {
                int entry = index[slot];
                if ((entry & (int.MaxValue ^ rowMask)) == tag
                    && smaller[(entry & rowMask) - 1].Equals(line, comparison, token)) break;
                if (++slot == index.Length) slot = 0;
                if ((slot & 63) == 0) token.ThrowIfCancellationRequested();
            }
            return slot;
        }

        int Scan(Span<DiffHunk> output)
        {
            int x = 0, y = 0, previous = 0, gaps = 0;
            for (int i = 0; i <= larger.Count; i++)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                int nextX = left.Count, nextY = right.Count;
                if (i < larger.Count)
                {
                    int entry = index[Find(larger[i], out _)];
                    if (entry == 0) continue;
                    int pos = entry & rowMask;
                    if (entry < 0 || pos <= previous) return -1;
                    previous = pos;
                    (nextX, nextY) = swapped ? (i, pos - 1) : (pos - 1, i);
                }
                if (nextX != x || nextY != y)
                {
                    if (gaps < output.Length) output[gaps] = Gap(x + 1, nextX - x, y + 1, nextY - y);
                    gaps++;
                }
                x = nextX + 1;
                y = nextY + 1;
            }
            return gaps;
        }
    }

    private static DiffHunk Gap(int leftStart, int leftCount, int rightStart, int rightCount)
    {
        HunkKind kind = leftCount == 0 ? HunkKind.Add : rightCount == 0 ? HunkKind.Delete : HunkKind.Change;
        return new DiffHunk(kind, leftStart, leftCount, rightStart, rightCount);
    }

    private static (int[] Script, int Count) Myers(IReadOnlyList<LineText> a, IReadOnlyList<LineText> b,
        StringComparison comparison, CancellationToken token, long budget)
    {
        int n = a.Count, m = b.Count;
        long total = (long)n + m;
        long width = 2 * total + 1;
        CheckBudget(width * sizeof(int) + total * sizeof(int), budget);
        int max = checked((int)total);
        int[] frontier = new int[checked((int)width)];
        int distance = 0;
        for (; distance <= max; distance++)
        {
            if (Advance(frontier, max, distance, a, b, comparison, token, -distance, distance)) break;
        }

        if (distance == 0) return ([], 0);

        // 同一层缓冲区在两个子区间间复用；活跃数组数为1+ceil(log2(D+1))。
        int levels = 1;
        for (int span = distance; span > 0; span /= 2) levels++;
        CheckBudget(width * sizeof(int) * levels + total * sizeof(int), budget);
        int[][] buffers = new int[levels][];
        buffers[0] = frontier;
        // 预算仍按全宽与最多 N 个操作保守核算。距离已知，重放只访问 [-D,D]。
        int replayWidth = 2 * distance + 1;
        Array.Clear(frontier, 0, replayWidth);
        for (int level = 1; level < levels; level++) buffers[level] = new int[replayWidth];
        var edits = new int[distance];
        // 相邻编辑分块与遍历方向无关，回溯时计数，结果数组只分配一次。
        int hunkCount = 0;
        bool editing = false;
        int x = n, y = m;
        Replay(0, distance, 0);
        return (edits, hunkCount);

        void Replay(int first, int last, int depth)
        {
            token.ThrowIfCancellationRequested();
            int[] start = buffers[depth];
            if (first != last)
            {
                int mid = first + (last - first + 1) / 2;
                int[] checkpoint = buffers[depth + 1];
                // 每倒退一步，前驱对角线只能偏移 ±1。末层位置已知，重放只需其前驱区间。
                // 后半段回溯完成时 x、y 已更新，前半段递归会用新的末层位置重新限界。
                int target = x - y;
                if (first == 0)
                {
                    checkpoint[distance + 1] = 0;
                }
                else
                {
                    int radius = last - first + 1;
                    int low = Math.Max(1 - first, target - radius);
                    int high = Math.Min(first - 1, target + radius);
                    Array.Copy(start, distance + low, checkpoint, distance + low, high - low + 1);
                }
                for (int d = first; d < mid; d++)
                {
                    int radius = last - d;
                    Advance(checkpoint, distance, d, a, b, comparison, token, target - radius, target + radius);
                }
                Replay(mid, last, depth + 1);
                Replay(first, mid - 1, depth);
                return;
            }

            if (first == 0) return;
            int k = x - y;
            int prevK = k == -first || (k != first && start[k - 1 + distance] < start[k + 1 + distance])
                ? k + 1 : k - 1;
            int prevX = start[prevK + distance], prevY = prevX - prevK;
            if (x > prevX && y > prevY) editing = false;
            if (!editing) hunkCount++;
            editing = true;
            // 每层恰好一次编辑。记录编辑前左坐标，插入取反，省去 Equal 项与整表翻转。
            edits[first - 1] = prevK > k ? ~prevX : prevX;
            x = prevX; y = prevY;
        }
    }

    private static bool Advance(int[] v, int max, int d, IReadOnlyList<LineText> a, IReadOnlyList<LineText> b,
        StringComparison comparison, CancellationToken token, int low, int high)
    {
        token.ThrowIfCancellationRequested();
        int n = a.Count, m = b.Count;
        // 插入 (d-k)/2 次、删除 (d+k)/2 次，不能超出各自长度。
        // 三组端点与 d 奇偶一致。原比较和删除优先规则不变。
        low = Math.Max(low, Math.Max(-d, d - 2 * m));
        high = Math.Min(high, Math.Min(d, 2 * n - d));
        for (int k = low; k <= high; k += 2)
        {
            if (((k - low) & 127) == 0) token.ThrowIfCancellationRequested();
            int x = k == -d || (k != d && v[k - 1 + max] < v[k + 1 + max])
                ? v[k + 1 + max] : v[k - 1 + max] + 1;
            int y = x - k;
            while (x < n && y < m && a[x].Equals(b[y], comparison, token))
            {
                if ((x & 1023) == 0) token.ThrowIfCancellationRequested();
                x++; y++;
            }
            v[k + max] = x;
            if (x >= n && y >= m) return true;
        }
        return false;
    }

    private static void CheckBudget(long required, long budget)
    {
        if (required > budget || required > int.MaxValue)
            throw DifflineException.ResourceLimit(required, budget);
    }

    private static LineDiff Coalesce(int[] edits, int count, CancellationToken token)
    {
        var hunks = new DiffHunk[count];
        int index = 0, x = 0, y = 0, startX = 0, startY = 0;
        for (int i = 0; i < edits.Length; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            int edit = edits[i];
            int equal = (edit < 0 ? ~edit : edit) - x;
            if (equal > 0)
            {
                if (i != 0) hunks[index++] = Gap(startX + 1, x - startX, startY + 1, y - startY);
                startX = x += equal;
                startY = y += equal;
            }
            if (edit < 0) y++;
            else x++;
        }
        if (edits.Length > 0) hunks[index] = Gap(startX + 1, x - startX, startY + 1, y - startY);
        return Summarize(hunks, token);
    }

    private static LineDiff Summarize(DiffHunk[] hunks, CancellationToken token)
    {
        int added = 0, deleted = 0, changed = 0;
        foreach (DiffHunk hunk in hunks)
        {
            token.ThrowIfCancellationRequested();
            switch (hunk.Kind)
            {
                case HunkKind.Add: added++; break;
                case HunkKind.Delete: deleted++; break;
                default: changed++; break;
            }
        }

        int? first = hunks.Length == 0 ? null : hunks[0].LeftStart;
        return new LineDiff(hunks.Length == 0, added, deleted, changed, first, hunks);
    }
}
