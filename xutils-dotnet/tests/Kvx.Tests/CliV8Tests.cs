using Kvx;
namespace Kvx.Tests;

[Collection("KvxConsole")]
public sealed class CliV8Tests
{
    [Fact]
    public void LiteralAtAndDashPaths_AfterSeparator()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kvx-v08-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string old = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = dir;
            File.WriteAllText("@config", "NAME=value");
            File.WriteAllText("--quiet", "NAME=value");
            Assert.Equal(0, KvxCli.Run("inspect", "--", "@config").Exit);
            Assert.Equal(0, KvxCli.Run("get", "--", "--quiet", "NAME").Exit);
        }
        finally { Environment.CurrentDirectory = old; Directory.Delete(dir, true); }
    }

    [Fact]
    public void ResponseFiles_KeepOuterCommandAndValueContext()
    {
        string dir = Path.Combine(Path.GetTempPath(), "kvx-v08-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string old = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = dir;
            File.WriteAllText("data.ini", "[inspect]\nNAME=value\n");
            File.WriteAllText("part.rsp", "--section inspect data.ini NAME");
            File.WriteAllText("nested.rsp", "@part.rsp");
            Assert.Equal(0, KvxCli.Run("get", "@nested.rsp").Exit);
            File.WriteAllText("value.rsp", "inspect");
            Assert.Equal(0, KvxCli.Run("get", "--section", "@value.rsp", "data.ini", "NAME").Exit);
            File.WriteAllText("loop.rsp", "@loop.rsp");
            Assert.Equal(2, KvxCli.Run("inspect", "@loop.rsp").Exit);
            File.WriteAllText("bad.rsp", "--json=garbage");
            Assert.Equal(2, KvxCli.Run("get", "@bad.rsp", "data.ini", "NAME").Exit);
        }
        finally { Environment.CurrentDirectory = old; Directory.Delete(dir, true); }
    }

    [Fact]
    public void OnlyRevealShowsCompleteUnicode()
    {
        string value = new string('中', 23) + "😀结束";
        var doc = new KvDocument([new KvAssignment("NAME", "", value, 1, 1)]);
        Assert.DoesNotContain("中", InspectResult.From("-", doc, false).ToHumanBlock(false, true));
        Assert.Contains(value, InspectResult.From("-", doc, true).ToHumanBlock(false, true));
    }
}
