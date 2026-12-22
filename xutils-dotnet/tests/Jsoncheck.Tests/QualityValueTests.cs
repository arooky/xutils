namespace Jsoncheck.Tests;

public partial class CliTests
{
    private const string ValueRules = """
        {"schema":"jsoncheck.rules.v1","assertions":["string:/service","number:/status","string:/msg"],
         "min_records":1,"non_empty":["/msg"],"enums":{"/service":["api","web"]}}
        """;

    [Fact]
    public void QualityValues_EmptyBatchHasNoInventedRecord()
    {
        using var dir = new TempDir();
        string rules = dir.Write("规则.json", ValueRules);
        string[] args = [.. Quality, "--rules", rules, "-"];
        var actual = RunWithStdin("", [.. args, "--json"]);
        Assert.Equal(1, actual.Exit);
        Assert.Empty(actual.StdErr);
        var env = Envelope(actual.StdOut);
        Assert.Equal("quality_failed", env.GetProperty("error").GetProperty("code").GetString());
        var report = env.GetProperty("result");
        Assert.False(report.GetProperty("min_records_met").GetBoolean());
        foreach (var name in new[] { "records", "invalid", "assertion_failures", "omitted" })
            Assert.Equal(0, report.GetProperty(name).GetInt64());
        Assert.Empty(report.GetProperty("samples").EnumerateArray());
        Assert.Equal("invalid\n", RunWithStdin("", [.. args, "-q"]).StdOut);
        Assert.Contains("最低记录数未达标", RunWithStdin("", args).StdOut);
        dir.Write("规则.json", ValueRules.Replace("records\":1", "records\":0"));
        Assert.Equal(0, RunWithStdin("", args).Exit);
    }

    [Fact]
    public void QualityValues_WholeBatchCountsPhysicalLinesAndKeepsExitPriority()
    {
        using var dir = new TempDir();
        dir.Write("规则 甲", ValueRules.Replace("records\":1", "records\":5"));
        dir.Write("一", "{\"service\":\"api\",\"status\":200,\"msg\":\" \"}\r\n\n");
        dir.WriteBytes("二", [0xff, 10, .. """{"service":"WEB","msg":"","status":"私密"}"""u8]);
        string[] args = [.. Quality, "--rules", "规则 甲", "--json", "一", "二"];
        var actual = RunInCwd(dir.Root, args);
        Assert.Equal(3, actual.Exit);
        Assert.Empty(actual.StdErr);
        Assert.DoesNotContain("私密", actual.StdOut);
        Assert.DoesNotContain("api", actual.StdOut);
        Assert.DoesNotContain("WEB", actual.StdOut);
        var report = Envelope(actual.StdOut).GetProperty("result");
        Assert.False(report.GetProperty("min_records_met").GetBoolean());
        Assert.Equal(4, report.GetProperty("records").GetInt32());
        Assert.Equal(1, report.GetProperty("valid").GetInt32());
        Assert.Equal(1, report.GetProperty("assertion_failures").GetInt32());
        var pointers = report.GetProperty("pointers");
        Assert.Equal(1, pointers[0].GetProperty("enum_mismatches").GetInt32());
        Assert.False(pointers[1].TryGetProperty("empty_strings", out _));
        Assert.Equal(1, pointers[2].GetProperty("empty_strings").GetInt32());
        Assert.Equal(2, pointers[2].GetProperty("types").GetProperty("string").GetInt32());
        Assert.Equal(new[] { "invalid_json", "invalid_encoding", "enum_mismatch", "type_mismatch", "empty_string" },
            report.GetProperty("samples").EnumerateArray().Select(s => s.GetProperty("code").GetString()));
        dir.Write("规则 甲", ValueRules.Replace("records\":1", "records\":4"));
        var missing = RunInCwd(dir.Root, [.. args, "缺失"]);
        Assert.Equal(4, missing.Exit);
        Assert.True(Envelope(missing.StdOut).GetProperty("result").GetProperty("min_records_met").GetBoolean());
    }

    [Theory]
    [InlineData("string:", "")]
    [InlineData("string:/a~1b/~0/0", "/a~1b/~0/0")]
    public void QualityValues_ExactStringsAndSingleReasonPerPointer(string assertion, string pointer)
    {
        using var dir = new TempDir();
        string rules = dir.Write("rules", $$$"""
            {"schema":"jsoncheck.rules.v1","enums":{"{{{pointer}}}":["中","é","A"," "]},"non_empty":["{{{pointer}}}"],"assertions":["{{{assertion}}}"]}
            """);
        string[] values = [@"""\u4e2d""", @"""\u0041""", "\" \"", "\"\"", "\"a\"", "\"e\\u0301\"", "null", "0"];
        string data = string.Join('\n', values.Select(v => pointer == "" ? v : "{\"a/b\":{\"~\":[" + v + "]}}"));
        string[] args = [.. Quality, "--rules", rules, "--sample-limit=1"];
        var actual = RunWithStdin(data, [.. args, "--json"]);
        Assert.Equal(1, actual.Exit);
        var report = Envelope(actual.StdOut).GetProperty("result");
        var field = report.GetProperty("pointers")[0];
        Assert.Equal(3, field.GetProperty("passed").GetInt32());
        Assert.Equal(1, field.GetProperty("empty_strings").GetInt32());
        Assert.Equal(2, field.GetProperty("enum_mismatches").GetInt32());
        Assert.Equal(2, field.GetProperty("type_mismatches").GetInt32());
        Assert.Equal(4, report.GetProperty("omitted").GetInt32());
        var human = RunWithStdin(data, args).StdOut;
        Assert.Contains("空字符串 1，枚举不符 2", human);
        Assert.DoesNotContain("中", human);
        Assert.DoesNotContain("é", human);
    }

    [Fact]
    public void QualityValues_MissingAmbiguousAndDuplicatePrecedence()
    {
        using var dir = new TempDir();
        string data = "{}\n{\"service\":\"api\",\"serv\\u0069ce\":\"web\",\"status\":42,\"msg\":null}";
        foreach (bool reject in new[] { false, true })
        {
            string rules = dir.Write("rules", reject ? ValueRules[..^1] + ",\"duplicate_keys\":true}" : ValueRules);
            var result = RunWithStdin(data, [.. Quality, "--rules", rules, "--json"]);
            Assert.Equal(1, result.Exit);
            var report = Envelope(result.StdOut).GetProperty("result");
            Assert.Equal(reject ? 1 : 0, report.GetProperty("duplicate_keys").GetInt32());
            var service = report.GetProperty("pointers")[0];
            Assert.Equal(1, service.GetProperty("missing").GetInt32());
            Assert.Equal(reject ? 0 : 1, service.GetProperty("ambiguous").GetInt32());
            Assert.Equal(0, service.GetProperty("enum_mismatches").GetInt32());
            Assert.Equal(0, report.GetProperty("pointers")[2].GetProperty("empty_strings").GetInt32());
        }
    }

    [Fact]
    public void QualityValues_OptionalChecksAreIndependent()
    {
        using var dir = new TempDir();
        string path = dir.Write("rules", """{"schema":"jsoncheck.rules.v1","assertions":["string:"],"enums":{"":[""]}}""");
        string[] args = [.. Quality, "--rules", path, "--json", "-"];
        var allowed = RunWithStdin("\"\"", args);
        Assert.Equal(0, allowed.Exit);
        Assert.DoesNotContain("empty_strings", allowed.StdOut);
        Assert.DoesNotContain("min_records_met", allowed.StdOut);
        dir.Write("rules", """{"schema":"jsoncheck.rules.v1","assertions":[""],"non_empty":[""]}""");
        Assert.Equal(3, RunWithStdin("\"a\"", args).Exit);
        dir.Write("rules", """{"schema":"jsoncheck.rules.v1","assertions":[""],"min_records":9223372036854775807}""");
        var tooFew = RunWithStdin("null", args);
        Assert.Equal(1, tooFew.Exit);
        Assert.DoesNotContain("9223372036854775807", tooFew.StdOut);
    }

    [Fact]
    public void QualityValues_InvalidConfigNeverEchoesOrOpensMissingInput()
    {
        using var dir = new TempDir();
        string[] invalid =
        [
            "-1", "1.0", "true", "null", "9223372036854775808", "\"1\""
        ];
        string[] fields =
        [
            .. invalid.Select(v => "\"min_records\":" + v),
            """ "non_empty":null """, """ "non_empty":[1] """, """ "non_empty":["/service","/serv\u0069ce"] """,
            """ "non_empty":["/status"] """, """ "non_empty":["string:/service"] """, """ "non_empty":["/private~2"] """,
            """ "enums":[] """, """ "enums":{"/service":[]} """, """ "enums":{"/service":[1]} """,
            """ "enums":{"/service":["private","priv\u0061te"]} """, """ "enums":{"/status":["private"]} """,
            """ "enums":{"/private":["a"]} """, """ "enums":{"/service":["a"],"/serv\u0069ce":["b"]} """
        ];
        foreach (var field in fields)
        {
            var path = dir.Write("private", Rules[..^1] + "," + field + "}");
            var actual = RunWithStdin("", [.. Quality, "--rules", path, "--json", "private-missing"]);
            Assert.Equal(3, actual.Exit);
            Assert.Empty(actual.StdErr);
            Assert.DoesNotContain("private", actual.StdOut);
            Assert.Equal("invalid_rules", Envelope(actual.StdOut).GetProperty("error").GetProperty("code").GetString());
        }
    }
}
