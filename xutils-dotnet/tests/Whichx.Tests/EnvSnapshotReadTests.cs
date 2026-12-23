using Whichx;

namespace Whichx.Tests;

public class EnvSnapshotReadTests
{
    [Fact]
    public void ReplacingPathAfterOpen_DoesNotChangeReadTarget()
    {
        using var temp = new TempPath();
        string path = Path.Join(temp.Root, "快照.json");
        File.WriteAllText(path, """{"path":"first"}""");
        using var input = RegularFileProbe.OpenSnapshot(path);
        File.Move(path, Path.Join(temp.Root, "old.json"));
        File.WriteAllText(path, """{"path":"second"}""");

        var data = EnvSnapshot.ReadBytes(input, path);
        Assert.Equal("""{"path":"first"}""", EnvSnapshot.Decode(data.Span));
        Assert.Equal("second", EnvSnapshot.Load(path).Path);
    }

    [UnixOnlyFact]
    public void LinkThenParent_UsesKernelResolutionForCheckAndRead()
    {
        using var temp = new TempPath();
        string target = temp.Dir("target");
        string sub = Directory.CreateDirectory(Path.Join(target, "sub")).FullName;
        Directory.CreateSymbolicLink(Path.Join(temp.Root, "link"), sub);
        File.WriteAllText(Path.Join(temp.Root, "env.json"), """{"path":"wrong"}""");
        File.WriteAllText(Path.Join(target, "env.json"), """{"path":"correct"}""");

        string file = Path.Join(temp.Root, "link", "..", "env.json");
        Assert.Equal("correct", EnvSnapshot.Load(file).Path);
    }

    [Fact]
    public void ExclusiveLock_RejectsReadWithoutWaitingAndReleasesHandle()
    {
        using var temp = new TempPath();
        string path = Path.Join(temp.Root, "env.json");
        File.WriteAllText(path, """{"path":"ok"}""");
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var error = Assert.Throws<WhichxException>(() => EnvSnapshot.Load(path));
            Assert.Equal("invalid_env_file", error.Code);
        }
        Assert.Equal("ok", EnvSnapshot.Load(path).Path);
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public void GrowthBeyondLimit_StopsAfterOneExtraByte()
    {
        using var input = new ResizingStream(4096, EnvSnapshot.MaxBytes + 512);
        var error = Assert.Throws<WhichxException>(() => EnvSnapshot.ReadBytes(input, "env.json"));
        Assert.Equal("invalid_env_file", error.Code);
        Assert.Equal(EnvSnapshot.MaxBytes + 1, input.Position);
    }

    [Theory]
    [InlineData(4096, EnvSnapshot.MaxBytes)]
    [InlineData(EnvSnapshot.MaxBytes + 1, 8193)]
    public void LengthChangesDuringRead_UsesActualBytesThroughEof(int initial, int final)
    {
        using var input = new ResizingStream(initial, final);
        Assert.Equal(final, EnvSnapshot.ReadBytes(input, "env.json").Length);
        Assert.Equal(final, input.Position);
    }

    // 第一次短读后立即改变长度，不依赖线程调度或文件系统时序。
    private sealed class ResizingStream : MemoryStream
    {
        private readonly int _final;

        public ResizingStream(int initial, int final)
            : base(Math.Max(initial, final))
        {
            SetLength(initial);
            _final = final;
        }

        public override int Read(Span<byte> buffer)
        {
            bool first = Position == 0;
            int n = base.Read(buffer[..Math.Min(4093, buffer.Length)]);
            if (first) SetLength(_final);
            return n;
        }
    }
}
