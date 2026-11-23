using System.Text.Json;
namespace Gitwhy.Tests;
public class StrictRangeTests
{
    [Theory]
    [InlineData(" 1:2")]
    [InlineData("1:2 ")]
    [InlineData("\t1:2")]
    public void Lines_OuterWhitespace_IsInvalidBeforeGit(string range)
    {
        var result=CliTests.Run("--json","--lines",range,"unused.txt");
        Assert.Equal(3,result.Exit);
        using var doc=JsonDocument.Parse(result.StdOut);
        Assert.Equal("invalid_lines",doc.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(result.StdErr);
    }
}
