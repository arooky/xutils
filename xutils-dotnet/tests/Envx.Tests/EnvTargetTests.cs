namespace Envx.Tests;

public class EnvTargetTests
{
    [Theory]
    [InlineData("process")]
    [InlineData("user")]
    [InlineData("machine")]
    public void Parse_KnownLowercase_ReturnsToken(string raw)
        => Assert.Equal(raw, EnvTarget.Parse(raw));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Process")]
    [InlineData("PROCESS")]
    [InlineData("foo")]
    [InlineData("no-such")]
    public void Parse_Unknown_ReturnsNull(string? raw)
        => Assert.Null(EnvTarget.Parse(raw));

    [Fact]
    public void ToBcl_Process_IsProcess()
        => Assert.Equal(EnvironmentVariableTarget.Process, EnvTarget.ToBcl(EnvTarget.Process));

    [Fact]
    public void EnsureSupported_Process_DoesNotThrow()
        => EnvTarget.EnsureSupported(EnvTarget.Process);

    [Fact]
    public void EnsureSupported_User_NonWindows_ThrowsUnsupported()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        EnvxException ex = Assert.Throws<EnvxException>(() => EnvTarget.EnsureSupported(EnvTarget.User));
        Assert.Equal("unsupported_target", ex.Code);
        Assert.Equal(ExitCodes.InvalidInput, ex.ExitCode);
    }
}
