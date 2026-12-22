using System.Diagnostics;

namespace Timex;

/// <summary>
/// 单轮超时的私有定时器。Task.Delay单段最多uint.MaxValue-1毫秒，较长TimeSpan分段等待；
/// 剩余时长由单调时钟计算，轮结束时取消并等待定时任务退出，不遗留计时器。
/// </summary>
internal sealed class TimeoutScope : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _completion;
    private readonly long _started;

    internal TimeSpan Timeout { get; }
    private TimeSpan Remaining => Timeout - Stopwatch.GetElapsedTime(_started);
    internal bool Expired => Remaining <= TimeSpan.Zero;

    internal TimeoutScope(CancellationTokenSource target, TimeSpan timeout, TimeSpan? maximumDelay = null)
    {
        TimeSpan limit = maximumDelay ?? TimeSpan.FromMilliseconds(uint.MaxValue - 1d);
        if (limit <= TimeSpan.Zero || limit.TotalMilliseconds > uint.MaxValue - 1d)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumDelay));
        }
        Timeout = timeout;
        _started = Stopwatch.GetTimestamp();
        _completion = CancelWhenDueAsync(target, limit);
    }

    private async Task CancelWhenDueAsync(CancellationTokenSource target, TimeSpan limit)
    {
        try
        {
            while (true)
            {
                TimeSpan remaining = Remaining;
                if (remaining <= TimeSpan.Zero)
                {
                    target.Cancel();
                    return;
                }
                await Task.Delay(remaining > limit ? limit : remaining, _stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // 被计时轮已结束，不再触发本轮超时。
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _completion.GetAwaiter().GetResult(); }
        finally { _stop.Dispose(); }
    }
}
