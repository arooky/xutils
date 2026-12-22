using Timex;

namespace Timex.Tests;

public class CommandTimerSafetyTests
{
    // 若走进 Process.Start，不存在的命令必然先报 command_not_found。
    // 可据此区分「根本不启动」与「启动后被取消」，无需和子进程抢时序。
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledBeforeStart_TakesPriorityOverExpiredTimeoutAndMissingCommand(bool resources)
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CommandTimer.ExecuteOnceAsync(
            Fixtures.Missing, [], TimeSpan.Zero, 1, cancelled.Token, resources));
    }

    [Fact]
    public async Task ExpiredBeforeStart_DoesNotTryToExecuteMissingCommand()
    {
        TimexException error = await Assert.ThrowsAsync<TimexException>(() => CommandTimer.ExecuteOnceAsync(
            Fixtures.Missing, [], TimeSpan.Zero, 1, CancellationToken.None));
        Assert.Equal("timeout", error.Code);
        Assert.Equal(124, error.ExitCode);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public async Task CancelledAtBoundary_NeverStartsAnotherRound(int warmup, bool auto)
    {
        using var cancelled = new CancellationTokenSource();
        var starts = new List<int>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CommandTimer.ExecuteAsync(
            Fixtures.Missing, [], 3, warmup, null, cancelled.Token,
            sampling: auto ? new SamplingBudget(1000, 3) : null,
            run: (index, _, _) =>
            {
                starts.Add(index);
                cancelled.Cancel();
                return Task.FromResult(new MeasuredRun(new RunTiming(index, 1, 0), 1));
            }));
        Assert.Equal([warmup == 0 ? 1 : 0], starts);
    }

    [Fact]
    public async Task LargeRequestedRunCount_ReachesFirstRunWithoutAllocatingAllTimings()
    {
        int invoked = 0;
        await Assert.ThrowsAsync<OperationCanceledException>(() => CommandTimer.ExecuteAsync(
            "未实际执行的夹具", [], int.MaxValue, 0, null, CancellationToken.None,
            run: (_, _, _) =>
            {
                invoked++;
                throw new OperationCanceledException();
            }));
        Assert.Equal(1, invoked);
    }
}
