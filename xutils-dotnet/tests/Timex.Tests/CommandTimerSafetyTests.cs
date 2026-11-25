using Timex;

namespace Timex.Tests;

public class CommandTimerSafetyTests
{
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
