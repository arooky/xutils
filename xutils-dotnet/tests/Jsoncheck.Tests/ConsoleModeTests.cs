using Jsoncheck;

namespace Jsoncheck.Tests;

public class ConsoleModeTests
{
    [Theory]
    [InlineData(true, null, true, false)]
    [InlineData(false, "1", true, false)]
    [InlineData(false, "", false, false)]
    [InlineData(false, null, true, true)]
    public void ColorPriority(bool noColorFlag, string? noColorEnv, bool isTty, bool expected)
        => Assert.Equal(expected, ConsoleMode.ShouldUseColor(noColorFlag, noColorEnv, isTty));
}
