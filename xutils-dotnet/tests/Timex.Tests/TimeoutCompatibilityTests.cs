using System.Text.Json;
using Timex;

namespace Timex.Tests;

public class TimeoutCompatibilityTests
{
    [Fact]
    public async Task LongValidTimeout_AllowsShortCommandToFinish()
    {
        var child = Fixtures.Echo;
        RunTiming timing = await CommandTimer.ExecuteOnceAsync(child.File, child.Args,
            TimeSpan.FromMinutes(100_000), 1, CancellationToken.None);
        Assert.Equal(0, timing.ExitCode);
    }
    [Fact]
    public void SegmentedDeadline_ExpiresAcrossMultipleChunks()
    {
        using var target = new CancellationTokenSource();
        using var deadline = new TimeoutScope(target, TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(5));
        Assert.True(target.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Dispose_LongDeadline_DoesNotCancelFinishedRun()
    {
        using var target = new CancellationTokenSource();
        using (new TimeoutScope(target, TimeSpan.FromMinutes(100_000))) { }
        Assert.False(target.IsCancellationRequested);
    }
}
