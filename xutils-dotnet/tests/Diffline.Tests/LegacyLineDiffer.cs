// v0.5.2 原实现，仅作小规模兼容性 oracle；禁止用于大输入或发布物。
using System.Text.Json.Serialization;

namespace Diffline;

/// <summary>差异块种类（设计文档 §2.2）：增 / 删 / 改。JSON 词与人类轨 <c>-v</c> 相同。</summary>
internal enum LegacyHunkKind
{
    [JsonStringEnumMemberName("add")]
    Add,

    [JsonStringEnumMemberName("delete")]
    Delete,

    [JsonStringEnumMemberName("change")]
    Change,
}

/// <summary>一块连续差异。起始行为 1-based；纯插入时 <see cref="LeftCount"/> 为 0。</summary>
internal readonly record struct LegacyDiffHunk(
    LegacyHunkKind Kind,
    int LeftStart,
    int LeftCount,
    int RightStart,
    int RightCount);

/// <summary>两份行序列的 Myers 摘要。纯函数结果，零 I/O。</summary>
internal sealed record LegacyLineDiff(
    bool Identical,
    int Added,
    int Deleted,
    int Changed,
    int? FirstLine,
    LegacyDiffHunk[] Hunks);

/// <summary>
/// Myers 最短编辑脚本 + 连续非相等编辑收块（设计文档 §2.2）。
/// 行相等缺省使用 Ordinal；<c>--ignore-case</c> 时为 OrdinalIgnoreCase。纯函数，零 I/O。
/// </summary>
internal static class LegacyLineDiffer
{
    private enum Op
    {
        Equal,
        Delete,
        Insert,
    }

    /// <summary>比较两份行序列，返回增/删/改块摘要。</summary>
    internal static LegacyLineDiff Compare(
        IReadOnlyList<string> left,
        IReadOnlyList<string> right,
        StringComparison comparison = StringComparison.Ordinal)
    {
        // 单侧为空时编辑脚本只有一种：整段插入或整段删除。
        // 若仍走 Myers，会为每一轮 d 复制整幅 V（长度 2*(n+m)+1），空对 N 行约是 O(N^2)。
        // 两侧都空仍是相同，不制造块。这里不改变两侧都非空时的 tie-break。
        if (left.Count == 0 && right.Count == 0)
        {
            return new LegacyLineDiff(true, 0, 0, 0, null, []);
        }

        if (left.Count == 0)
        {
            return new LegacyLineDiff(false, 1, 0, 0, 1, [new LegacyDiffHunk(LegacyHunkKind.Add, 1, 0, 1, right.Count)]);
        }

        if (right.Count == 0)
        {
            return new LegacyLineDiff(false, 0, 1, 0, 1, [new LegacyDiffHunk(LegacyHunkKind.Delete, 1, left.Count, 1, 0)]);
        }

        List<Op> script = Myers(left, right, comparison);
        return Coalesce(script);
    }

    private static List<Op> Myers(IReadOnlyList<string> a, IReadOnlyList<string> b, StringComparison comparison)
    {
        int n = a.Count;
        int m = b.Count;
        if (n == 0 && m == 0)
        {
            return [];
        }

        int max = n + m;
        var v = new int[2 * max + 1];
        v[max + 1] = 0;
        // 每一轮保存整幅 V，回溯才能还原同一条脚本。d 接近 n+m 时分配是平方级。
        // v0.4 不改这条路径的算法，也不加限制 flag；单侧空输入已在 Compare 里避开。
        var trace = new List<int[]>(max + 1);

        for (int d = 0; d <= max; d++)
        {
            var snapshot = new int[v.Length];
            Array.Copy(v, snapshot, v.Length);
            trace.Add(snapshot);

            for (int k = -d; k <= d; k += 2)
            {
                int x;
                if (k == -d || (k != d && v[k - 1 + max] < v[k + 1 + max]))
                {
                    x = v[k + 1 + max];
                }
                else
                {
                    x = v[k - 1 + max] + 1;
                }

                int y = x - k;
                while (x < n && y < m && string.Equals(a[x], b[y], comparison))
                {
                    x++;
                    y++;
                }

                v[k + max] = x;
                if (x >= n && y >= m)
                {
                    return Backtrack(trace, n, m, max);
                }
            }
        }

        throw new InvalidOperationException("Myers 未找到编辑脚本");
    }

    private static List<Op> Backtrack(List<int[]> trace, int n, int m, int max)
    {
        var ops = new List<Op>();
        int x = n;
        int y = m;

        for (int d = trace.Count - 1; d >= 0; d--)
        {
            int[] snapshot = trace[d];
            int k = x - y;
            int prevK;
            if (k == -d || (k != d && snapshot[k - 1 + max] < snapshot[k + 1 + max]))
            {
                prevK = k + 1;
            }
            else
            {
                prevK = k - 1;
            }

            int prevX = snapshot[prevK + max];
            int prevY = prevX - prevK;

            while (x > prevX && y > prevY)
            {
                ops.Add(Op.Equal);
                x--;
                y--;
            }

            if (d == 0)
            {
                break;
            }

            ops.Add(x == prevX ? Op.Insert : Op.Delete);
            x = prevX;
            y = prevY;
        }

        while (x > 0 && y > 0)
        {
            ops.Add(Op.Equal);
            x--;
            y--;
        }

        while (x > 0)
        {
            ops.Add(Op.Delete);
            x--;
        }

        while (y > 0)
        {
            ops.Add(Op.Insert);
            y--;
        }

        ops.Reverse();
        return ops;
    }

    private static LegacyLineDiff Coalesce(List<Op> ops)
    {
        var hunks = new List<LegacyDiffHunk>();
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

            LegacyHunkKind kind = leftCount > 0 && rightCount > 0
                ? LegacyHunkKind.Change
                : leftCount > 0 ? LegacyHunkKind.Delete : LegacyHunkKind.Add;
            hunks.Add(new LegacyDiffHunk(kind, leftStart, leftCount, rightStart, rightCount));
        }

        int added = 0, deleted = 0, changed = 0;
        foreach (LegacyDiffHunk hunk in hunks)
        {
            switch (hunk.Kind)
            {
                case LegacyHunkKind.Add: added++; break;
                case LegacyHunkKind.Delete: deleted++; break;
                default: changed++; break;
            }
        }

        int? first = hunks.Count == 0 ? null : hunks[0].LeftStart;
        return new LegacyLineDiff(hunks.Count == 0, added, deleted, changed, first, [.. hunks]);
    }
}
