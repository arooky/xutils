using Newerx;

namespace Newerx.Tests;

public partial class CliTests
{
    [Fact]
    public void ResponseReplayCannotMultiplyAnOverBudgetReplacement()
    {
        using var tmp = new TempDir();
        string path = tmp.Write("args.rsp", string.Concat(Enumerable.Repeat("v ", 32769)));
        var cache = new ResponseFileCache();
        var replace = cache.Configuration.ResponseFileTokenReplacer!;
        Assert.True(replace(path, out _, out _));
        Assert.False(replace(path, out var rejected, out var error));
        Assert.Null(rejected);
        Assert.Contains("65536", error);
        cache.Freeze();
        string[] original = ["@" + path, "@" + path];
        Assert.Equal(original, cache.Expand(original));
        Assert.Equal(1, cache.FileReadCount);
    }
}
