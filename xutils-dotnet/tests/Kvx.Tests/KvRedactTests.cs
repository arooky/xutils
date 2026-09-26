using Kvx;

namespace Kvx.Tests;

public class KvRedactTests
{
    [Theory]
    [InlineData("PASSWORD", true)]
    [InlineData("DB_PASSWORD", true)]
    [InlineData("api_key", true)]
    [InlineData("APIKEY", true)]
    [InlineData("TOKEN", true)]
    [InlineData("database.password", true)]
    [InlineData("DB_HOST", false)]
    [InlineData("RETRY", false)]
    public void SensitiveMarkers(string key, bool expected)
        => Assert.Equal(expected, KvRedact.IsSensitive(key));

    [Fact]
    public void DefaultInspect_HidesValues()
        => Assert.Null(KvRedact.Project("DB_HOST", "localhost", verbose: false, reveal: false));

    [Fact]
    public void Verbose_TruncatesLongValues()
    {
        string value = new string('a', 30);
        string? shown = KvRedact.Project("NAME", value, verbose: true, reveal: false);
        Assert.Equal(new string('a', 24) + "…", shown);
    }

    [Fact]
    public void Verbose_SensitiveIsMasked_NotLengthLeaking()
    {
        string? shown = KvRedact.Project("PASSWORD", "super-secret-value", verbose: true, reveal: false);
        Assert.Equal("********", shown);
    }

    [Fact]
    public void Reveal_ReturnsFullEvenIfSensitive()
        => Assert.Equal("super-secret", KvRedact.Project("PASSWORD", "super-secret", verbose: false, reveal: true));
}
