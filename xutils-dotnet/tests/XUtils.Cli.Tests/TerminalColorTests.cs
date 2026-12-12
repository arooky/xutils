namespace XUtils.Cli.Tests;

public class TerminalColorTests
{
    [Fact]
    public void PreservesExistingFlagEnvironmentAndTtyTruthTable()
    {
        foreach (bool disabled in new[] { false, true })
        foreach (string? env in new string?[] { null, "", "0", " ", "1" })
        foreach (bool tty in new[] { true, false })
        {
            bool expected = !disabled && string.IsNullOrEmpty(env) && tty;
            Assert.Equal(expected, TerminalColor.Enabled(disabled, env, tty));
        }
        Assert.False(TerminalColor.Stdout(true));
        Assert.False(TerminalColor.Stderr(true));
    }
}
