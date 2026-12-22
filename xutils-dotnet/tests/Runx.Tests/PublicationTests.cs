using System.Text.Json.Nodes;
using Runx;

namespace Runx.Tests;

public partial class ShowTests
{
    [Fact]
    public void Publication_SingleWriter_InterruptedMarker_Recover()
    {
        using var pair = new RecordPair();
        pair.Save("before", 1);
        string dir = Path.Combine(pair.Root, "before");
        string path = Path.Combine(dir, "run.json");
        string original = File.ReadAllText(path);
        string spawn = Path.Combine(pair.Root, "spawn");
        using (var locked = OutputDirectory.Open(dir))
        {
            locked.BeginPublication();
            var conflict = Run(["--out", dir, "--", .. Fixtures.TouchMarker(spawn).Tokens()]);
            Assert.Equal(3, conflict.Exit);
            Assert.False(File.Exists(spawn));
            Assert.Equal(original, File.ReadAllText(path));
            AssertInvalid(Run("show", dir, "--json"));
        }
        AssertInvalid(Run("show", dir, "--json"));
        Assert.Equal(3, Run("compare", dir, dir).Exit);
        Assert.Equal(4, Run("--out", dir, "--", Fixtures.Missing).Exit);
        Assert.Equal(original, File.ReadAllText(path));
        AssertInvalid(Run("show", dir, "--json"));
        Assert.Equal(0, Run(["--out", dir, "--tee", "--", .. Fixtures.Echo.Tokens()]).Exit);
        Assert.False(File.Exists(Path.Combine(dir, OutputDirectory.Incomplete)));
        Assert.Equal(0, Run("show", dir).Exit);
        Assert.Equal(0, Run("compare", dir, dir).Exit);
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
