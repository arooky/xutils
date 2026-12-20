using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Runx;

namespace Runx.Tests;

public partial class ShowTests
{
    private const string Found = """
        {"tool":"whichx","version":"0.7.0","command":"resolve","ok":true,
         "result":{"command":"secret","selected":"/secret/bin","candidates":[
           {"path":"/secret/bin","directory":"/secret","path_index":3},
           {"path":"/secret/later","directory":"/secret","path_index":4}]},"error":null}
        """;

    private const string NotFound = """
        {"tool":"whichx","version":"0.7.0","command":"resolve","ok":false,
         "result":{"command":"secret","selected":null,"candidates":[]},"error":{"code":"not_found","message":"secret"}}
        """;

    private const string Delta = """
        {"tool":"driftx","version":"0.11.0","command":"diff","ok":false,"error":{"code":"not_identical","message":"secret"},
         "result":{"left":"secret","right":"secret","identical":false,"scope":["path","tools","env"],
         "os_changed":false,"arch_changed":true,"path":{"equal":false,"reordered":false,"added":["secret"],"removed":[]},
         "tools":[{"name":"secret","change":"only_right","left":null,"right":"/secret"}],
         "env":[{"name":"secret","change":"changed","left":"secret","right":"secret2"}]}}
        """;

    private const string PathOnly = """
        {"tool":"driftx","version":"0.11.0","command":"diff","ok":true,"error":null,
         "result":{"left":"secret","right":"secret","identical":true,"scope":["path"],"scope_gaps":["path"],
         "os_changed":false,"arch_changed":false,"path":{"equal":true,"reordered":false,"added":[],"removed":[]},
         "tools":[],"env":[]}}
        """;

    private static void Reports(RecordPair pair, string before = Found, string after = NotFound, string drift = Delta)
    {
        File.WriteAllText(Path.Combine(pair.Root, "left.json"), before, Encoding.UTF8);
        File.WriteAllText(Path.Combine(pair.Root, "right.json"), after);
        File.WriteAllText(Path.Combine(pair.Root, "delta.json"), drift);
    }

    [Fact]
    public void Compare_DiagnosticsHelpAndPrivacy()
    {
        using var pair = new RecordPair();
        pair.Save("before", 1);
        pair.Save("after", 1);
        Reports(pair);
        var help = Run("compare", "--help");
        Assert.Contains("runx compare before after --drift-report delta.json", help.StdOut);
        Assert.Contains("runx compare before after --which-before left.json --which-after right.json --json", help.StdOut);
        var only = RunIn(pair.Root, "compare", "before", "after", "--drift-report", "delta.json");
        Assert.Equal(0, only.Exit);
        Assert.Contains("环境变量  1 项变化", only.StdOut);
        Assert.DoesNotContain("查找结果", only.StdOut);
        string[] args = ["compare", "before", "after", "--which-before", "left.json", "--which-after", "right.json"];
        var lookup = RunIn(pair.Root, [.. args, "--json"]);
        Assert.Equal(0, lookup.Exit);
        var diag = Envelope(lookup.StdOut).GetProperty("result").GetProperty("diagnostics");
        Assert.False(diag.TryGetProperty("drift", out _));
        var resolution = diag.GetProperty("resolution");
        Assert.True(resolution.GetProperty("selected_changed").GetBoolean());
        Assert.Equal(2, resolution.GetProperty("before").GetProperty("candidate_count").GetInt32());
        Assert.Equal(JsonValueKind.Null, resolution.GetProperty("before").GetProperty("matches_recorded_path").ValueKind);
        Assert.False(resolution.GetProperty("after").GetProperty("found").GetBoolean());
        Assert.Equal(JsonValueKind.Null, resolution.GetProperty("after").GetProperty("path_index").ValueKind);
        args = [.. args, "--drift-report", "delta.json", "--text-diff", "--byte-diff"];
        var human = RunIn(pair.Root, [.. args, "-v"]);
        Assert.Equal(0, human.Exit);
        Assert.Contains("选中 PATH 第 3 项", human.StdOut);
        Assert.Contains("未找到", human.StdOut);
        Assert.Equal("一致\n", RunIn(pair.Root, [.. args, "-q"]).StdOut);
        var json = RunIn(pair.Root, [.. args, "-q", "--json"]);
        Assert.Equal(0, json.Exit);
        var result = Envelope(json.StdOut).GetProperty("result");
        Assert.True(result.GetProperty("equal").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("stdout").GetProperty("byte_diff").GetProperty("first_changed_offset").ValueKind);
        var drift = result.GetProperty("diagnostics").GetProperty("drift");
        Assert.False(drift.GetProperty("identical").GetBoolean());
        Assert.Equal(1, drift.GetProperty("path_added").GetInt32());
        Assert.True(drift.GetProperty("arch_changed").GetBoolean());
        Assert.Equal(1, drift.GetProperty("tool_changes").GetInt32());
        Assert.False(drift.GetProperty("env_state_only").GetBoolean());
        foreach (var call in new[] { human, json, only, lookup })
        {
            Assert.Empty(call.StdErr);
            Assert.DoesNotContain("secret", call.StdOut);
            Assert.DoesNotContain(pair.Root, call.StdOut);
        }
    }

    [Fact]
    public void Compare_DiagnosticsScopeAndContext()
    {
        using var pair = new RecordPair();
        pair.Save("before", 1);
        pair.Save("after", 1, "stdout", "secret");
        foreach (string name in new[] { "before", "after" })
        {
            string file = Path.Combine(pair.Root, name, "run.json");
            var record = JsonNode.Parse(File.ReadAllText(file))!;
            record["result"]!["context"] = JsonNode.Parse("""
                {"working_directory":"secret","platform":"linux","executable_path":"/secret/bin","path_source":"process_image"}
                """);
            File.WriteAllText(file, record.ToJsonString());
        }
        Reports(pair, Found, Found.Replace("/secret/bin", "/other"), PathOnly);
        var json = RunIn(pair.Root, "compare", "before", "after", "--which-before", "left.json",
            "--which-after", "right.json", "--drift-report", "delta.json", "--byte-diff", "--text-diff", "--json");
        Assert.Equal(1, json.Exit);
        Assert.DoesNotContain("secret", json.StdOut + json.StdErr);
        var result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(0, result.GetProperty("stdout").GetProperty("byte_diff").GetProperty("first_changed_offset").GetInt64());
        var diag = result.GetProperty("diagnostics");
        var drift = diag.GetProperty("drift");
        Assert.True(drift.GetProperty("identical").GetBoolean());
        Assert.Equal(JsonValueKind.Null, drift.GetProperty("env_changes").ValueKind);
        Assert.Equal("path", drift.GetProperty("scope_gaps")[0].GetString());
        var lookup = diag.GetProperty("resolution");
        Assert.True(lookup.GetProperty("before").GetProperty("matches_recorded_path").GetBoolean());
        Assert.False(lookup.GetProperty("after").GetProperty("matches_recorded_path").GetBoolean());
        Assert.True(lookup.GetProperty("selected_changed").GetBoolean());
    }

    [Fact]
    public void Compare_DiagnosticsUsageBeforeRecords()
    {
        foreach (string[] bad in new string[][] {
            ["--drift-report"], ["--which-before", "secret"], ["--which-after", "secret"],
            ["--drift-report", "secret", "--drift-report", "secret"],
            ["--which-before", "a", "--which-after", "b", "--which-before", "c"],
            ["--env", "--drift-report", "secret"], ["--drift-report", "secret", "--", "dotnet"] })
        {
            var result = Run(["compare", "missing", "missing", "--json", .. bad]);
            Assert.Equal(2, result.Exit);
            Assert.DoesNotContain("secret", result.StdOut + result.StdErr);
        }
    }

    [Fact]
    public void Compare_DiagnosticsRejectBadOrMismatchedFiles()
    {
        using var pair = new RecordPair();
        pair.Save("before", 1);
        pair.Save("after", 1);
        foreach (string malformed in new[] {
            Found.Replace("\"command\":\"secret\"", "\"command\":\"other-secret\""),
            Found.Replace("\"selected\":\"/secret/bin\"", "\"selected\":\"/other\""),
            Found.Replace("\"path_index\":3", "\"path_index\":0"),
            Found.Replace("\"path_index\":3", "\"path_index\":3,\"path_\\u0069ndex\":2"),
            NotFound.Replace("not_found","other"), Found.Replace("resolve","path"), Delta })
        {
            Reports(pair, Found, malformed);
            var result = RunIn(pair.Root, "compare", "before", "after", "--json", "--which-before", "left.json", "--which-after", "right.json");
            AssertReportFailure(result);
        }
        foreach (string malformed in new[] {
            Delta.Replace("\"identical\":false", "\"identical\":true"), Delta.Replace("\"path\",\"tools\"", "\"secret\",\"tools\""),
            Delta.Replace("\"equal\":false", "\"equal\":true"), Delta.Replace("\"scope\":", "\"env_comparison\":\"state_only\",\"scope\":"),
            Delta.Replace("\"scope\":", "\"scope_gaps\":[\"secret\"],\"scope\":"),
            Delta.Replace("driftx","other"), PathOnly.Replace("\"ok\":true", "\"ok\":true,\"\\u006fk\":true"),
            Delta + "\n" + Delta, "{}", "[{}]", "null", Found })
        {
            Reports(pair, drift: malformed);
            AssertReportFailure(RunIn(pair.Root, "compare", "before", "after", "--json", "--drift-report", "delta.json"));
        }
        static void AssertReportFailure(CliResult call)
        {
            Assert.Equal(3, call.Exit);
            Assert.Empty(call.StdErr);
            Assert.DoesNotContain("secret", call.StdOut);
            var env = Envelope(call.StdOut);
            Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
            Assert.Equal("invalid_report", env.GetProperty("error").GetProperty("code").GetString());
        }
    }

    [Fact]
    public void Compare_DiagnosticsNoSelectionAndChangedCommand()
    {
        using var pair = new RecordPair();
        pair.Save("before", 2);
        pair.Save("after", 2);
        Reports(pair, NotFound, NotFound);
        string[] args = ["compare", "before", "after", "--which-before", "left.json", "--which-after", "right.json"];
        var human = RunIn(pair.Root, args);
        Assert.Equal(0, human.Exit);
        Assert.Contains("两次均未找到", human.StdOut);
        Assert.DoesNotContain("路径相同", human.StdOut);
        var result = Envelope(RunIn(pair.Root, [.. args, "--json"]).StdOut).GetProperty("result");
        Assert.False(result.GetProperty("diagnostics").GetProperty("resolution").GetProperty("selected_changed").GetBoolean());

        pair.Save("after", 2, "argv", "other-secret");
        Reports(pair, NotFound, Found.Replace("secret", "other-secret"));
        var different = RunIn(pair.Root, [.. args, "--json"]);
        Assert.Equal(1, different.Exit);
        var summary = Envelope(different.StdOut).GetProperty("result").GetProperty("diagnostics").GetProperty("resolution");
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("selected_changed").ValueKind);
        Assert.Contains("命令名不同", RunIn(pair.Root, args).StdOut);
        Assert.DoesNotContain("secret", different.StdOut + different.StdErr);
    }

    [Fact]
    public void Compare_DiagnosticsStateOnlyAndReordered()
    {
        using var pair = new RecordPair();
        pair.Save("before", 1);
        pair.Save("after", 1);
        var data = JsonNode.Parse(Delta)!;
        var body = data["result"]!;
        body["path"]!["reordered"] = true;
        body["path"]!["added"] = new JsonArray();
        body["env_comparison"] = "state_only";
        body["env"]![0]!["left"] = "empty";
        body["env"]![0]!["right"] = "nonempty";
        body["scope_gaps"] = new JsonArray("tools");
        body["scope_mismatch"] = new JsonArray("tools");
        Reports(pair, drift: data.ToJsonString());
        string[] args = ["compare", "before", "after", "--drift-report", "delta.json"];
        var report = RunIn(pair.Root, args);
        Assert.Equal(0, report.Exit);
        Assert.Contains("仅顺序变化", report.StdOut);
        Assert.Contains("仅比较状态", report.StdOut);
        Assert.Contains("采集缺口", report.StdOut);
        var diag = Envelope(RunIn(pair.Root, [.. args, "--json"]).StdOut).GetProperty("result").GetProperty("diagnostics");
        Assert.True(diag.GetProperty("drift").GetProperty("env_state_only").GetBoolean());
        Assert.Equal("tools", diag.GetProperty("drift").GetProperty("scope_mismatch")[0].GetString());
    }

    [Fact]
    public void Compare_DiagnosticsLimitsAndMissing()
    {
        using var pair = new RecordPair();
        pair.Save("before", 1);
        pair.Save("after", 1);
        string path = Path.Combine(pair.Root, "secret.json");
        CliResult Read(string before = "before") => RunIn(pair.Root, "compare", before, "after", "--json", "--drift-report", "secret.json");
        foreach (var missing in new[] { Read(), Read("secret-record") })
        {
            Assert.Equal(4, missing.Exit);
            Assert.DoesNotContain("secret", missing.StdOut + missing.StdErr);
        }
        File.WriteAllBytes(path, [0xff, 0xfe, 0]);
        Assert.Equal(3, Read().Exit);
        File.WriteAllText(path, Delta.PadRight((int)RunRecord.MaxBytes));
        Assert.Equal(0, Read().Exit);
        File.AppendAllText(path, " ");
        Assert.Equal(3, Read().Exit);
        Assert.Equal(3, RunIn(pair.Root, "compare", "before", "after", "--drift-report", "before").Exit);
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(pair.Root, "link"), path);
            Assert.Equal(3, RunIn(pair.Root, "compare", "before", "after", "--drift-report", "link").Exit);
        }
    }
}
