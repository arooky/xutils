namespace Envx.Tests;

public class EnvNameTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_IsInvalid(string? name)
        => Assert.Equal("name is empty", EnvName.InvalidReason(name));

    [Fact]
    public void EqualsSign_IsInvalid()
        => Assert.Equal("name contains '='", EnvName.InvalidReason("FOO=bar"));

    [Fact]
    public void Nul_IsInvalid()
        => Assert.Equal("name contains NUL", EnvName.InvalidReason("FOO\0BAR"));

    [Theory]
    [InlineData("PATH")]
    [InlineData("-")]
    [InlineData("--demo")]
    public void ValidName(string name)
        => Assert.Null(EnvName.InvalidReason(name));
}
