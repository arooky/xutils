using System.Text;
using System.Text.Json.Nodes;
using Runx;

namespace Runx.Tests;

public partial class ShowTests
{
    [Fact]
    public void Compare_HelpExamples()
    {
        using var work = new RecordPair();
        foreach (string name in new[] { "before", "after" })
            Assert.Equal(0, RunIn(work.Root, "--out", name, "--", "dotnet", "--version").Exit);
        CliResult human = RunIn(work.Root, "compare", "before", "after");
        Assert.Equal(0, human.Exit);
        Assert.StartsWith("一致\n", human.StdOut);
        CliResult json = RunIn(work.Root, "compare", "before", "after", "--text-diff", "--json");
        Assert.Equal(0, json.Exit);
        Assert.True(Envelope(json.StdOut).GetProperty("result").GetProperty("equal").GetBoolean());
        CliResult bytes = RunIn(work.Root, "compare", "before", "after", "--byte-diff", "--json");
        Assert.Equal(0, bytes.Exit);
        foreach (string stream in new[] { "stdout", "stderr" })
        {
            var value = Envelope(bytes.StdOut).GetProperty("result").GetProperty(stream);
            Assert.False(value.TryGetProperty("text_diff", out _));
            Assert.Equal(System.Text.Json.JsonValueKind.Null, value.GetProperty("byte_diff").GetProperty("first_changed_offset").ValueKind);
        }
    }

    [Fact]
    public void Compare_DefaultsLocateBothStreams_WithoutCollectingOrDisclosing()
    {
        using var pair = new RecordPair();
        pair.Save("before", 1);
        pair.Save("after", 3, "exit_code", "9");
        string prefix = new string('a', 65536) + "secret-";
        foreach (string name in new[] { "before", "after" })
        {
            string dir = Path.Combine(pair.Root, name);
            string report = Path.Combine(dir, "run.json");
            JsonNode record = JsonNode.Parse(File.ReadAllText(report))!;
            string suffix = name == "before" ? "A" : "B";
            File.WriteAllText(Path.Combine(dir, "stdout"), prefix + suffix);
            File.WriteAllText(Path.Combine(dir, "stderr"), "\0" + suffix);
            record["result"]!["stdout_bytes"] = prefix.Length + 1;
            record["result"]!["stderr_bytes"] = 2;
            File.WriteAllText(report, record.ToJsonString());
        }
        File.WriteAllText(Path.Combine(pair.Root, "delta.json"), "secret");
        string[] args = ["compare", "before", "after"];
        var text = RunIn(pair.Root, args);
        Assert.Equal(1, text.Exit);
        Assert.Contains("退出状态  7 → 9", text.StdOut);
        Assert.Contains($"首差字节偏移 {prefix.Length}（", text.StdOut);
        Assert.Contains("首差字节偏移 1（", text.StdOut);
        Assert.Contains("两次均未采集", text.StdOut);
        Assert.DoesNotContain("secret", text.StdOut + text.StdErr);
        Assert.Equal(text, RunIn(pair.Root, [.. args, "--byte-diff"]));
        Assert.Equal("有差异\n", RunIn(pair.Root, [.. args, "-q"]).StdOut);
        var json = RunIn(pair.Root, [.. args, "--json"]);
        Assert.Equal(1, json.Exit);
        Assert.Equal(json, RunIn(pair.Root, [.. args, "-q", "--json"]));
        Assert.DoesNotContain("secret", json.StdOut + json.StdErr);
        var result = Envelope(json.StdOut).GetProperty("result");
        Assert.False(result.TryGetProperty("diagnostics", out _));
        Assert.All(result.GetProperty("context").EnumerateObject(),
            p => Assert.Equal(System.Text.Json.JsonValueKind.Null, p.Value.ValueKind));
        foreach (var (stream, expected) in new[] { ("stdout", prefix.Length), ("stderr", 1) })
        {
            var data = result.GetProperty(stream);
            Assert.True(data.GetProperty("content_changed").GetBoolean());
            Assert.False(data.TryGetProperty("text_diff", out _));
            Assert.Equal(expected, data.GetProperty("byte_diff").GetProperty("first_changed_offset").GetInt32());
        }
    }

    [Fact]
    public void Compare_ByteDiff_Golden()
    {
        using var pair = new RecordPair();
        pair.Save("before", 1);
        pair.Save("after", 3, "stdout", "甲\r\n");
        string[] args = ["compare", "before", "after", "--byte-diff"];
        var human = RunIn(pair.Root, [.. args, "--no-color"]);
        Assert.Equal(1, human.Exit);
        Assert.Equal("有差异\n命令相同，参数相同\n退出状态  7 → 7\n耗时      1 ms → 3 ms（差值 2 ms，不影响结论）\nstdout    4 → 5 字节，内容不同，首差字节偏移 3（从 0 开始）\nstderr    0 → 0 字节，内容相同\n上下文    两次均未采集，无法核对目录、平台和程序路径（不影响结论）\n", human.StdOut);
        Assert.Equal("有差异\n", RunIn(pair.Root, [.. args, "-q"]).StdOut);
        var json = RunIn(pair.Root, [.. args, "-q", "--json"]);
        Assert.Equal(1, json.Exit);
        Assert.Empty(json.StdErr);
        Assert.Equal("""{"tool":"runx","version":"0.14.0","command":"compare","ok":false,"result":{"command_changed":false,"argv_changed":false,"before":{"record_version":1,"exit_code":7,"timed_out":false,"cancelled":false,"duration_ms":1},"after":{"record_version":1,"exit_code":7,"timed_out":false,"cancelled":false,"duration_ms":3},"duration_delta_ms":2,"stdout":{"before_bytes":4,"after_bytes":5,"content_changed":true,"byte_diff":{"first_changed_offset":3}},"stderr":{"before_bytes":0,"after_bytes":0,"content_changed":false,"byte_diff":{"first_changed_offset":null}},"context":{"before_source":null,"after_source":null,"working_directory_changed":null,"platform_changed":null,"executable_path_changed":null},"equal":false},"error":{"code":"different","message":"执行记录有差异"}}""" + "\n", json.StdOut);
    }

    [Fact]
    public void Compare_Legacy_DurationOnly_Golden()
    {
        using var pair = new RecordPair();
        pair.Save("before", 1.125);
        pair.Save("after", 0.5);
        CliResult human = RunIn(pair.Root, "compare", "before", "after");
        Assert.Equal(0, human.Exit);
        Assert.Equal("一致\n命令相同，参数相同\n退出状态  7 → 7\n耗时      1.125 ms → 0.5 ms（差值 -0.625 ms，不影响结论）\nstdout    4 → 4 字节，内容相同\nstderr    0 → 0 字节，内容相同\n上下文    两次均未采集，无法核对目录、平台和程序路径（不影响结论）\n", human.StdOut);
        CliResult json = RunIn(pair.Root, "--json", "compare", "before", "after");
        Assert.Equal(0, json.Exit);
        Assert.Empty(json.StdErr);
        Assert.Equal("""{"tool":"runx","version":"0.14.0","command":"compare","ok":true,"result":{"command_changed":false,"argv_changed":false,"before":{"record_version":1,"exit_code":7,"timed_out":false,"cancelled":false,"duration_ms":1.125},"after":{"record_version":1,"exit_code":7,"timed_out":false,"cancelled":false,"duration_ms":0.5},"duration_delta_ms":-0.625,"stdout":{"before_bytes":4,"after_bytes":4,"content_changed":false,"byte_diff":{"first_changed_offset":null}},"stderr":{"before_bytes":0,"after_bytes":0,"content_changed":false,"byte_diff":{"first_changed_offset":null}},"context":{"before_source":null,"after_source":null,"working_directory_changed":null,"platform_changed":null,"executable_path_changed":null},"equal":true},"error":null}""" + "\n", json.StdOut);
        Assert.Equal("一致\n", RunIn(pair.Root, "compare", "before", "after", "-q").StdOut);
    }

    [Theory]
    [InlineData("command", "other-secret")]
    [InlineData("argv", "other-secret")]
    [InlineData("exit_code", "9")]
    [InlineData("timed_out", "true")]
    [InlineData("cancelled", "true")]
    [InlineData("stdout", "乙\n")]
    [InlineData("stderr", "other-secret")]
    public void Compare_IndependentDifferences_NoDisclosure(string field, string value)
    {
        using var pair = new RecordPair();
        pair.Save("before", 10);
        pair.Save("after", 10, field, value);
        CliResult json = RunIn(pair.Root, "compare", "before", "after", "--json", "--text-diff", "--byte-diff");
        CliResult human = RunIn(pair.Root, "compare", "before", "after", "-v", "--text-diff", "--byte-diff");
        foreach (var result in new[] { human, json })
        {
            Assert.Equal(1, result.Exit);
            Assert.Empty(result.StdErr);
            Assert.DoesNotContain("secret", result.StdOut);
            Assert.DoesNotContain("甲", result.StdOut);
            Assert.DoesNotContain("乙", result.StdOut);
        }
        var data = Envelope(json.StdOut);
        Assert.Equal("different", data.GetProperty("error").GetProperty("code").GetString());
        var compare = data.GetProperty("result");
        Assert.False(compare.GetProperty("equal").GetBoolean());
        Assert.Equal(field == "argv", compare.GetProperty("argv_changed").GetBoolean());
        Assert.Equal(field == "command", compare.GetProperty("command_changed").GetBoolean());
        Assert.Equal(field == "stdout", compare.GetProperty("stdout").GetProperty("content_changed").GetBoolean());
        Assert.Equal(field == "stderr", compare.GetProperty("stderr").GetProperty("content_changed").GetBoolean());
        foreach (string stream in new[] { "stdout", "stderr" })
        {
            var offset = compare.GetProperty(stream).GetProperty("byte_diff").GetProperty("first_changed_offset");
            if (field == stream) Assert.Equal(0, offset.GetInt64());
            else Assert.Equal(System.Text.Json.JsonValueKind.Null, offset.ValueKind);
        }
    }

    [Fact]
    public void Summary_IsBoundedAndIndependentOfFullByteComparison()
    {
        static StreamDifference Diff(byte[] a, byte[] b)
            => RecordComparison.CompareStream(new MemoryStream(a), new MemoryStream(b), true);
        Assert.Equal(new TextDifference("different", 2, false), Diff("一\n二\r\n"u8.ToArray(), "一\n二\n"u8.ToArray()).TextDiff);
        Assert.Equal(new TextDifference("equal", null, false), Diff([], []).TextDiff);
        Assert.Equal("binary", Diff([0], [1]).TextDiff!.Status);
        Assert.Equal("binary", Diff([255], []).TextDiff!.Status);
        Assert.Equal("binary", Diff([0xe4], []).TextDiff!.Status);
        byte[] prefix = Encoding.UTF8.GetBytes(new string('a', 65535) + "字");
        var delayed = Diff([.. prefix, 65], [.. prefix, 66]);
        Assert.True(delayed.ContentChanged);
        Assert.Equal(new TextDifference("prefix_equal", null, true), delayed.TextDiff);
    }

    [Fact]
    public void Compare_RejectsInvalidOptionsBeforeReading()
    {
        foreach (string option in new[] { "--dry-run", "--env", "--raw", "--tee", "--", "--tail-bytes", "--out" })
        {
            var invalid = Run("compare", "missing", "missing", "--json", option);
            Assert.Equal(2, invalid.Exit);
            Assert.Equal("usage", Envelope(invalid.StdOut).GetProperty("error").GetProperty("code").GetString());
        }
        Assert.Equal(2, Run("compare", "missing").Exit);
        Assert.Equal(4, Run("compare", "missing", "missing").Exit);
        Assert.Equal(2, Run("compare", "missing", "missing", "--byte-diff", "--dry-run").Exit);
        var missing = Run("compare", "secret-missing", "missing", "--byte-diff", "--json");
        Assert.Equal(missing, Run("compare", "secret-missing", "missing", "--json"));
        Assert.Equal(4, missing.Exit);
        Assert.DoesNotContain("secret", missing.StdOut + missing.StdErr);
    }

    private sealed class RecordPair : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("runx-记录-").FullName;

        internal void Save(string dir, double duration, string? field = null, string? value = null)
        {
            string path = Directory.CreateDirectory(Path.Combine(Root, dir)).FullName;
            string stdout = field == "stdout" ? value! : "甲\n";
            string stderr = field == "stderr" ? value! : "";
            File.WriteAllText(Path.Combine(path, "stdout"), stdout);
            File.WriteAllText(Path.Combine(path, "stderr"), stderr);
            var data = JsonNode.Parse("""
                {"tool":"runx","command":"runx","version":"0.7.5","record_version":1,"ok":false,
                "result":{"command":"secret","argv":["secret"],"out_dir":"secret","timeout_ms":null,
                "exit_code":7,"timed_out":false,"cancelled":false,"dry_run":false},
                "error":{"code":"nonzero_exit","message":"secret"}}
                """)!;
            var report = data["result"]!;
            report["duration_ms"] = duration;
            report["stdout_bytes"] = Encoding.UTF8.GetByteCount(stdout);
            report["stderr_bytes"] = Encoding.UTF8.GetByteCount(stderr);
            if (field == "command") report["command"] = value;
            if (field == "argv") report["argv"] = new JsonArray(value);
            if (field == "exit_code") report["exit_code"] = 9;
            if (field is "timed_out" or "cancelled")
            {
                report[field] = true;
                if (field == "timed_out") report["timeout_ms"] = 10;
                data["error"]!["code"] = field == "timed_out" ? "timeout" : "cancelled";
                report["exit_code"] = null;
            }
            File.WriteAllText(Path.Combine(path, "run.json"), data.ToJsonString());
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
