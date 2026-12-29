using Runx;

namespace Runx.Tests;

public sealed class LinuxRecordFactAttribute : FactAttribute
{
    public LinuxRecordFactAttribute()
    {
        if (!OperatingSystem.IsLinux()) Skip = "只检查 Linux 的 openat 目录句柄和父目录解析";
    }
}

public partial class ShowTests
{
    [Theory]
    [InlineData("ordinary")]
    [InlineData("missing")]
    [InlineData("link")]
    public void Output_RejectsInvalidSegmentsBeforeParent_WithoutStartingChild(string kind)
    {
        using var pair = new RecordPair();
        pair.Save("out", 1);
        pair.Save("real/out", 2);
        string jump = Path.Combine(pair.Root, kind);
        Directory.CreateDirectory(Path.Combine(pair.Root, "real", "sub"));
        if (kind == "ordinary") File.WriteAllText(jump, "keep");
        if (kind == "link") Directory.CreateSymbolicLink(jump, Path.Combine(pair.Root, "real", "sub"));
        string marker = Path.Combine(pair.Root, "started");
        var result = RunIn(pair.Root, ["--json", "--out", $"{kind}/../out", "--", .. Fixtures.TouchMarker(marker).Tokens()]);
        Assert.Equal(ExitCodes.InvalidInput, result.Exit);
        Assert.Equal("invalid_out", Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.False(File.Exists(marker));
        if (kind == "missing") Assert.False(Directory.Exists(jump));
        foreach (string name in new[] { "out", "real/out" })
        {
            string path = Path.Combine(pair.Root, name);
            Assert.Equal("甲\n", File.ReadAllText(Path.Combine(path, "stdout")));
            Assert.Equal(3, Directory.GetFileSystemEntries(path).Length);
        }
    }

    [Fact]
    public void Output_ExistingDirectoryBeforeParent_AllowsNestedCreationAndRejectsAliasReuse()
    {
        using var pair = new RecordPair();
        Directory.CreateDirectory(Path.Combine(pair.Root, "existing", "child"));
        const string path = "existing/child/.././new/record";
        Assert.Equal(ExitCodes.Ok, RunIn(pair.Root, ["--out", path, "--", .. Fixtures.Echo.Tokens()]).Exit);
        string alias = Path.Combine(pair.Root, path);
        Assert.Equal(ExitCodes.InvalidInput, RunIn(pair.Root, ["--out", alias, "--", .. Fixtures.Echo.Tokens()]).Exit);
        Assert.Equal(ExitCodes.Ok, RunIn(pair.Root, "show", "existing/new/record").Exit);
        Assert.Equal(ExitCodes.Ok, RunIn(pair.Root, "compare", alias, "existing/new/record").Exit);
    }

    [LinuxRecordFact]
    public void Record_Linux_StaysOnOpenedDirectoryAcrossReplacement()
    {
        using var pair = new RecordPair();
        pair.Save("one", 1);
        pair.Save("two", 2, "stdout", "different");
        string path = Path.Combine(pair.Root, "one");
        using var directory = new RecordDirectory(path);
        Directory.Move(path, Path.Combine(pair.Root, "moved"));
        Directory.CreateSymbolicLink(path, "two");
        File.WriteAllText(Path.Combine(pair.Root, "two", OutputDirectory.Incomplete), "");
        directory.EnsurePublished();
        Assert.Equal(4, directory.LegacyLength("stdout"));
        using var reader = new StreamReader(directory.Open("stdout", strict: true));
        Assert.Equal("甲\n", reader.ReadToEnd());
        File.WriteAllText(Path.Combine(pair.Root, "moved", OutputDirectory.Incomplete), "");
        Assert.Equal("invalid_record", Assert.Throws<RunxException>(directory.EnsurePublished).Code);
    }

    [Fact]
    public void Record_LegacyShowCanFollowCaptureLink_StrictModesRejectIt()
    {
        using var pair = new RecordPair();
        pair.Save("one", 1);
        string path = Path.Combine(pair.Root, "one", "stdout");
        File.Move(path, path + ".actual");
        File.CreateSymbolicLink(path, "stdout.actual");
        Assert.Equal(ExitCodes.Ok, RunIn(pair.Root, "show", "one").Exit);
        Assert.Equal(ExitCodes.Ok, RunIn(pair.Root, "show", "one", "--tail-bytes", "4").Exit);
        Assert.Equal(ExitCodes.InvalidInput, RunIn(pair.Root, "compare", "one", "one").Exit);
        Assert.Equal(ExitCodes.InvalidInput, RunIn(pair.Root, "output", "one").Exit);
    }

    [LinuxRecordFact]
    public void Record_Linux_FollowsDirectoryInOrder_AndDoesNotSubstituteSameName()
    {
        using var pair = new RecordPair();
        pair.Save("out", 1);
        pair.Save("real/out", 2, "stdout", "actual");
        Directory.CreateDirectory(Path.Combine(pair.Root, "real", "sub"));
        Directory.CreateSymbolicLink(Path.Combine(pair.Root, "jump"), "real/sub");
        const string path = "jump/../out";
        var show = RunIn(pair.Root, "show", "--json", path);
        Assert.Equal(ExitCodes.Ok, show.Exit);
        Assert.Equal(2, Envelope(show.StdOut).GetProperty("result").GetProperty("duration_ms").GetDouble());
        Assert.Equal(ExitCodes.Ok, RunIn(pair.Root, "compare", path, "real/out").Exit);
        Assert.Equal(ExitCodes.ResultNo, RunIn(pair.Root, "compare", path, "out").Exit);
        var output = OutputReader.Read(Path.Combine(pair.Root, path), "stdout", 0, 4096, null);
        Assert.Equal("actual", output.Text);
        Assert.Equal(Path.Combine(pair.Root, path), output.RecordDir);
        File.WriteAllText(Path.Combine(pair.Root, "real/out", OutputDirectory.Incomplete), "");
        Assert.Equal(ExitCodes.InvalidInput, RunIn(pair.Root, "show", path).Exit);
        Assert.Equal(ExitCodes.Ok, RunIn(pair.Root, "show", "out").Exit);
        File.WriteAllText(Path.Combine(pair.Root, "ordinary"), "keep");
        Assert.Equal(ExitCodes.InvalidInput, RunIn(pair.Root, "show", "ordinary/../out").Exit);
        Assert.Equal(ExitCodes.NotFound, RunIn(pair.Root, "show", "missing/../out").Exit);
    }
}
