using Runx;

namespace Runx.Tests;

/// <summary>环境块快照是 I/O：真读当前进程环境，不断言机器上的秘密值。</summary>
public class EnvironmentSnapshotTests
{
    [Fact]
    public void Capture_IncludesPathLikeKey_AndSortsOrdinal()
    {
        Dictionary<string, string> env = EnvironmentSnapshot.Capture();
        Assert.NotEmpty(env);
        Assert.Contains(env.Keys, k => k.Equals("PATH", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(env.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(), env.Keys.ToList());
    }
}
