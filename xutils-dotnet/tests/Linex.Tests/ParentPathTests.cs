namespace Linex.Tests;

public partial class CliTests
{
    [LinuxOnlyFact]
    public void ParentPath_UsesActualDirectoryBeforeDeduplication()
    {
        using var tmp = new TempDir();
        tmp.Write("a", "4\n");
        tmp.Write("ext/a", "1\n2\n3\n");
        tmp.Write("ext/sub/leaf", "");
        tmp.DirectoryReparse("link", Path.Combine(tmp.Root, "ext", "sub"));
        foreach (string[] paths in new[]
                 {
                     new[] { "link/../a", "a", "ext/a", "./a" },
                     new[] { "a", "link/../a", "link/../a", "ext/sub/../a" }
                 })
        {
            var output = RunInCwd(tmp.Root, [.. paths, "--json"]);
            Assert.Equal(0, output.Exit);
            var result = Envelope(output.StdOut).GetProperty("result");
            Assert.Equal(2, result.GetProperty("files").GetInt32());
            Assert.Equal(4, result.GetProperty("lines").GetInt64());
            var items = result.GetProperty("items");
            Assert.Equal("a", items[0].GetProperty("path").GetString());
            Assert.Equal(1, items[0].GetProperty("lines").GetInt32());
            Assert.Equal("link/../a", items[1].GetProperty("path").GetString());
            Assert.Equal(3, items[1].GetProperty("lines").GetInt32());
        }

        tmp.Write("ext/paths", "link/../a\0a\0ext/a\0");
        var quiet = RunInCwd(tmp.Root, "--files0-from", "link/../paths", "-q");
        Assert.Equal(0, quiet.Exit);
        Assert.Equal("4 0 4 1\n", quiet.StdOut);
    }

    [LinuxOnlyFact]
    public void ParentPath_PrecheckDirectoryListResponseAndFinalLinks()
    {
        using var tmp = new TempDir();
        tmp.Write("ext/sub/leaf", "");
        tmp.DirectoryReparse("link", Path.Combine(tmp.Root, "ext", "sub"));
        tmp.Write("ext/only", "1\n2\n");
        tmp.Write("ext/subtree/file", "3\n");
        tmp.Write("args", "unknown");
        tmp.Write("ext/args", "link/../only\nlink/../subtree\next/subtree/file");
        Assert.Equal("3 0 3 1\n", RunInCwd(tmp.Root, "@link/../args", "-q").StdOut);
        Assert.Equal(4, RunInCwd(tmp.Root, "link/../missing").Exit);
        Assert.Equal(4, RunInCwd(tmp.Root, "link/../only/../only").Exit);
        tmp.Write("final", "ordinary");
        File.CreateSymbolicLink(Path.Combine(tmp.Root, "ext", "final"), "only");
        var bad = RunInCwd(tmp.Root, "link/../final", "--json");
        Assert.Equal(3, bad.Exit);
        Assert.Equal("not_a_file", Envelope(bad.StdOut).GetProperty("error").GetProperty("code").GetString());
    }
}
