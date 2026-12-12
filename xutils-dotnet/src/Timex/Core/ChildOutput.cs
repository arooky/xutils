using System.Buffers;
using System.Diagnostics;

namespace Timex;

/// <summary>一次计时共用两个原字节目标。默认继承时不创建此对象。</summary>
internal sealed class ChildOutput : IDisposable
{
    private readonly Stream stdout;
    private readonly Stream stderr;
    private volatile bool failed;

    private ChildOutput(Stream stdout, Stream stderr) => (this.stdout, this.stderr) = (stdout, stderr);

    internal static ChildOutput Discard() => new(Stream.Null, Stream.Null);

    internal static ChildOutput Create(string directory)
    {
        if (!Directory.Exists(directory)) throw TimexException.ChildOutputError();
        string outPath = Path.Combine(directory, "stdout.bin");
        string errPath = Path.Combine(directory, "stderr.bin");
        // 常见冲突在创建任何文件前报告。最终仍以排他创建为准，防止检查和创建之间发生替换。
        if (Path.Exists(outPath) || Path.Exists(errPath)) throw TimexException.ChildOutputError();
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 1,
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            var output = new FileStream(outPath, options);
            try { return new ChildOutput(output, new FileStream(errPath, options)); }
            catch { output.Dispose(); throw; }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw TimexException.ChildOutputError();
        }
    }

    internal bool Failed => failed;

    internal Task Drain(Process process, CancellationTokenSource activity)
    {
        // 匿名管道的同步读取可能阻塞。两个专用读者互不等待，也不占用超时和取消使用的线程池。
        Task Start(Stream source, Stream target) => Task.Factory.StartNew(
            () => Transfer(source, target, activity), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        return Task.WhenAll(Start(process.StandardOutput.BaseStream, stdout),
                            Start(process.StandardError.BaseStream, stderr));
    }

    private void Transfer(Stream source, Stream target, CancellationTokenSource activity)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            using (source)
            {
                while (!activity.IsCancellationRequested)
                {
                    int count = source.Read(buffer);
                    if (count == 0 || activity.IsCancellationRequested) break;
                    target.Write(buffer, 0, count);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // 一侧写入失败不能放任子进程在已无人读取的管道上等待。
            if (!activity.IsCancellationRequested)
            {
                failed = true;
                try { activity.Cancel(); }
                catch (ObjectDisposedException) { } // 后代持管超过收尾期限，计时线程已报告失败。
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    public void Dispose()
    {
        try { stdout.Dispose(); }
        finally { stderr.Dispose(); }
    }
}
