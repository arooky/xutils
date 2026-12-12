using System.Text.Json;

namespace Jsoncheck.Tests;

public partial class CliTests
{
    private static readonly string[] Quality = ["--input-format", "jsonl", "--quality"];

    [Fact]
    public void Quality_HelpExampleAndPrivacy()
    {
        using var dir = new TempDir();
        dir.Write("events.jsonl", "{\"ok\":true}\r\n{\"ok\":\"private\"}\n{}");
        string[] args = [.. Quality, "--assert", "boolean:/ok", "--sample-limit", "5", "events.jsonl"];
        var result = RunInCwd(dir.Root, [.. args, "--json"]);
        Assert.Equal(1, result.Exit);
        Assert.Empty(result.StdErr);
        Assert.DoesNotContain("private", result.StdOut);
        Assert.DoesNotContain("events", result.StdOut);
        var envelope = Assert.Single(Jsonl(result.StdOut));
        Assert.Equal("quality", envelope.GetProperty("command").GetString());
        Assert.Equal("quality_failed", envelope.GetProperty("error").GetProperty("code").GetString());
        var report = envelope.GetProperty("result");
        Assert.Equal(3, report.GetProperty("records").GetInt64());
        Assert.Equal(2, report.GetProperty("invalid").GetInt64());
        var item = report.GetProperty("pointers")[0];
        Assert.Equal("boolean", item.GetProperty("expected_type").GetString());
        foreach (var key in new[] { "passed", "missing", "type_mismatches" })
            Assert.Equal(1, item.GetProperty(key).GetInt64());
        Assert.Equal(1, item.GetProperty("types").GetProperty("string").GetInt64());
        var human = RunInCwd(dir.Root, [.. args, "-v"]);
        Assert.Empty(human.StdErr);
        Assert.Contains("通过 1，失败 2", human.StdOut);
        Assert.Contains("输入 1 第 2 行 \"/ok\"  type_mismatch", human.StdOut);
        Assert.DoesNotContain("private", human.StdOut);
        Assert.DoesNotContain("events", human.StdOut);
        Assert.Equal("invalid\n", RunInCwd(dir.Root, [.. args, "-q"]).StdOut);
    }

    [Fact]
    public void Quality_OneRowSeveralFailuresAndFileErrors()
    {
        using var dir = new TempDir();
        dir.Write("private.jsonl", """{"a/b":1,"a/b":2}""");
        dir.Write("other", "{}\n{\"a/b\":null,\"~\":true}\n");
        var r = RunInCwd(dir.Root, [.. Quality, "--assert", "/a~1b", "--assert", "boolean:/~0",
            "private.jsonl", "private-missing", "other", "--json", "-v"]);
        Assert.Equal(4, r.Exit);
        Assert.Empty(r.StdErr);
        Assert.DoesNotContain("private", r.StdOut);
        var report = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(1, report.GetProperty("input_errors").GetInt64());
        Assert.Equal(2, report.GetProperty("assertion_failures").GetInt64());
        Assert.Equal(1, report.GetProperty("valid").GetInt64());
        var first = report.GetProperty("pointers")[0];
        Assert.Equal(1, first.GetProperty("ambiguous").GetInt64());
        Assert.Equal(1, first.GetProperty("types").GetProperty("null").GetInt64());
        var samples = report.GetProperty("samples");
        Assert.Equal(5, samples.GetArrayLength());
        Assert.Equal("/a~1b", samples[0].GetProperty("pointer").GetString());
        Assert.Equal("/~0", samples[1].GetProperty("pointer").GetString());
        Assert.Equal(JsonValueKind.Null, samples[2].GetProperty("record_line").ValueKind);
        Assert.Equal(3, samples[3].GetProperty("source_index").GetInt32());
        Assert.Equal(1, samples[3].GetProperty("record_line").GetInt64());
    }

    [Fact]
    public void Quality_OnlyEvaluateEligibleRows()
    {
        byte[] input = [10, 0xff, 10, 0xef, 0xbb, 0xbf, .. "{}\r\n{\"private\":0,\"private\":1}\n[]\n{}\n{\"ok\":null}"u8];
        var r = RunProcess(input, [.. Quality, "--expect-type", "object", "--duplicate-keys",
            "--assert", "null:/ok", "--sample-limit", "2", "--json", "-q", "-v", "-"]);
        Assert.Equal(3, r.Exit);
        Assert.Empty(r.StdErr);
        Assert.DoesNotContain("private", r.StdOut);
        var report = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(7, report.GetProperty("records").GetInt64());
        Assert.Equal(2, report.GetProperty("invalid_json").GetInt64());
        foreach (var key in new[] { "invalid_encoding", "duplicate_keys", "root_type_mismatches", "assertion_failures", "valid" })
            Assert.Equal(1, report.GetProperty(key).GetInt64());
        Assert.Equal(1, report.GetProperty("pointers")[0].GetProperty("missing").GetInt64());
        Assert.Equal(2, report.GetProperty("samples").GetArrayLength());
        Assert.Equal(4, report.GetProperty("omitted").GetInt64());
    }

    [Fact]
    public void Quality_DefaultRootEmptyAndBoundedSamples()
    {
        var r = RunWithStdin("{}\n[]\nnull\nfalse\n1\n\"secret\"", [.. Quality, "--json"]);
        Assert.Equal(0, r.Exit);
        var p = Envelope(r.StdOut).GetProperty("result").GetProperty("pointers")[0];
        Assert.Equal("", p.GetProperty("pointer").GetString());
        Assert.All(p.GetProperty("types").EnumerateObject(), e => Assert.Equal(1, e.Value.GetInt64()));
        Assert.Equal("valid\n", RunWithStdin("", [.. Quality, "-q"]).StdOut);
        var zero = RunWithStdin("bad", [.. Quality, "--json", "--sample-limit=0"]);
        Assert.Equal(0, Envelope(zero.StdOut).GetProperty("result").GetProperty("samples").GetArrayLength());
        var many = RunWithStdin(new string('\n', 10000), [.. Quality, "--json"]);
        var report = Envelope(many.StdOut).GetProperty("result");
        Assert.Equal(10, report.GetProperty("samples").GetArrayLength());
        Assert.Equal(9990, report.GetProperty("omitted").GetInt64());
        var aggregate = new QualityReport([PointerAssertion.Parse("")], 1);
        aggregate.Count(2, CheckResult.InvalidEncoding("private", 1, long.MaxValue));
        Assert.Equal(long.MaxValue, Assert.Single(aggregate.Samples).RecordLine);
    }

    [Fact]
    public void Quality_UsageBeforeInputAndEscapedFile()
    {
        string[][] invalid =
        [
            ["--quality"], ["--sample-limit", "1"], [.. Quality, "--quality"], [.. Quality, "--baseline", "private"],
            [.. Quality, "--pointer", "/ok"], [.. Quality, "--structure"], [.. Quality, "--get", "/ok"],
            [.. Quality, "--pretty"], [.. Quality, "--sort-keys"], [.. Quality, "--man"], [.. Quality, "--completion", "bash"],
            [.. Quality, "--assert", "/ok", "--assert", "boolean:/ok"], [.. Quality, "--sample-limit", "101"],
            [.. Quality, "--sample-limit", "-1"], [.. Quality, "--sample-limit", "1", "--sample-limit", "2"],
            [.. Quality, "--input-format", "jsonl"], [.. Quality, "--expect-type", "private"], [.. Quality, "-"]
        ];
        foreach (var args in invalid)
        {
            var r = RunWithStdin("", [.. args, "--json", "missing-private"]);
            Assert.True(r.Exit == 2, string.Join(' ', args) + r.StdOut + r.StdErr);
            Assert.DoesNotContain("private", r.StdOut + r.StdErr);
            Assert.Equal("quality", Envelope(r.StdOut).GetProperty("command").GetString());
        }
        var invalidPointer = RunWithStdin("", [.. Quality, "--assert", "/private~9", "--json"]);
        Assert.Equal(3, invalidPointer.Exit);
        Assert.DoesNotContain("private", invalidPointer.StdOut);
        using var dir = new TempDir();
        dir.Write("--quality", "{}");
        Assert.Equal("jsoncheck", Envelope(RunInCwd(dir.Root, "--json", "--", "--quality").StdOut).GetProperty("command").GetString());
    }
}
