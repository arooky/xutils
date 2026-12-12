using System.Text.Json;

namespace Kvx.Tests;

[Collection("KvxConsole")]
public sealed class CheckTests
{
    private const string Marker = "kvx-nondisclosure";

    private static JsonElement Report(CliResult result, int exit, string? error = null)
    {
        Assert.Equal(exit, result.Exit);
        Assert.Empty(result.StdErr);
        Assert.DoesNotContain(Marker, result.StdOut);
        using var doc = JsonDocument.Parse(result.StdOut);
        var envelope = doc.RootElement;
        Assert.Equal("check", envelope.GetProperty("command").GetString());
        Assert.Equal(exit == 0, envelope.GetProperty("ok").GetBoolean());
        if (error is not null) Assert.Equal(error, envelope.GetProperty("error").GetProperty("code").GetString());
        else Assert.Equal(JsonValueKind.Null, envelope.GetProperty("error").ValueKind);
        return envelope.GetProperty("result").Clone();
    }

    [Fact]
    public void Examples_DefaultAllowsExtrasAndEmpty_BothChannelsHideValues()
    {
        using var temp = new FormatAutoCliTests.TempDir();
        string example = temp.Write(".env.example", $"PORT={Marker}\n");
        string file = temp.Write(".env", "PORT=8080\n");
        var help = KvxCli.Run("check", "-h");
        Assert.Contains("kvx check --template .env.example .env", help.StdOut);
        Assert.Contains("--non-empty --reject-extra --type PORT:integer --json", help.StdOut);
        var human = KvxCli.Run("check", "--template", example, file);
        Assert.Equal(0, human.Exit);
        Assert.Equal("配置检查通过\n", human.StdOut);
        var ok = Report(KvxCli.Run("check", "--template", example, file, "--non-empty",
            "--reject-extra", "--type", "PORT:integer", "--json"), 0);
        Assert.True(ok.GetProperty("valid").GetBoolean());
        Assert.DoesNotContain("8080", ok.GetRawText());
        var quiet = KvxCli.RunWithStdin($"PORT=\nOTHER={Marker}\n", "check", "--template", example, "-", "-q");
        Assert.Equal(0, quiet.Exit);
        Assert.Equal("valid\n", quiet.StdOut);
        Assert.Equal(0, KvxCli.RunWithStdin("", "check", "--template", "-", file).Exit);
    }

    [Fact]
    public void AllFailures_DuplicatesOnBothSides_OrderAndLastValue()
    {
        using var temp = new FormatAutoCliTests.TempDir();
        string example = temp.Write("t", $"Z={Marker}\nA=\nPORT=\nB=\nA=\nC=\n");
        string actual = temp.Write("c", $"B=1\nB=\"  \"\nZ={Marker}\nZ=42\nPORT={Marker}\na=\na={Marker}\n");
        string[] args = ["check", "--template", example, actual, "--type", "PORT:integer",
            "--non-empty", "--reject-extra", "--type", "Z:integer", "--type", "A:boolean", "-v"];
        JsonElement report = Report(KvxCli.Run([.. args, "--json", "-q"]), 1, "check_failed");
        Assert.False(report.GetProperty("valid").GetBoolean());
        Assert.Equal("""["A","C"]""", report.GetProperty("missing").GetRawText());
        Assert.Equal("""["B"]""", report.GetProperty("empty").GetRawText());
        Assert.Equal("""["a"]""", report.GetProperty("extra").GetRawText());
        Assert.Equal("""[{"key":"PORT","expected_type":"integer"}]""", report.GetProperty("type_mismatches").GetRawText());
        Assert.Equal("""[{"key":"Z","template_count":1,"actual_count":2},{"key":"A","template_count":2,"actual_count":0},{"key":"B","template_count":1,"actual_count":2},{"key":"a","template_count":0,"actual_count":2}]""",
            report.GetProperty("duplicates").GetRawText());
        var human = KvxCli.Run(args);
        Assert.Equal(1, human.Exit);
        Assert.DoesNotContain(Marker, human.StdOut + human.StdErr);
        Assert.Contains("缺失  A", human.StdOut);
        Assert.Contains("重复  a  模板 0 次  目标 2 次", human.StdOut);
        Assert.Contains("空值  B", human.StdOut);
        Assert.Contains("多余  a", human.StdOut);
        Assert.Contains("类型不符  PORT  要求 integer", human.StdOut);
        Assert.Equal("invalid\n", KvxCli.Run([.. args, "-q"]).StdOut);
        Assert.Equal(1, KvxCli.Run("check", "--template", example, example).Exit);
    }

    [Theory]
    [InlineData("ini", "[db]\r\nport=1\r\n")]
    [InlineData("toml", "[db]\nport=\"123\"\n")]
    [InlineData("yaml", "db:\n  port: '123'\n")]
    public void Dialects_UseQualifiedNamesAndProjectedText(string extension, string body)
    {
        using var temp = new FormatAutoCliTests.TempDir();
        string path = temp.Write("input." + extension, "\uFEFF" + body);
        var result = KvxCli.Run("--format", "auto", "check", "--template", path, path, "--type", "db.port:integer", "--json");
        Assert.True(Report(result, 0).GetProperty("valid").GetBoolean());
        if (extension != "ini")
            Assert.Equal(0, KvxCli.RunWithStdin(body, "check", "--template", "-", path, "--format", extension, "--non-empty").Exit);
    }

    [Theory]
    [InlineData("integer", "-9223372036854775808", true)]
    [InlineData("integer", "9223372036854775808", false)]
    [InlineData("integer", "+001", true)]
    [InlineData("integer", "42\0", false)]
    [InlineData("integer", "1.0", false)]
    [InlineData("number", "1.2e+04", true)]
    [InlineData("number", "1,2", false)]
    [InlineData("number", "NaN", false)]
    [InlineData("number", "1e9999", false)]
    [InlineData("boolean", "true", true)]
    [InlineData("boolean", "False", false)]
    [InlineData("boolean", "true ", false)]
    [InlineData("string", "", true)]
    public void Types_UseInvariantText(string type, string value, bool valid)
    {
        KvDocument template = KvParser.Parse("A=");
        var rules = new CheckRules(false, false, new() { ["A"] = type });
        Assert.Equal(valid, rules.Evaluate(template, KvParser.Parse("A=" + value)).Valid);
    }

    [Theory]
    [InlineData("check", "missing")]
    [InlineData("check", "--template", "a", "--template", "b", "missing")]
    [InlineData("check", "--template", "-", "-")]
    [InlineData("check", "--template", "a.env", "b.toml", "--format", "auto")]
    [InlineData("check", "--template", "a.env", "-", "--format", "auto")]
    [InlineData("check", "--template", "a", "b", "--type", "A:unknown")]
    [InlineData("check", "--template", "a", "b", "--type", "A:number", "--type", "A:string")]
    [InlineData("check", "--template", "a", "b", "--non-empty=false")]
    [InlineData("check", "--template", "a", "b", "--reveal")]
    [InlineData("--reveal", "check", "--template", "a", "b")]
    public void RejectUsageBeforeOpening(params string[] args)
        => Assert.Equal(JsonValueKind.Null, Report(KvxCli.Run(["--json", .. args]), 2, "usage").ValueKind);

    [Fact]
    public void TemplateFirst_ErrorsAreScopedWithoutRawInput()
    {
        using var temp = new FormatAutoCliTests.TempDir();
        string bad = temp.Write("bad.env", $"A=1\n{Marker}\n");
        string missing = Path.Combine(temp.Root, Marker + ".env");
        string good = temp.Write("good.env", "A=\n");
        var r = KvxCli.Run("check", "--template", bad, missing, "-v");
        Assert.Equal(3, r.Exit);
        Assert.Contains("模板第 2 行", r.StdErr);
        Assert.DoesNotContain(Marker, r.StdErr + r.StdOut);
        Report(KvxCli.Run("check", "--template", good, missing, "--json"), 4, "not_found");
        Report(KvxCli.Run("check", "--template", good, bad, "--json"), 3, "invalid_line");
        Report(KvxCli.Run("check", "--template", good, missing, "--type", "B:integer", "--json"), 2, "usage");
    }
}
