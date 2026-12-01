using System.Text;

namespace XUtils.Cli.Tests;

public sealed class ResponseFileInputTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "xutils-response-" + Guid.NewGuid().ToString("N"));
    public ResponseFileInputTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, recursive: true);
    private sealed class UsageFailure(string message) : Exception(message);
    private static Exception InvalidFile(string message) => new UsageFailure(message);

    [Theory]
    [InlineData("")]
    [InlineData("中文\0\r\n😀")]
    [InlineData("\uFEFF--json\n")]
    public void Stream_PreservesBytesAndOwnership(string value)
    {
        string path = Path.Combine(_root, "中文 空格.rsp");
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        File.WriteAllBytes(path, bytes);
        Stream stream = ResponseFileInput.Open(path, _ => throw new InvalidOperationException("普通文件不能调用异常工厂"));
        using (stream)
        {
            Assert.True(stream.CanRead);
            Assert.False(stream.CanWrite);
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            Assert.Equal(bytes, copy.ToArray());
        }
        Assert.Throws<ObjectDisposedException>(() => stream.ReadByte());
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(bytes.Length, exclusive.Length);
    }

    [Fact]
    public void MissingFile_KeepsIoFailureRatherThanCallingUsageFactory()
    {
        Assert.ThrowsAny<IOException>(() => ResponseFileInput.Open(Path.Combine(_root, "missing"),
            _ => throw new InvalidOperationException("不存在不等于已打开的非普通文件")));
    }

    [Fact]
    public void InvalidHandle_PreservesExactFactoryException_AndClosesOnFailure()
    {
        string path = OperatingSystem.IsWindows() ? "NUL" : _root;
        var expected = new UsageFailure("本工具原异常");
        string? received = null;
        for (int i = 0; i < 64; i++)
        {
            Exception? actual = Record.Exception(() => ResponseFileInput.Open(path, message => { received = message; return expected; }));
            Assert.Same(expected, actual);
        }
        Assert.Equal($"响应文件必须是普通文件：'{path}'", received);
    }

    [Fact]
    public void ThrowingFactory_IsNotWrapped()
    {
        string path = OperatingSystem.IsWindows() ? "NUL" : _root;
        var expected = new InvalidOperationException("工厂失败");
        Assert.Same(expected, Record.Exception(() => ResponseFileInput.Open(path, _ => throw expected)));
    }

    [Fact]
    public void SimultaneousReaders_KeepIndependentPositions()
    {
        string path = Path.Combine(_root, "readers.rsp");
        File.WriteAllBytes(path, [1, 2, 3]);
        using Stream first = ResponseFileInput.Open(path, InvalidFile);
        using Stream second = ResponseFileInput.Open(path, InvalidFile);
        Assert.Equal(1, first.ReadByte());
        Assert.Equal(2, first.ReadByte());
        Assert.Equal(1, second.ReadByte());
    }

    [Fact]
    public void PathReplacement_DoesNotRedirectAnOpenedStream()
    {
        string path = Path.Combine(_root, "identity.rsp"), replacement = Path.Combine(_root, "new.rsp");
        File.WriteAllBytes(path, [1]);
        File.WriteAllBytes(replacement, [2]);
        using Stream stream = ResponseFileInput.Open(path, InvalidFile);
        if (OperatingSystem.IsWindows())
        {
            // Windows替换被共享模式拒绝时可映射为访问拒绝或共享冲突；成功替换仍必须失败。
            Exception? failure = Record.Exception(() => File.Move(replacement, path, overwrite: true));
            Assert.True(failure is IOException or UnauthorizedAccessException, $"应拒绝替换，实际：{failure}");
            Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(path));
        }
        else File.Move(replacement, path, overwrite: true);
        Assert.Equal(1, stream.ReadByte());
    }
}
