using System.Text;
using System.Text.Json;

namespace Linex.Tests;

public partial class CliTests
{
    [Fact]
    public void PathList_HelpExample_LiteralNamesAndOverlappingDirectory()
    {
        using var dir = new TempDir();
        foreach (var path in new[] { " 中文.txt", "--json", "@literal", "-", "src/a.txt", "src/b.md" })
            dir.Write(path, "abc\n", crlf: true);
        dir.Write("paths.bin", " 中文.txt\0--json\0@literal\0-\0src/a.txt\0src\0./src/a.txt\0");
        var result = RunInCwd(dir.Root, "--files0-from", "paths.bin", "--json");
        Assert.Equal(0, result.Exit);
        Assert.Empty(result.StdErr);
        var report = Envelope(result.StdOut).GetProperty("result");
        Assert.Equal(6, report.GetProperty("files").GetInt32());
        Assert.Equal(6, report.GetProperty("lines").GetInt64());
        Assert.Equal("5 0 5 3 25 25 5\n", RunInCwd(dir.Root, "--files0-from=paths.bin", "--text-metrics", "-e", "txt", "-q").StdOut);
        dir.Write("man", "src/a.txt\0");
        Assert.Equal("1 0 1 3\n", RunInCwd(dir.Root, "--files0-from", "man", "-q").StdOut);
    }

    [Fact]
    public void PathList_EmptyDoesNotScanCurrentDirectory()
    {
        using var dir = new TempDir();
        dir.Write("file", "not part of input");
        dir.Write("empty", "");
        var report = Envelope(RunInCwd(dir.Root, "--files0-from", "empty", "--json").StdOut).GetProperty("result");
        Assert.Equal(0, report.GetProperty("files").GetInt32());
        Assert.Equal(JsonValueKind.Null, report.GetProperty("longest_path").ValueKind);
        Assert.Equal("0 0 0 0\n", RunWithStdin("", "--files0-from", "-", "-q").StdOut);
    }

    [Fact]
    public void PathList_PipeIsBytes_TextDashIsStillText()
    {
        using var dir = new TempDir();
        string file = dir.Write("中文 a.txt", "abc\n");
        byte[] list = Encoding.UTF8.GetBytes(file + "\0" + file + "\0");
        Assert.Equal("1 0 1 3\n", RunPipe(list, "--files0-from", "-", "-q").StdOut);
        Assert.Equal("1 0 1 2\n", RunPipe("a\0"u8.ToArray(), "-", "-q").StdOut);
        foreach (byte[] bad in new byte[][] { [0xff, 0], [0], [.. list, 0], list[..^1] })
        {
            var result = RunPipe(bad, "--files0-from", "-", "--json");
            Assert.Equal(3, result.Exit);
            Assert.Equal(bad[0] == 255 ? "invalid_encoding" : "invalid_path",
                Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
        }
    }

    [Fact]
    public void PathList_DoesNotTrimOrStripBom()
    {
        Assert.Equal(["\uFEFFa", " ", " b ", "a\nb", "\r"],
            PathList.Decode("\uFEFFa\0 \0 b \0a\nb\0\r\0"u8.ToArray(), "list"));
        if (OperatingSystem.IsWindows()) return;
        using var dir = new TempDir();
        dir.Write("a\nb ", "abc");
        dir.Write("list", "a\nb \0");
        Assert.Equal("1 0 1 3\n", RunInCwd(dir.Root, "--files0-from", "list", "-q").StdOut);
    }

    [Fact]
    public void PathList_RejectsWholeInputBeforeYieldingAndPreservesErrorPriority()
    {
        // 第一项不存在，必须先报告清单自身的错误。直接调用 Decode 不推进迭代器。
        byte[] prefix = Encoding.UTF8.GetBytes("absent\0" + string.Concat(Enumerable.Repeat("中文😀\0", 10_000)));
        foreach (byte[] malformed in new byte[][] { [.. prefix, 0, 0xff], [0, .. prefix, 0xc0, 0x80, 0],
                     [.. prefix, 0xed, 0xa0, 0x80, 0], [.. prefix, 0xf0, 0x9f] })
        {
            var e = Assert.Throws<LinexException>(() => PathList.Decode(malformed, "list"));
            Assert.Equal("invalid_encoding", e.Code);
        }
        var tail = Assert.Throws<LinexException>(() => PathList.Decode([.. prefix, 0, 65], "list"));
        Assert.Contains("终止符", tail.Message);
        var empty = Assert.Throws<LinexException>(() => PathList.Decode([.. prefix, 0], "list"));
        Assert.Contains("空项", empty.Message);
        using var dir = new TempDir();
        dir.WriteBytes("bad", [.. prefix, 0]);
        var result = RunInCwd(dir.Root, "--files0-from", "bad", "--json");
        Assert.Equal(3, result.Exit);
        Assert.Equal("invalid_path", Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void PathList_ValidatesLargeInputWithoutMaterializingEveryName()
    {
        byte[] list = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(" 中文😀.txt\0", 100_000)) + "末条\0");
        long before = GC.GetAllocatedBytesForCurrentThread();
        using var paths = PathList.Decode(list, "list").GetEnumerator();
        bool first = paths.MoveNext();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(first);
        Assert.Equal(" 中文😀.txt", paths.Current);
        // 不限制进程峰值。仅检查预检和读取首项没有分配整份文本或等长引用数组。
        Assert.True(allocated < list.Length / 4, $"预检及首项分配了 {allocated} 字节");
        int count = 1;
        string last = paths.Current;
        while (paths.MoveNext())
        {
            count++;
            last = paths.Current;
        }
        Assert.Equal(100_001, count);
        Assert.Equal("末条", last);
    }

    [Fact]
    public void PathList_ClassifiesInputs()
    {
        using var dir = new TempDir();
        dir.Write("missing", "absent\0");
        dir.WriteBytes("bad", [0xff, 0]);
        dir.Write("partial", "absent\0oops");
        Assert.Equal(4, RunInCwd(dir.Root, "--files0-from", "missing").Exit);
        Assert.Equal(4, RunInCwd(dir.Root, "--files0-from", "absent").Exit);
        foreach (var name in new[] { "bad", ".", "partial", "" })
            Assert.Equal(3, RunInCwd(dir.Root, "--files0-from", name).Exit);
    }

    [Theory]
    [InlineData("--files0-from")]
    [InlineData("--files0-from", "missing", "-")]
    [InlineData("--files0-from", "missing", "--", "x")]
    [InlineData("--files0-from", "missing", "--files0-from", "other")]
    [InlineData("--files0-from", "missing", "--man")]
    [InlineData("--files0-from", "missing", "man")]
    public void PathList_RejectsMixedInputsBeforeOpening(params string[] args)
        => Assert.Equal(2, Run(args).Exit);
}
