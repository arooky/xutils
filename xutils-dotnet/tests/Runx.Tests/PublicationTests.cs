using System.Text.Json.Nodes;
using Runx;

namespace Runx.Tests;

public partial class ShowTests
{
    [Fact]
    public void Publication_SingleWriter_InterruptedMarker_IsNotReused()
    {
        using var pair = new RecordPair();
        string dir = Directory.CreateDirectory(Path.Combine(pair.Root, "interrupted")).FullName;
        string spawn = Path.Combine(pair.Root, "spawn");
        using (var locked = OutputDirectory.Open(dir))
        {
            locked.BeginPublication();
            var conflict = Run(["--out", dir, "--", .. Fixtures.TouchMarker(spawn).Tokens()]);
            Assert.Equal(3, conflict.Exit);
            Assert.False(File.Exists(spawn));
            AssertInvalid(Run("show", dir, "--json"));
        }
        AssertInvalid(Run("show", dir, "--json"));
        Assert.Equal(3, Run("compare", dir, dir).Exit);
        Assert.Equal(3, Run(["--out", dir, "--tee", "--", .. Fixtures.TouchMarker(spawn).Tokens()]).Exit);
        Assert.False(File.Exists(spawn));
        Assert.Equal(Path.Combine(dir, OutputDirectory.Incomplete), Assert.Single(Directory.GetFileSystemEntries(dir)));
        string fresh = Path.Combine(pair.Root, "fresh");
        Assert.Equal(0, Run(["--out", fresh, "--tee", "--", .. Fixtures.Echo.Tokens()]).Exit);
        Assert.False(File.Exists(Path.Combine(fresh, OutputDirectory.Incomplete)));
        Assert.Equal(0, Run("show", fresh).Exit);
        Assert.Equal(0, Run("compare", fresh, fresh).Exit);
    }

    [Theory]
    [InlineData("stdout")]
    [InlineData("stderr")]
    [InlineData("run.json")]
    [InlineData(OutputDirectory.Incomplete)]
    public void Publication_DryRunDoesNotReserve_RealRunRechecks(string name)
    {
        using var pair = new RecordPair();
        string dir = Directory.CreateDirectory(Path.Combine(pair.Root, "record")).FullName;
        string spawn = Path.Combine(pair.Root, "spawn");
        string[] args = ["--out", dir, "--json", "--", .. Fixtures.TouchMarker(spawn).Tokens()];
        Assert.Equal(0, Run(["--dry-run", .. args]).Exit);
        Assert.Empty(Directory.GetFileSystemEntries(dir));
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, "original");
        foreach (var result in new[] {Run(["--dry-run", .. args]), Run(args)})
        {
            Assert.Equal(3, result.Exit);
            var error = Envelope(result.StdOut).GetProperty("error");
            Assert.Equal("invalid_out", error.GetProperty("code").GetString());
            Assert.Contains(name, error.GetProperty("message").GetString());
            Assert.Contains("新目录", error.GetProperty("message").GetString());
            Assert.False(File.Exists(spawn));
            Assert.Equal(path, Assert.Single(Directory.GetFileSystemEntries(dir)));
            Assert.Equal("original", File.ReadAllText(path));
        }
    }

    [Fact]
    public void Publication_NonEmptyMarkerIsProtected()
    {
        using var pair = new RecordPair();
        string marker = Path.Combine(pair.Root, OutputDirectory.Incomplete);
        File.WriteAllText(marker, "private");
        Assert.Equal(3, Run(["--out", pair.Root, "--", .. Fixtures.Echo.Tokens()]).Exit);
        Assert.Equal("private", File.ReadAllText(marker));
        Assert.False(File.Exists(Path.Combine(pair.Root, "stdout")));
    }

    [Theory]
    [InlineData("stdout")]
    [InlineData("stderr")]
    public void SameLengthChange_BothStreamsCheckedBeforeRaw(string stream)
    {
        using var pair = new RecordPair();
        string dir = pair.Root;
        string payload = Path.Combine(dir, "payload");
        File.WriteAllText(payload, "ABCD");
        Assert.Equal(0, Run(["--out", dir, "--", .. Fixtures.CopyFiles(payload, payload).Tokens()]).Exit);
        string path = Path.Combine(dir, stream);
        byte[] bytes = File.ReadAllBytes(path);
        bytes[0] ^= 1;
        File.WriteAllBytes(path, bytes);
        AssertInvalid(Run("show", dir, "--json"));
        AssertInvalid(Run("show", dir, "--tail-bytes", "1", "--json"));
        Assert.Equal(3, Run("compare", dir, dir).Exit);
        AssertInvalid(Run("compare", dir, Path.Combine(dir, "missing"), "--byte-diff", "--json"));
        Assert.Throws<RunxException>(() => OutputReader.Read(dir, "stdout", 0, null,
            (_, _) => Assert.Fail("验证失败前不得写出任何原字节")));
    }

    [Fact]
    public void RejectMissingMalformedOrDowngradedDigest()
    {
        using var pair = new RecordPair();
        Assert.Equal(0, Run(["--out", pair.Root, "--", .. Fixtures.Echo.Tokens()]).Exit);
        string path = Path.Combine(pair.Root, "run.json");
        var record = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal(64, record["stdout_sha256"]!.GetValue<string>().Length);
        record["record_version"] = 1;
        File.WriteAllText(path, record.ToJsonString());
        AssertInvalid(Run("show", pair.Root, "--json"));
        record["record_version"] = 2;
        record["stdout_sha256"] = new string('z', 64);
        File.WriteAllText(path, record.ToJsonString());
        AssertInvalid(Run("show", pair.Root, "--json"));
        record.AsObject().Remove("stdout_sha256");
        File.WriteAllText(path, record.ToJsonString());
        AssertInvalid(Run("show", pair.Root, "--json"));
    }
}
