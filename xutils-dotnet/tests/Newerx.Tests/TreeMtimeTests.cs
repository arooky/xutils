using Newerx;

namespace Newerx.Tests;

/// <summary>
/// 证据选择是纯函数：并列时根优先，否则相对路径（已归一为 /）按 Ordinal 取最小，与输入顺序无关。
/// </summary>
public class TreeMtimeTests
{
    private static readonly DateTime Stamp = new(2026, 9, 17, 5, 0, 0, DateTimeKind.Utc);

    private static EffectiveMtime SelectEvidence(DateTime time, string path, ObservedNode[] descendants)
    {
        var best = new ObservedNode(time, path, "");
        foreach (ObservedNode node in descendants)
            best = TreeMtime.SelectEvidence(best, node);
        return new EffectiveMtime(best.MtimeUtc, best.FullPath);
    }

    [Fact]
    public void SelectEvidence_ShuffledPrefixes_MatchBatchSelection()
    {
        string[] paths = ["a0", "a/b", "B", "b", "目录/甲", "目录/乙", "😀", "\uE000"];
        var random = new Random(20261220);
        for (int round = 0; round < 128; round++)
        {
            var root = new ObservedNode(Stamp.AddTicks(random.Next(4)), "/root", "");
            var nodes = paths.Select(path =>
                new ObservedNode(Stamp.AddTicks(random.Next(4)), "/root/" + path, path)).ToArray();
            random.Shuffle(nodes);

            var best = root;
            var seen = new List<ObservedNode>();
            foreach (ObservedNode node in nodes)
            {
                seen.Add(node);
                best = TreeMtime.SelectEvidence(best, node);
                // 独立按整表求最大时间，根优先，其余按相对路径选最小者。
                DateTime max = seen.Max(item => item.MtimeUtc);
                ObservedNode expected = root.MtimeUtc >= max ? root
                    : seen.Where(item => item.MtimeUtc == max).MinBy(item => item.RelativePath, StringComparer.Ordinal);
                Assert.Equal(expected, best);
            }
        }
    }

    [Fact]
    public void SelectEvidence_EmptyDescendants_UsesRoot()
    {
        EffectiveMtime picked = SelectEvidence(Stamp, @"C:\root", []);
        Assert.Equal(Stamp, picked.MtimeUtc);
        Assert.Equal(@"C:\root", picked.EvidencePath);
    }

    [Fact]
    public void SelectEvidence_RootWinsTie_OtherwiseOrdinal_IndependentOfOrder()
    {
        ObservedNode[] nodes =
        [
            new(Stamp, @"C:\root\z", "z"),
            new(Stamp, @"C:\root\m", "m"),
            new(Stamp, @"C:\root\a", "a"),
            new(Stamp, @"C:\root\B", "B"),
        ];

        EffectiveMtime forward = SelectEvidence(Stamp.AddSeconds(-10), @"C:\root", nodes);
        EffectiveMtime backward = SelectEvidence(Stamp.AddSeconds(-10), @"C:\root", nodes.Reverse().ToArray());
        Assert.Equal(@"C:\root\B", forward.EvidencePath);
        Assert.Equal(forward, backward);

        EffectiveMtime rootTie = SelectEvidence(Stamp, @"C:\root", nodes.Reverse().ToArray());
        Assert.Equal(@"C:\root", rootTie.EvidencePath);
        Assert.Equal(Stamp, rootTie.MtimeUtc);
    }

    [Fact]
    public void SelectEvidence_SlashNormalizedRelative_DiffersFromBackslash()
    {
        ObservedNode[] slash =
        [
            new(Stamp, @"C:\root\a0", "a0"),
            new(Stamp, @"C:\root\a\b", "a/b"),
        ];
        ObservedNode[] backslash =
        [
            new(Stamp, @"C:\root\a0", "a0"),
            new(Stamp, @"C:\root\a\b", "a\\b"),
        ];

        Assert.Equal(@"C:\root\a\b", SelectEvidence(Stamp.AddSeconds(-10), @"C:\root", slash).EvidencePath);
        Assert.Equal(@"C:\root\a\b", SelectEvidence(Stamp.AddSeconds(-10), @"C:\root", slash.Reverse().ToArray()).EvidencePath);
        Assert.Equal(@"C:\root\a0", SelectEvidence(Stamp.AddSeconds(-10), @"C:\root", backslash).EvidencePath);
    }
}
