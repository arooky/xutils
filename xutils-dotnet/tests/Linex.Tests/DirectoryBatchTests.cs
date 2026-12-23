namespace Linex.Tests;

public partial class CliTests
{
    [Fact]
    public void DirectoryBatch_TraversalFailuresPrecedeSortedReadFailuresAndKeepSiblings()
    {
        using var tmp = new TempDir();
        string first = tmp.Write("root/a/ok.txt", "甲乙\n");
        string second = tmp.Write("root/z/ok.txt", "xy\r\n");
        string deniedA = Path.GetDirectoryName(tmp.Write("root/a/no/hidden.txt", "hidden"))!;
        string deniedZ = Path.GetDirectoryName(tmp.Write("root/z/no/hidden.txt", "hidden"))!;
        string badA = tmp.WriteBytes("root/a/bad.txt", [0xff]);
        string badZ = tmp.WriteBytes("root/z/bad.txt", [0]);
        string badRoot = tmp.WriteBytes("root/m.txt", [0xe2, 0x82]);
        string root = Path.Combine(tmp.Root, "root");
        using var denyA = DirectoryListDenial.Apply(deniedA);
        using var denyZ = DirectoryListDenial.Apply(deniedZ);
        Assert.Throws<UnauthorizedAccessException>(() => Directory.EnumerateFileSystemEntries(deniedA).Count());
        Assert.Throws<UnauthorizedAccessException>(() => Directory.EnumerateFileSystemEntries(deniedZ).Count());

        var result = Run(root, "--longer-than", "1", "--json");
        Assert.Equal(ExitCodes.ResultNo, result.Exit);
        Assert.Empty(result.StdErr);
        var report = Envelope(result.StdOut).GetProperty("result");
        Assert.Equal(first, report.GetProperty("longest_path").GetString());
        foreach (string key in new[] { "items", "hits" })
            Assert.Equal([first, second], report.GetProperty(key).EnumerateArray()
                .Select(x => x.GetProperty("path").GetString()));

        var errors = report.GetProperty("errors").EnumerateArray().ToArray();
        Assert.Equal([deniedZ, deniedA, badA, badRoot, badZ], errors.Select(x => x.GetProperty("path").GetString()));
        Assert.Equal(["permission_denied", "permission_denied", "invalid_encoding", "invalid_encoding", "binary_file"],
            errors.Select(x => x.GetProperty("code").GetString()));
        var quiet = Run(root, "-q");
        Assert.Equal(ExitCodes.ResultNo, quiet.Exit);
        Assert.Equal("2 0 2 2\n", quiet.StdOut);
        Assert.Equal(errors.Select(x => $"linex: {x.GetProperty("message").GetString()}"),
            quiet.StdErr.Split('\n').Take(errors.Length));
        Assert.Equal(ExitCodes.PermissionDenied, Run(deniedA).Exit);
    }

    [Fact]
    public void DirectoryBatch_ResetsTextStateAndRetainsFirstSpellingAcrossRoots()
    {
        using var tmp = new TempDir();
        tmp.WriteBytes("one/a.TxT", [.. "hello\r"u8, 0xf0, 0x9f]);
        tmp.WriteBytes("one/b.txt", [.. "skip\n"u8, 0, 0xff]);
        tmp.WriteBytes("one/c.txt", []);
        tmp.WriteBytes("one/d.txt", "\uFEFF\n😀\r"u8.ToArray());
        tmp.WriteBytes("one/.ignored", [0xff]);
        tmp.Write("two/二.文本", "a\nbb");
        tmp.Write("two/skip.txt.md", "skip\n");
        tmp.Write("paths.bin", "./one/d.txt\0one\0two\0one/c.txt\0");
        var result = RunInCwd(tmp.Root, "--files0-from", "paths.bin", "-e", "TXT,文本", "--json", "--text-metrics");
        Assert.Equal(ExitCodes.ResultNo, result.Exit);
        var report = Envelope(result.StdOut).GetProperty("result");
        Assert.Equal(3, report.GetProperty("files").GetInt32());
        Assert.Equal(4, report.GetProperty("lines").GetInt32());
        Assert.Equal(1, report.GetProperty("empty").GetInt32());
        Assert.Equal(["./one/d.txt", Path.Combine("one", "c.txt"), Path.Combine("two", "二.文本")],
            report.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("path").GetString()));
        var metrics = report.GetProperty("metrics");
        Assert.Equal(13, metrics.GetProperty("bytes").GetInt32());
        Assert.Equal(7, metrics.GetProperty("scalars").GetInt32());
        Assert.Equal(3, metrics.GetProperty("words").GetInt32());
        Assert.Equal(["invalid_encoding", "binary_file"], report.GetProperty("errors").EnumerateArray()
            .Select(x => x.GetProperty("code").GetString()));
    }

    [Fact]
    public void DirectoryBatch_AlreadySortedReportDoesNotCopyLargeReferenceArrays()
    {
        const int count = 50_000;
        var items = new List<FileStat>(count);
        var hits = new List<LongLineHit>(count);
        for (int i = 0; i < count; i++)
        {
            string path = $"{i:D5}.txt";
            items.Add(new FileStat(path, 1, 0, 1, 2));
            hits.Add(new LongLineHit(path, 1, 2));
        }
        long before = GC.GetAllocatedBytesForCurrentThread();
        LineReport report = CommandRuntime.BuildReport(items, [], 1, hits, histogram: false);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        // 仅约束构造报告的托管分配。单份同长引用数组就需 count × 指针宽度。
        Assert.True(allocated < count * IntPtr.Size, $"已排序报告又分配了 {allocated} 字节");
        Assert.Equal(count, report.Files);
        Assert.Equal(count, report.Hits!.Count);
        Assert.Equal("00000.txt", report.LongestPath);
        Assert.Equal("49999.txt", report.Items[^1].Path);
    }

    [Fact]
    public void DirectoryBatch_JsonMatchesFullSerializationAndPropagatesWriteFailure()
    {
        var items = new List<FileStat>();
        for (int i = 0; i < 1000; i++)
            items.Add(new FileStat($"目录/甲😀{i:D4}\t中文.txt", 1, 0, 1, 1));
        var report = CommandRuntime.BuildReport(items,
            [new SkipError("坏文件", "invalid_encoding", "内容有误")], null, null, histogram: false);
        using var writer = new StringWriter { NewLine = "\r\n" };
        JsonOut.WriteEnvelope(report, writer);
        Assert.Equal(JsonOut.Envelope(report) + writer.NewLine, writer.ToString());
        using var broken = new BrokenWriter();
        Assert.Throws<IOException>(() => JsonOut.WriteEnvelope(report, broken));
        Assert.InRange(broken.GetStringBuilder().Length, 1, writer.GetStringBuilder().Length - 1);
    }

    private sealed class BrokenWriter : StringWriter
    {
        public override void Write(ReadOnlySpan<char> buffer)
        {
            if (GetStringBuilder().Length != 0) throw new IOException("模拟写出失败");
            base.Write(buffer);
        }
    }
}
