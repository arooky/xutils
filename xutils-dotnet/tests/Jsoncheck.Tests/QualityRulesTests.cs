using System.Text;
using System.Text.Json;

namespace Jsoncheck.Tests;

public partial class CliTests
{
    private const string Rules = """{"schema":"jsoncheck.rules.v1","assertions":["string:/service","number:/status"]}""";

    [Fact]
    public void QualityRules_MatchInlineAcrossFilesAndOutputModes()
    {
        using var dir = new TempDir();
        string rules = dir.WriteBytes("私有 规则.json", [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes(Rules)]);
        dir.Write("one", """
            {"msg":"private","service":"api","status":503}
            {"status":"503"}
            {"service":null,"status":null}
            {"service":"api","service":"web","status":200}
            """.ReplaceLineEndings("\r\n"));
        dir.WriteBytes("two", [.. "{\n"u8, 0xff, .. "\n{\"service\":\"web\",\"status\":503}"u8]);
        foreach (string[] mode in new string[][] { ["--json"], ["-v", "--no-color"], ["-q"] })
        {
            string[] inputs = ["one", "missing", "two", .. mode];
            var actual = RunInCwd(dir.Root, [.. Quality, "--rules", rules, .. inputs]);
            Assert.Equal(4, actual.Exit);
            Assert.Empty(actual.StdErr);
            Assert.DoesNotContain("private", actual.StdOut);
            Assert.DoesNotContain("私有", actual.StdOut);
            Assert.Equal(RunInCwd(dir.Root, [.. Quality, "--assert", "string:/service",
                "--assert", "number:/status", .. inputs]), actual);
            if (mode[0] != "--json") continue;
            var report = Envelope(actual.StdOut).GetProperty("result");
            Assert.Equal(2, report.GetProperty("valid").GetInt32());
            Assert.Equal(5, report.GetProperty("invalid").GetInt32());
            Assert.Equal(1, report.GetProperty("input_errors").GetInt32());
            Assert.Equal(1, report.GetProperty("pointers")[1].GetProperty("types").GetProperty("null").GetInt32());
            Assert.Equal(new[] { "not_found", "type_mismatch", "type_mismatch", "type_mismatch",
                "ambiguous_pointer", "not_found", "invalid_json", "invalid_encoding" },
                report.GetProperty("samples").EnumerateArray().Select(s => s.GetProperty("code").GetString()));
        }
    }

    [Fact]
    public void QualityRules_PreconditionsAndEscapesMatchInline()
    {
        using var dir = new TempDir();
        string path = dir.Write("rules.json", """
            {"schema":"jsoncheck.rules.v1","duplicate_keys":true,"expect_type":"object",
             "assertions":["","/","null:/a~1b/~0/0","string:/中文"]}
            """);
        string data = """
            {"":false,"a/b":{"~":[null]},"中文":"ok"}
            {"key":2,"ke\u0079":3}
            []
            {}
            """;
        var actual = RunWithStdin(data, [.. Quality, "--rules=" + path, "--json", "-"]);
        Assert.Equal(1, actual.Exit);
        Assert.Equal(RunWithStdin(data, [.. Quality, "--duplicate-keys", "--expect-type", "object",
            "--assert", "", "--assert", "/", "--assert", "null:/a~1b/~0/0", "--assert", "string:/中文", "--json", "-"]), actual);
        var report = Envelope(actual.StdOut).GetProperty("result");
        foreach (string key in new[] { "duplicate_keys", "root_type_mismatches", "valid", "assertion_failures" })
            Assert.Equal(1, report.GetProperty(key).GetInt32());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void QualityRules_SampleLimitAppliesPerInvocation(int limit)
    {
        using var dir = new TempDir();
        string path = dir.Write("rules.json", Rules);
        var result = RunWithStdin(string.Concat(Enumerable.Repeat("{}\n", 51)),
            [.. Quality, "--rules", path, "--json", $"--sample-limit={limit}"]);
        Assert.Equal(1, result.Exit);
        var report = Envelope(result.StdOut).GetProperty("result");
        Assert.Equal(limit, report.GetProperty("samples").GetArrayLength());
        Assert.Equal(102 - limit, report.GetProperty("omitted").GetInt32());
    }

    [Fact]
    public void QualityRules_UsageWinsBeforeFileAccess()
    {
        string[][] conflicts =
        [
            ["--rules", "private"], ["--man", "--rules", "private"], [.. Quality, "--rules"],
            [.. Quality, "--rules", "-"], [.. Quality, "--rules", "private", "--rules", "private"],
            [.. Quality, "--rules", "private", "--assert", "/x"], [.. Quality, "--rules", "private", "--duplicate-keys"],
            [.. Quality, "--expect-type", "object", "--rules", "private"], [.. Quality, "--rules", "private", "--sample-limit=101"]
        ];
        foreach (var args in conflicts)
        {
            var result = RunWithStdin("{}", ["--json", .. args]);
            Assert.Equal(2, result.Exit);
            Assert.DoesNotContain("private", result.StdOut + result.StdErr);
            Assert.Equal("usage", Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
        }
    }

    [Theory]
    [InlineData("--rules", "--json")]
    [InlineData("--rules", "--rules", "rules.json", "--json")]
    [InlineData("--rules", "--sample-limit", "1", "--json")]
    [InlineData("--rules=", "rules.json", "--json")]
    [InlineData("--rules:", "rules.json", "--json")]
    public void QualityRules_MissingValueNeverConsumesOptionOrInput(params string[] args)
    {
        using var dir = new TempDir();
        dir.Write("rules.json", Rules);
        var result = RunInCwd(dir.Root, [.. Quality, .. args, "missing"]);
        Assert.Equal(2, result.Exit);
        Assert.Empty(result.StdErr);
        Assert.Equal("usage", Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void QualityRules_RejectInvalidContentAndPathsWithoutEcho()
    {
        using var dir = new TempDir();
        void Reject(string path, string code = "invalid_rules", int exit = 3)
        {
            var json = RunWithStdin("private", [.. Quality, "--rules", path, "-v", "--json", "-"]);
            Assert.Equal(exit, json.Exit);
            Assert.Empty(json.StdErr);
            var envelope = Assert.Single(Jsonl(json.StdOut));
            Assert.Equal("quality", envelope.GetProperty("command").GetString());
            Assert.Equal(JsonValueKind.Null, envelope.GetProperty("result").ValueKind);
            Assert.Equal(code, envelope.GetProperty("error").GetProperty("code").GetString());
            var human = RunWithStdin("private", [.. Quality, "--rules", path, "-v", "-"]);
            Assert.Equal(exit, human.Exit);
            Assert.Empty(human.StdOut);
            Assert.NotEmpty(human.StdErr);
            Assert.DoesNotContain(dir.Root, human.StdErr + json.StdOut);
            Assert.DoesNotContain("private", human.StdErr + json.StdOut);
        }

        Reject(dir.Root, "not_a_file");
        Reject(Path.Combine(dir.Root, "private"), "not_found", 4);
        Reject(OperatingSystem.IsWindows() ? "NUL" : "/dev/null", OperatingSystem.IsWindows() ? "invalid_path" : "not_a_file");
        Reject("https://private.invalid/secret", "invalid_path");
        Reject(@"\\private\share\secret", "invalid_path");
        Reject(dir.WriteBytes("private", [.. Encoding.UTF8.GetBytes(Rules), 0xff]), "invalid_encoding");
        string[] invalid =
        [
            "", "null", "[]", "{}", Rules + "{}", Rules + "/*private*/", "\uFEFF\uFEFF" + Rules,
            Rules.Replace("v1", "v2"), Rules.Replace("schema", "Schema"), Rules.Replace("assertions", "private"),
            Rules.Replace("string:", "String:"), Rules.Replace("string:/service", "/private~"),
            Rules.Replace("number:/status", @"/serv\u0069ce"), Rules.Replace("/status", @"/\uD800"),
            """{"schema":"jsoncheck.rules.v1","assertions":[]}""",
            """{"schema":"jsoncheck.rules.v1","assertions":[null]}""",
            """{"schema":"jsoncheck.rules.v1","assertions":["/ok",]}""",
            """{"schema":"jsoncheck.rules.v1","assertions":["/ok"],"assert\u0069ons":["/ok"]}""",
            Rules[..^1] + ",\"duplicate_keys\":1}", Rules[..^1] + ",\"expect_type\":null}",
            Rules[..^1] + ",\"expect_type\":\"integer\"}", Rules[..^1] + ",\"command\":\"private\"}",
            Rules[..^1] + ",\"$ref\":\"private\"}", Rules[..^1] + ",\"include\":\"private\"}",
            Rules[..^1] + ",\"input\":\"-\"}", Rules[..^1] + ",\"sample_limit\":0}"
        ];
        foreach (string content in invalid) Reject(dir.Write("private", content));
    }

    [Fact]
    public void QualityRules_EnforceExactByteCountAssertionAndDepthLimits()
    {
        using var dir = new TempDir();
        int Check(string data) => RunWithStdin("", [.. Quality, "--rules", dir.Write("rules.json", data), "-q"]).Exit;
        string max = "\uFEFF" + Rules.PadRight(65536 - 3);
        Assert.Equal(0, Check(max));
        Assert.Equal(3, Check(max + " "));
        Assert.Equal(0, Check(Rules.Replace("/status", new string('/', 64))));
        Assert.Equal(3, Check(Rules.Replace("/status", new string('/', 65))));
        string Many(int count) => Rules.Replace("\"string:/service\",\"number:/status\"",
            string.Join(",", Enumerable.Range(0, count).Select(i => $"\"/{i}\"")));
        Assert.Equal(0, Check(Many(256)));
        Assert.Equal(3, Check(Many(257)));
    }
}
