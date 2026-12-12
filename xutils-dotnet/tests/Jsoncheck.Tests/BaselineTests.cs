using System.Text;
using System.Text.Json;

namespace Jsoncheck.Tests;

public partial class CliTests
{
    [Fact]
    public void BaselineExamples_PreserveDiffAndFileOrder()
    {
        using var dir = new TempDir();
        const string first = """{"api":{"k":7788}}""";
        const string second = """{"api":{"k":"secret"}}""";
        dir.Write("before.json", """{"api":{"k":1}}""");
        dir.Write("first.json", first);
        dir.Write("second.json", second);
        dir.Write("rows.jsonl", first + "\r\n" + second);
        var result = RunInCwd(dir.Root, "--baseline", "before.json", "first.json", "second.json", "--json");
        Assert.Equal(1, result.Exit);
        Assert.Empty(result.StdErr);
        var rows = Jsonl(result.StdOut);
        Assert.Equal(2, rows.Length);
        Assert.Equal("baseline", rows[0].GetProperty("command").GetString());
        Assert.Equal("first.json", rows[0].GetProperty("source").GetString());
        Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("record_line").ValueKind);
        Assert.True(rows[0].GetProperty("ok").GetBoolean());
        Assert.Equal("structure_mismatch", rows[1].GetProperty("error").GetProperty("code").GetString());
        var pair = RunInCwd(dir.Root, "diff", "before.json", "second.json", "--structure", "--json");
        Assert.Equal(Envelope(pair.StdOut).GetProperty("result").GetRawText(), rows[1].GetProperty("result").GetRawText());
        Assert.DoesNotContain("secret", result.StdOut);
        Assert.DoesNotContain("7788", result.StdOut);
        var human = RunInCwd(dir.Root, "--baseline", "before.json", "--input-format", "jsonl", "--pointer", "/api", "rows.jsonl");
        Assert.Equal(1, human.Exit);
        Assert.Equal("\"rows.jsonl\" 第 1 行  结构相同\n\"rows.jsonl\" 第 2 行  结构不同，共 1 处变化\n类型变化 \"/api/k\"  number -> string\n", human.StdOut);
    }

    [Fact]
    public void Baseline_JsonlContinuesWithBadRowsAndNoLeak()
    {
        using var dir = new TempDir();
        var file = dir.Write("基准", """{"a/b":true}""");
        byte[] data = [.. """{"a/b":false}"""u8, 10, 10, 0xff, 10, 0xef, 0xbb, 0xbf, .. "{}\n"u8,
            .. "{\"a/b\":0,\"a/b\":\"secret\"}\n{\"a/b\":\"secret\",bad}\n{}\n{\"a/b\":true}"u8];
        string[] args = ["--baseline", file, "--input-format", "jsonl", "--pointer", "/a~1b"];
        var r = RunProcess(data, [.. args, "--json", "-v", "-"]);
        Assert.Equal(3, r.Exit);
        Assert.Empty(r.StdErr);
        Assert.DoesNotContain("secret", r.StdOut);
        var rows = Jsonl(r.StdOut);
        Assert.Equal(8, rows.Length);
        for (int i = 0; i < rows.Length; i++)
        {
            Assert.Equal(i + 1, rows[i].GetProperty("record_line").GetInt64());
            Assert.Equal("-", rows[i].GetProperty("source").GetString());
        }
        Assert.Equal("invalid_encoding", rows[2].GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("ambiguous_pointer", rows[4].GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("missing", rows[6].GetProperty("result").GetProperty("changes")[0].GetProperty("kind").GetString());
        Assert.Equal("equal\nerror\nerror\nerror\nerror\nerror\ndifferent\nequal\n", RunProcess(data, [.. args, "-q"]).StdOut);
        Assert.Empty(RunWithStdin("", [.. args, "--json"]).StdOut);
        Assert.Equal(3, RunWithStdin("{}\n{}", "--baseline", file).Exit);
    }

    [Fact]
    public void Baseline_InvalidBaseStopsBeforeTargets_CandidatesRecover()
    {
        using var dir = new TempDir();
        dir.Write("bad", """{"a":1,"\u0061":"secret"}""");
        dir.Write("good", "{}");
        var bad = RunInCwd(dir.Root, "--baseline", "bad", "missing", "--json");
        Assert.Equal(3, bad.Exit);
        Assert.Equal("duplicate_keys", Envelope(bad.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.DoesNotContain("secret", bad.StdOut);
        var mixed = RunInCwd(dir.Root, "--baseline", "good", "missing", "bad", "good", "-q");
        Assert.Equal(4, mixed.Exit);
        Assert.Equal("error\nerror\nequal\n", mixed.StdOut);
        Assert.Equal(3, RunInCwd(dir.Root, "--baseline", "good", "--pointer", "/missing", "missing").Exit);
    }

    [Theory]
    [InlineData("--baseline", "-")]
    [InlineData("--baseline", "a", "--baseline", "b")]
    [InlineData("--baseline", "a", "b", "-")]
    [InlineData("--baseline", "a", "--get", "/a")]
    [InlineData("--baseline", "a", "--man")]
    [InlineData("--baseline", "a", "diff", "--structure")]
    [InlineData("--baseline", "a", "--input-format", "auto")]
    public void Baseline_IncompatibleBeforeIO(params string[] args)
    {
        var result = Run(["--json", .. args]);
        Assert.Equal(2, result.Exit);
        Assert.Equal("baseline", Envelope(result.StdOut).GetProperty("command").GetString());
    }

    [Theory]
    [InlineData("""{"\uD800":0}""")]
    [InlineData("""{"a":[{"\udfff":"secret"}]}""")]
    [InlineData("[\r\n\"\\ud800a\"]")]
    [InlineData("\"\\ud801\\ud801\"")]
    public void Unicode_OrphanSurrogates_AreStructuredFailures(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        var dom = JsonChecker.Check(bytes, "-", pretty: true);
        Assert.False(dom.Valid);
        foreach (int block in new[] { 3, 4, 9, 16, 65536 })
            Assert.Equal(dom, CommandRuntime.ValidateStream(new MemoryStream(bytes), "-", null, block));
        Assert.Equal("invalid_json", Assert.Throws<JsoncheckException>(() => StructureDiff.Parse(bytes, "测试")).Code);
        Assert.Equal(1, RunWithStdin(value, "--json", "--get", "").Exit);
        Assert.Equal(1, RunWithStdin(value, "--pretty", "--sort-keys").Exit);
        Assert.Equal(1, RunWithStdin("\"\\uD800\"\n{}", "--input-format", "jsonl").Exit);
        Assert.Equal(0, RunWithStdin("""["\\ud800","\uD834\uDD1E"]""", "--pretty").Exit);
    }

    [Fact]
    public void LargeStream_CountersCrossInt32()
    {
        var validation = new JsonValidation("-", null);
        var padding = new byte[1024 * 1024];
        Array.Fill(padding, (byte)' ');
        for (int i = 0; i < 2048; i++)
            Assert.Equal(padding.Length, validation.Consume(padding, 0, false));
        validation.Consume("?"u8, 0, true);
        var result = validation.Finish();
        Assert.False(result.Valid);
        Assert.Equal(2147483649L, result.Bytes);
        Assert.Equal(2147483649L, result.Column);
    }
}
