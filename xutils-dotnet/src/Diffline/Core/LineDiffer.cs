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
    private enum Op
    {
        Equal,
        Delete,
        Insert,
    }

    /// <summary>比较两份行序列，返回增/删/改块摘要。</summary>
    internal static LineDiff Compare(
        IReadOnlyList<string> left,
        IReadOnlyList<string> right,
        StringComparison comparison = StringComparison.Ordinal,
        CancellationToken cancellationToken = default,
        long workspaceBudget = DefaultWorkspaceBudget)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // 单侧为空时编辑脚本只有一种：整段插入或整段删除。
        // 若仍走 Myers，会为每一轮 d 复制整幅 V（长度 2*(n+m)+1），空对 N 行约是 O(N^2)。
        // 两侧都空仍是相同，不制造块。这里不改变两侧都非空时的 tie-break。
        if (left.Count == 0 && right.Count == 0)
        {
            return new LineDiff(true, 0, 0, 0, null, []);
        }

        if (left.Count == 0)
        {
            return new LineDiff(false, 1, 0, 0, 1, [new DiffHunk(HunkKind.Add, 1, 0, 1, right.Count)]);
        }

        if (right.Count == 0)
        {
            return new LineDiff(false, 0, 1, 0, 1, [new DiffHunk(HunkKind.Delete, 1, left.Count, 1, 0)]);
        }

        // 稀疏且无歧义的公共行可以直接确定全部间隙。
        LineDiff? sparse = TrySparse(left, right, comparison, cancellationToken, workspaceBudget);
        if (sparse is not null) return sparse;

        List<Op> script = Myers(left, right, comparison, cancellationToken, workspaceBudget);
        return Coalesce(script);
    }

    internal const long DefaultWorkspaceBudget = 64L * 1024 * 1024;

    private static LineDiff? TrySparse(IReadOnlyList<string> left, IReadOnlyList<string> right,
        StringComparison comparison, CancellationToken token, long budget)
    {
        if (comparison is not (StringComparison.Ordinal or StringComparison.OrdinalIgnoreCase)) return null;
        bool swapped = left.Count > right.Count;
        IReadOnlyList<string> smaller = swapped ? right : left;
        IReadOnlyList<string> larger = swapped ? left : right;

        // 只存引用和行号。为字典容量取整、桶和最多 64 对公共行留出预算。
        const int limit = 64;
        if (64L * smaller.Count + 256 + limit * 2 * sizeof(int) > budget) return null;
        var index = new Dictionary<string, int>(smaller.Count,
            comparison == StringComparison.Ordinal ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < smaller.Count; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            if (!index.TryAdd(smaller[i], i)) index[smaller[i]] = -1;
        }

        // 只有所有可匹配行都能同时选中且各自位置唯一时，最长公共子序列才已确定。
        // 否则交还 Myers，绝不把启发式锚点当作精确结果。
        Span<(int Left, int Right)> matches = stackalloc (int, int)[limit];
        int count = 0, previous = -1;
        for (int i = 0; i < larger.Count; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            if (!index.TryGetValue(larger[i], out int pos)) continue;
            if (pos <= previous || count == limit) return null;
            matches[count++] = swapped ? (i, pos) : (pos, i);
            previous = pos;
        }
        if (count == 0)
            return new LineDiff(false, 0, 0, 1, 1, [new DiffHunk(HunkKind.Change, 1, left.Count, 1, right.Count)]);

        var hunks = new List<DiffHunk>();
        int x = 0, y = 0;
        for (int i = 0; i <= count; i++)
        {
            (int nextX, int nextY) = i == count ? (left.Count, right.Count) : matches[i];
            int del = nextX - x, add = nextY - y;
            if (del != 0 || add != 0) hunks.Add(Gap(x + 1, del, y + 1, add));
            x = nextX + 1;
            y = nextY + 1;
        }
        return Summarize(hunks);
    }

    private static DiffHunk Gap(int leftStart, int leftCount, int rightStart, int rightCount)
    {
        HunkKind kind = leftCount == 0 ? HunkKind.Add : rightCount == 0 ? HunkKind.Delete : HunkKind.Change;
        return new DiffHunk(kind, leftStart, leftCount, rightStart, rightCount);
    }

    private static List<Op> Myers(IReadOnlyList<string> a, IReadOnlyList<string> b,
        StringComparison comparison, CancellationToken token, long budget)
    {
        int n = a.Count, m = b.Count;
        long total = (long)n + m;
        long width = 2 * total + 1;
        CheckBudget(width * sizeof(int) + total * sizeof(int), budget);
        int max = checked((int)total);
        int[] frontier = new int[checked((int)width)];
        frontier[max + 1] = 0;
        int distance = 0;
        for (; distance <= max; distance++)
        {
            if (Advance(frontier, distance, a, b, comparison, token)) break;
        }

        // 同一层缓冲区在两个子区间间复用；活跃数组数为1+ceil(log2(D+1))。
        int levels = 1;
        for (int span = distance; span > 0; span /= 2) levels++;
        CheckBudget(width * sizeof(int) * levels + total * sizeof(int), budget);
        int[][] buffers = new int[levels][];
        buffers[0] = frontier;
        Array.Clear(frontier);
        frontier[max + 1] = 0;
        for (int level = 1; level < levels; level++) buffers[level] = new int[frontier.Length];
        var ops = new List<Op>(max);
        int x = n, y = m;
        Replay(0, distance, 0);
        ops.Reverse();
        return ops;

        void Replay(int first, int last, int depth)
        {
            token.ThrowIfCancellationRequested();
            int[] start = buffers[depth];
            if (first != last)
            {
                int mid = first + (last - first + 1) / 2;
                int[] checkpoint = buffers[depth + 1];
                Array.Copy(start, checkpoint, start.Length);
                for (int d = first; d < mid; d++) Advance(checkpoint, d, a, b, comparison, token);
                Replay(mid, last, depth + 1);
                Replay(first, mid - 1, depth);
                return;
            }

            int k = x - y;
            int prevK = k == -first || (k != first && start[k - 1 + max] < start[k + 1 + max])
                ? k + 1 : k - 1;
            int prevX = start[prevK + max], prevY = prevX - prevK;
            while (x > prevX && y > prevY)
            {
                if ((x & 1023) == 0) token.ThrowIfCancellationRequested();
                ops.Add(Op.Equal); x--; y--;
            }
            if (first == 0) return;
            ops.Add(x == prevX ? Op.Insert : Op.Delete);
            x = prevX; y = prevY;
        }
    }

    private static bool Advance(int[] v, int d, IReadOnlyList<string> a, IReadOnlyList<string> b,
        StringComparison comparison, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int max = a.Count + b.Count;
        for (int k = -d; k <= d; k += 2)
        {
            if (((k + d) & 127) == 0) token.ThrowIfCancellationRequested();
            int x = k == -d || (k != d && v[k - 1 + max] < v[k + 1 + max])
                ? v[k + 1 + max] : v[k - 1 + max] + 1;
            int y = x - k;
            while (x < a.Count && y < b.Count && string.Equals(a[x], b[y], comparison))
            {
                if ((x & 1023) == 0) token.ThrowIfCancellationRequested();
                x++; y++;
            }
            v[k + max] = x;
            if (x >= a.Count && y >= b.Count) return true;
        }
        return false;
    }

    private static void CheckBudget(long required, long budget)
    {
        if (required > budget || required > int.MaxValue)
            throw DifflineException.ResourceLimit(required, budget);
    }

    private static LineDiff Coalesce(List<Op> ops)
    {
        var hunks = new List<DiffHunk>();
        int leftLine = 1;
        int rightLine = 1;
        int i = 0;
        while (i < ops.Count)
        {
            if (ops[i] == Op.Equal)
            {
                leftLine++;
                rightLine++;
                i++;
                continue;
            }

            int leftStart = leftLine;
            int rightStart = rightLine;
            int leftCount = 0;
            int rightCount = 0;
            while (i < ops.Count && ops[i] != Op.Equal)
            {
                if (ops[i] == Op.Delete)
                {
                    leftCount++;
                    leftLine++;
                }
                else
                {
                    rightCount++;
                    rightLine++;
                }

                i++;
            }

            hunks.Add(Gap(leftStart, leftCount, rightStart, rightCount));
        }
        return Summarize(hunks);
    }

    private static LineDiff Summarize(List<DiffHunk> hunks)
    {
        int added = 0, deleted = 0, changed = 0;
        foreach (DiffHunk hunk in hunks)
        {
            switch (hunk.Kind)
            {
                case HunkKind.Add: added++; break;
                case HunkKind.Delete: deleted++; break;
                default: changed++; break;
            }
        }

        int? first = hunks.Count == 0 ? null : hunks[0].LeftStart;
        return new LineDiff(hunks.Count == 0, added, deleted, changed, first, [.. hunks]);
    }
}
