using Newerx;

namespace Newerx.Tests;

/// <summary>
/// 证据选择是纯函数：并列时根优先，否则相对路径（已归一为 /）按 Ordinal 取最小，与输入顺序无关。
/// </summary>
public class TreeMtimeTests
{
    private static readonly DateTime Stamp = new(2026, 9, 17, 5, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void SelectEvidence_EmptyDescendants_UsesRoot()
    {
        EffectiveMtime picked = TreeMtime.SelectEvidence(Stamp, @"C:\root", []);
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

        EffectiveMtime forward = TreeMtime.SelectEvidence(Stamp.AddSeconds(-10), @"C:\root", nodes);
        EffectiveMtime backward = TreeMtime.SelectEvidence(Stamp.AddSeconds(-10), @"C:\root", nodes.Reverse().ToArray());
        Assert.Equal(@"C:\root\B", forward.EvidencePath);
        Assert.Equal(forward, backward);

        EffectiveMtime rootTie = TreeMtime.SelectEvidence(Stamp, @"C:\root", nodes.Reverse().ToArray());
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

        Assert.Equal(@"C:\root\a\b", TreeMtime.SelectEvidence(Stamp.AddSeconds(-10), @"C:\root", slash).EvidencePath);
        Assert.Equal(@"C:\root\a\b", TreeMtime.SelectEvidence(Stamp.AddSeconds(-10), @"C:\root", slash.Reverse().ToArray()).EvidencePath);
        Assert.Equal(@"C:\root\a0", TreeMtime.SelectEvidence(Stamp.AddSeconds(-10), @"C:\root", backslash).EvidencePath);
    }
}
