using System.Diagnostics;
using Runx;

namespace Runx.Tests;

/// <summary>输出替换、失败释放与固定目录句柄回归；链接实跑另由进程验收覆盖。</summary>
public class OutputDirectoryTests
{
    [Theory]
    [InlineData("write")]
    [InlineData("flush")]
    [InlineData("close")]
    [InlineData("write-limit")]
    [InlineData("flush-limit")]
    [InlineData("close-limit")]
    public async Task CaptureFault_Propagates_AndDisposesBothStreams(string failure)
    {
        var first = new FailingCapture(failure);
        var second = new FailingCapture("");
        await Assert.ThrowsAsync<IOException>(() => CommandRunner.ExecuteAsync(
            Fixtures.Echo.Tokens(), null, "stdout", "stderr", null, CancellationToken.None,
            captureFactory: path => path == "stdout" ? first : second));
        Assert.True(first.Closed);
        Assert.True(second.Closed);
    }

    [Theory]
    [InlineData(false, "stdout")]
    [InlineData(true, "stdout")]
    [InlineData(false, "stderr")]
    [InlineData(true, "stderr")]
    public async Task CaptureFault_WithPipeBackpressure_DoesNotWaitForOtherStream(bool tee, string failedStream)
    {
        string dir = Directory.CreateTempSubdirectory("runx-output-backpressure-").FullName;
        try
        {
            string payload = Path.Combine(dir, "payload");
            string empty = Path.Combine(dir, "empty");
            await File.WriteAllBytesAsync(payload, new byte[2_000_000]);
            await File.WriteAllBytesAsync(empty, []);
            var first = new FailingCapture(failedStream == "stdout" ? "write-limit" : "");
            var second = new FailingCapture(failedStream == "stderr" ? "write-limit" : "");
            var fixture = failedStream == "stdout" ? Fixtures.CopyFiles(payload) : Fixtures.CopyFiles(empty, payload);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var elapsed = Stopwatch.StartNew();
            await Assert.ThrowsAsync<IOException>(() => CommandRunner.ExecuteAsync(
                fixture.Tokens(), null, "stdout", "stderr", null, cancellation.Token, tee: tee,
                captureFactory: path => path == "stdout" ? first : second));
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(8), elapsed.Elapsed.ToString());
            Assert.True(first.Closed);
            Assert.True(second.Closed);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task UnrelatedCaptureArgumentError_IsNotClassifiedAsIo()
    {
        var first = new FailingCapture("write-argument");
        var second = new FailingCapture("");
        var error = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => CommandRunner.ExecuteAsync(
            Fixtures.Echo.Tokens(), null, "stdout", "stderr", null, CancellationToken.None,
            captureFactory: path => path == "stdout" ? first : second));
        Assert.Equal("buffer", error.ParamName);
        Assert.True(first.Closed);
        Assert.True(second.Closed);
    }

    private sealed class FailingCapture(string failure) : MemoryStream
    {
        internal bool Closed { get; private set; }
        private Exception Failure => failure.EndsWith("-limit", StringComparison.Ordinal)
            ? new ArgumentOutOfRangeException("value", "合成文件大小限额")
            : failure == "write-argument" ? new ArgumentOutOfRangeException("buffer") : new IOException("合成捕获失败");
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            => failure.StartsWith("write", StringComparison.Ordinal) ? ValueTask.FromException(Failure) : base.WriteAsync(buffer, cancellationToken);
        public override Task FlushAsync(CancellationToken cancellationToken)
            => failure.StartsWith("flush", StringComparison.Ordinal) ? Task.FromException(Failure) : base.FlushAsync(cancellationToken);
        protected override void Dispose(bool disposing)
        {
            Closed = true;
            base.Dispose(disposing);
            if (failure.StartsWith("close", StringComparison.Ordinal)) throw Failure;
        }
    }

    [Fact]
    public void Capture_ReplacesEntry_WithoutWritingOldOpenFile()
    {
        string dir = Directory.CreateTempSubdirectory("runx-output-").FullName;
        try
        {
            string path = Path.Combine(dir, "stdout");
            File.WriteAllText(path, "protected");
            using var old = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using (var output = OutputDirectory.Open(dir))
            {
                if (OperatingSystem.IsWindows())
                {
                    // Windows MoveFileEx 不保证替换仍有打开句柄的目标；拒绝必须保全旧数据。
                    Assert.Throws<UnauthorizedAccessException>(() => output.CreateCapture("stdout"));
                }
                else
                {
                    using var capture = output.CreateCapture("stdout");
                    capture.Write("new"u8);
                    capture.Flush();
                }
                Assert.Equal("protected", new StreamReader(old, leaveOpen: true).ReadToEnd());
                old.Dispose();
                if (OperatingSystem.IsWindows())
                {
                    using var capture = output.CreateCapture("stdout");
                    capture.Write("new"u8);
                }
            }
            Assert.Equal("new", File.ReadAllText(path));
            Assert.Empty(Directory.GetFiles(dir, ".runx-*.tmp"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task SecondCaptureFailure_DoesNotSpawn_AndReleasesFirst()
    {
        string dir = Directory.CreateTempSubdirectory("runx-output-fail-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "stderr"));
            string marker = Path.Combine(dir, "spawned");
            Exception error = await Assert.ThrowsAnyAsync<Exception>(() => CommandRunner.ExecuteAsync(
                Fixtures.TouchMarker(marker).Tokens(), dir, Path.Combine(dir, "stdout"),
                Path.Combine(dir, "stderr"), null, CancellationToken.None));
            Assert.True(error is IOException or UnauthorizedAccessException);
            Assert.False(File.Exists(marker));
            using var exclusive = new FileStream(Path.Combine(dir, "stdout"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.Empty(Directory.GetFiles(dir, ".runx-*.tmp"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void ReplaceFailure_RemovesTemporary_AndPreservesDirectory()
    {
        string dir = Directory.CreateTempSubdirectory("runx-output-replace-").FullName;
        try
        {
            string target = Path.Combine(dir, "stdout");
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, "protected"), "keep");
            using (var output = OutputDirectory.Open(dir))
            {
                Exception error = Assert.ThrowsAny<Exception>(() => output.CreateCapture("stdout"));
                Assert.True(error is IOException or UnauthorizedAccessException);
            }
            Assert.Equal("keep", File.ReadAllText(Path.Combine(target, "protected")));
            Assert.Empty(Directory.GetFiles(dir, ".runx-*.tmp"));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void DirectoryHandle_PreventsWindowsRename_OrAnchorsUnixRename()
    {
        string root = Directory.CreateTempSubdirectory("runx-output-anchor-").FullName;
        string path = Path.Combine(root, "out");
        string moved = Path.Combine(root, "moved");
        try
        {
            using (var output = OutputDirectory.Open(path, create: true))
            {
                if (OperatingSystem.IsWindows())
                    Assert.Throws<IOException>(() => Directory.Move(path, moved));
                else
                {
                    Directory.Move(path, moved);
                    Directory.CreateDirectory(path);
                }
                using var file = output.CreateCapture("stdout");
                file.Write("anchored"u8);
            }
            Assert.Equal("anchored", File.ReadAllText(Path.Combine(OperatingSystem.IsWindows() ? path : moved, "stdout")));
            if (!OperatingSystem.IsWindows()) Assert.Empty(Directory.GetFiles(path));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
