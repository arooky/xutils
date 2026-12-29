using Runx;

namespace Runx.Tests;

public class RecordingStageTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("runx-stage-");

    public void Dispose() => dir.Delete(recursive: true);

    // 模拟挂载盘仍可写入、刷盘成功，但取回原句柄长度时文件名已经失效。
    private sealed class MissingLength : MemoryStream
    {
        private bool flushed;

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            var result = base.FlushAsync(cancellationToken);
            flushed = true;
            return result;
        }

        public override long Length => flushed ? throw new FileNotFoundException() : base.Length;
    }

    [Fact]
    public async Task MissingLength_AfterChildExited_IsNotAStartFailure()
    {
        using var output = OutputDirectory.Open(dir.FullName);
        output.BeginPublication();
        await Assert.ThrowsAsync<FileNotFoundException>(() => CommandRunner.ExecuteAsync(
            Fixtures.Echo.Tokens(), dir.FullName, "stdout", "stderr", null, CancellationToken.None,
            outputDirectory: output, captureFactory: _ => new MissingLength()));
        Assert.Equal(RecordingStage.Verify, output.Stage);
        var error = new RunxException("output_io", "读取长度失败", ExitCodes.ResultNo).ForRecording(output.Stage);
        Assert.Equal("output_io", error.Code);
        Assert.Equal(1, error.ExitCode);
        Assert.Contains("命令已启动", error.Message);
        Assert.Contains("校验", error.Message);
        Assert.Contains("不要自动重跑", error.Message);
        Assert.True(File.Exists(Path.Combine(dir.FullName, OutputDirectory.Incomplete)));
        Assert.False(File.Exists(Path.Combine(dir.FullName, "run.json")));
    }
}
