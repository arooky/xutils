using System.Text.Json;
using System.Text.Json.Nodes;

namespace Runx.Tests;

public partial class ShowTests
{
    [Theory]
    [InlineData("duration_ms", "-0.25")]
    [InlineData("timeout_ms", "-1")]
    [InlineData("duration_ms", "1e999")]
    [InlineData("timed_out", "true")]
    [InlineData("cancelled", "true")]
    [InlineData("exit_code", "0")]
    [InlineData("exit_code", "null")]
    [InlineData("context", """{"working_directory":"secret","platform":"linux","path_source":"unavailable","executable_path":"secret"}""")]
    public void CorruptRecord_AllReadersRefuseBeforeOutput(string key, string value)
    {
        using var pair = new RecordPair();
        pair.Save("before", 1);
        var path = Path.Combine(pair.Root, "before", "run.json");
        var record = JsonNode.Parse(File.ReadAllText(path))!;
        record["result"]![key] = JsonNode.Parse(value);
        File.WriteAllText(path, record.ToJsonString());
        AssertInvalid(RunIn(pair.Root, "show", "before", "--json"));
        // output 直接写 OS 句柄，不能用 Console.SetOut 截取。实物双轨见 output_acceptance.py。
        var dir = Path.Combine(pair.Root, "before");
        var failure = Assert.Throws<RunxException>(() => OutputReader.Read(dir, "stdout", 0, 1, null));
        Assert.Equal("invalid_record", failure.Code);
        AssertInvalid(RunIn(pair.Root, "compare", "before", "missing", "--json"));
        var raw = Assert.Throws<RunxException>(() => OutputReader.Read(dir, "stdout", 0, null,
            (_, _) => Assert.Fail("记录损坏时不得输出原字节")));
        Assert.Equal(3, raw.ExitCode);
        Assert.DoesNotContain("secret", raw.Message);
    }

    [Theory]
    [InlineData("\"ok\":false", "\"ok\":true,\"ok\":false")]
    [InlineData("\"record_version\":1", "\"record_version\":2,\"record_version\":1")]
    [InlineData("\"exit_code\":7", "\"exit_\\u0063ode\":0,\"exit_code\":7")]
    [InlineData("\"code\":", "\"code\":\"secret\",\"code\":")]
    [InlineData("\"ok\":false", "\"ok\":true")]
    [InlineData("\"nonzero_exit\"", "\"timeout\"")]
    [InlineData("\"exit_code\":7", "\"exit_code\":null,\"timed_out\":true,\"cancelled\":true")]
    public void Record_Conflicts_DoNotLeak(string original, string replacement)
    {
        using var pair = new RecordPair();
        pair.Save("before", 1);
        string record = File.ReadAllText(Path.Combine(pair.Root, "before", "run.json"));
        string corrupt = record.Replace(original, replacement, StringComparison.Ordinal);
        Assert.NotEqual(record, corrupt);
        var failure = Assert.Throws<RunxException>(() => RunRecord.Parse(corrupt));
        Assert.Equal("invalid_record", failure.Code);
        Assert.DoesNotContain("secret", failure.Message);
    }

    [Fact]
    public void Legacy_InterruptedStatesAndRoundedTimes()
    {
        using var pair = new RecordPair();
        pair.Save("before", 0, "timed_out");
        var record = JsonNode.Parse(File.ReadAllText(Path.Combine(pair.Root, "before", "run.json")))!;
        var result = record["result"]!;
        result["duration_ms"] = null;
        result["timeout_ms"] = 0;
        Assert.True(RunRecord.Parse(record.ToJsonString()).TimedOut);
        result["timeout_ms"] = null;
        Assert.Throws<RunxException>(() => RunRecord.Parse(record.ToJsonString()));
        result["timeout_ms"] = 1;
        result["cancelled"] = true;
        Assert.Throws<RunxException>(() => RunRecord.Parse(record.ToJsonString()));
    }

    [Fact]
    public void Context_HelpExample_RoundTrip_ComparisonDoesNotDisclose()
    {
        using var pair = new RecordPair();
        var saved = RunIn(pair.Root, "--context", "--out", "before", "--", "dotnet", "--version");
        Assert.Equal(0, saved.Exit);
        Assert.DoesNotContain("platform", saved.StdOut);
        string path = Path.Combine(pair.Root, "before", "run.json");
        var record = JsonNode.Parse(File.ReadAllText(path))!;
        var details = record["result"]!["context"]!;
        Assert.Equal(4, details.AsObject().Count);
        Assert.False(record["result"]!.AsObject().ContainsKey("env"));
        var shown = RunIn(pair.Root, "show", "before", "--json");
        Assert.Equal(0, shown.Exit);
        Assert.True(JsonNode.DeepEquals(details, JsonNode.Parse(shown.StdOut)!["result"]!["context"]));
        Assert.Contains("platform", RunIn(pair.Root, "show", "before", "-v").StdOut);
        Assert.Equal(0, RunIn(pair.Root, "--out", "after", "--", "dotnet", "--version").Exit);
        var mixed = RunIn(pair.Root, "compare", "before", "after", "--json");
        Assert.Equal(0, mixed.Exit);
        var change = Envelope(mixed.StdOut).GetProperty("result").GetProperty("context");
        Assert.Equal(JsonValueKind.Null, change.GetProperty("after_source").ValueKind);
        Assert.Equal(JsonValueKind.Null, change.GetProperty("platform_changed").ValueKind);
        details["working_directory"] = "/secret";
        details["executable_path"] = "/secret/image";
        details["path_source"] = "explicit_path";
        File.WriteAllText(Path.Combine(pair.Root, "after", "run.json"), record.ToJsonString());
        foreach (string option in new[] { "--json", "-v" })
        {
            var compared = RunIn(pair.Root, "compare", "before", "after", option);
            Assert.Equal(0, compared.Exit);
            Assert.DoesNotContain("secret", compared.StdOut + compared.StdErr);
            if (option == "--json")
            {
                change = Envelope(compared.StdOut).GetProperty("result").GetProperty("context");
                Assert.True(change.GetProperty("working_directory_changed").GetBoolean());
                Assert.Equal(JsonValueKind.Null, change.GetProperty("executable_path_changed").ValueKind);
            }
        }
        File.WriteAllText(path, record.ToJsonString().Replace("\"platform\":", "\"platform\":\"linux\",\"platform\":"));
        AssertInvalid(RunIn(pair.Root, "show", "before", "--json"));
    }

    [Fact]
    public void DryRun_DoesNotInventAProcessImage_OfflineRejectsExecutionOptions()
    {
        using var pair = new RecordPair();
        foreach (string command in new[] { "absent", "./absent" })
        {
            var result = RunIn(pair.Root, "--context", "--dry-run", "--json", "--", command);
            Assert.Equal(0, result.Exit);
            var details = Envelope(result.StdOut).GetProperty("result").GetProperty("context");
            bool explicitPath = command.Contains('/');
            Assert.Equal(explicitPath ? "explicit_path" : "unavailable", details.GetProperty("path_source").GetString());
            Assert.Equal(explicitPath ? Path.Combine(pair.Root, "absent") : null, details.GetProperty("executable_path").GetString());
        }
        foreach (string action in new[] { "show", "compare", "output" })
        {
            string[] args = action == "compare" ? ["a", "b"] : ["a"];
            Assert.Equal(2, Run(["--context", action, .. args]).Exit);
            Assert.Equal(2, Run([action, .. args, "--context"]).Exit);
        }
        Assert.Equal(3, Run("--timeout", "4294967295ms", "--", "absent").Exit);
    }
}
