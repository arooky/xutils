using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using static Whichx.Tests.CliRunner;

namespace Whichx.Tests;

/// <summary>同一契约矩阵可验证进程内 CLI 或显式指定的本平台 Native AOT 实物。</summary>
public class JsonSchemaContractTests
{
    private static readonly string SchemaText = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "whichx-output.schema.json"));
    private static readonly JsonSchema Schema = Build(SchemaText);

    private static JsonSchema Build(string text)
    {
        using JsonDocument document = JsonDocument.Parse(text);
        return JsonSchema.Build(document.RootElement.Clone(),
            new BuildOptions { Dialect = Dialect.Draft202012, SchemaRegistry = new() });
    }

    private static void Valid(JsonNode node)
        => Assert.True(Schema.Evaluate(JsonSerializer.SerializeToElement(node)).IsValid, node.ToJsonString());

    private static void Invalid(JsonNode node)
        => Assert.False(Schema.Evaluate(JsonSerializer.SerializeToElement(node)).IsValid, node.ToJsonString());

    private static JsonObject Envelope(CliResult result, int exit)
    {
        Assert.Equal(exit, result.Exit);
        Assert.Empty(result.StdErr);
        JsonObject value = JsonNode.Parse(result.StdOut)!.AsObject();
        Valid(value);
        Assert.Equal(JsonOut.ToolName, value["tool"]!.GetValue<string>());
        Assert.Equal(JsonOut.ToolVersion, value["version"]!.GetValue<string>());
        return value;
    }

    private static CliResult Invoke(string? stdin, string path, string cwd, params string[] args)
    {
        string? executable = Environment.GetEnvironmentVariable("XUTILS_WHICHX_SCHEMA_EXE");
        if (executable is null) return RunInCwd(cwd, stdin, path, TestPathExt, args);
        Assert.True(Path.IsPathFullyQualified(executable) && File.Exists(executable), "实物路径必须存在且为绝对路径");
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.Environment["PATH"] = path;
        start.Environment["PATHEXT"] = TestPathExt;
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using Process process = Process.Start(start)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        process.StandardInput.Write(stdin ?? "");
        process.StandardInput.Close();
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            Assert.Fail("Whichx 实物契约调用超时");
        }
        return new CliResult(process.ExitCode, stdout.GetAwaiter().GetResult().Replace("\r\n", "\n"),
            stderr.GetAwaiter().GetResult().Replace("\r\n", "\n"));
    }

    [Fact]
    public void Schema_UsesExplicitDialectAndLocalReferences_RejectsInvalidSchema()
    {
        JsonNode schema = JsonNode.Parse(SchemaText)!;
        Assert.Equal("https://json-schema.org/draft/2020-12/schema", schema["$schema"]!.GetValue<string>());
        CheckReferences(schema);
        Assert.ThrowsAny<Exception>(() => Build("{\"type\":\"not-a-json-type\"}"));
    }

    private static void CheckReferences(JsonNode? node)
    {
        if (node is JsonObject obj)
            foreach ((string name, JsonNode? value) in obj)
            {
                if (name == "$ref") Assert.StartsWith("#/$defs/", value!.GetValue<string>());
                CheckReferences(value);
            }
        else if (node is JsonArray array)
            foreach (JsonNode? value in array) CheckReferences(value);
    }

    [Fact]
    public void DefaultQueryAndResolve_ShareEnvelope_WithoutUnrequestedFields()
    {
        using var temp = new TempPath();
        string bin = temp.Dir("中文 bin");
        string file = TempPath.Exe(bin, ExeName("tool"));
        CliResult direct = Invoke(null, bin, temp.Root, "tool", "--json");
        JsonObject envelope = Envelope(direct, 0);
        Assert.Equal(direct.StdOut, Invoke(null, bin, temp.Root, "resolve", "tool", "--json").StdOut);
        Assert.Equal(direct.StdOut, Invoke(null, bin, temp.Root, "tool", "--json", "--quiet").StdOut);
        JsonNode result = envelope["result"]!;
        Assert.Equal(file, result["selected"]!.GetValue<string>());
        Assert.Equal(new[] { "candidates", "command", "selected" }, result.AsObject().Select(x => x.Key).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "directory", "path", "path_index" }, result["candidates"]![0]!.AsObject().Select(x => x.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Enrichment_PreservesOmissionAndExplicitNull_AndWhyFirstCandidateRule()
    {
        using var temp = new TempPath();
        string first = temp.Dir("first"), second = temp.Dir("second");
        TempPath.Exe(first, ExeName("tool"));
        TempPath.Exe(second, ExeName("tool"));
        string path = JoinPath(first, second);
        JsonNode result = Envelope(Invoke(null, path, temp.Root, "resolve", "tool", "--json", "--why", "--trace",
            "--probe-version", "--stat", "--hash", "--relative"), 0)["result"]!;
        JsonObject one = result["candidates"]![0]!.AsObject();
        Assert.False(one.ContainsKey("shadow"));
        Assert.True(one.ContainsKey("file_version"));
        Assert.Null(one["file_version"]); // 自建空文件没有 PE 版本资源。
        Assert.Equal(0, one["size_bytes"]!.GetValue<long>());
        Assert.NotNull(one["modified_utc"]);
        Assert.Matches("^[0-9a-f]{16}$", one["content_hash"]!.GetValue<string>());
        Assert.Equal(Path.Combine("first", ExeName("tool")), one["relative"]!.GetValue<string>());
        Assert.True(one["trace"]!.AsObject().ContainsKey("target"));
        Assert.Equal("later_path_directory", result["candidates"]![1]!["shadow"]!["kind"]!.GetValue<string>());
        Assert.Equal(1, result["selection"]!["path_index"]!.GetValue<int>());
        Assert.Equal("process_path", result["lookup"]!["scope"]!.GetValue<string>());
        if (!OperatingSystem.IsWindows()) Assert.Null(result["selection"]!["extension"]);
    }

    [Fact]
    public void MissingQuery_KeepsResultAndError_WhyOmitsSelection()
    {
        using var temp = new TempPath();
        JsonObject missing = Envelope(Invoke(null, temp.Root, temp.Root, "missing", "--json", "--why"), 1);
        Assert.False(missing["ok"]!.GetValue<bool>());
        Assert.Equal("not_found", missing["error"]!["code"]!.GetValue<string>());
        Assert.NotNull(missing["result"]);
        Assert.Null(missing["result"]!["selected"]);
        Assert.Empty(missing["result"]!["candidates"]!.AsArray());
        Assert.False(missing["result"]!.AsObject().ContainsKey("selection"));
        Assert.NotNull(missing["result"]!["lookup"]);
    }

    [Theory]
    [InlineData("invalid-name", 3, "invalid_command_name")]
    [InlineData("missing-env", 4, "env_file_not_found")]
    [InlineData("invalid-env", 3, "invalid_env_file")]
    [InlineData("missing-env-path", 4, "env_file_not_found")]
    [InlineData("invalid-env-path", 3, "invalid_env_file")]
    public void InputErrors_UseNullResult(string scenario, int exit, string code)
    {
        using var temp = new TempPath();
        string bad = Path.Combine(temp.Root, "invalid.json");
        File.WriteAllText(bad, "{not json}");
        string[] args = scenario switch
        {
            "invalid-name" => ["resolve", "bin/tool", "--json"],
            "missing-env" => ["resolve", "tool", "--env", Path.Combine(temp.Root, "missing.json"), "--json"],
            "missing-env-path" => ["path", "--env", Path.Combine(temp.Root, "missing.json"), "--json"],
            "invalid-env-path" => ["path", "--env", bad, "--json"],
            _ => ["resolve", "tool", "--env", bad, "--json"],
        };
        JsonObject error = Envelope(Invoke(null, temp.Root, temp.Root, args), exit);
        Assert.Null(error["result"]);
        Assert.Equal(code, error["error"]!["code"]!.GetValue<string>());
    }

    [Fact]
    public void Snapshot_ExplainsScope_AndPathProblemsKeepOkTrue()
    {
        using var temp = new TempPath();
        string bin = temp.Dir("bin");
        TempPath.Exe(bin, ExeName("tool"));
        string path = JoinPath(bin, bin, Path.Combine(temp.Root, "missing"));
        string snapshot = Path.Combine(temp.Root, "env.json");
        File.WriteAllText(snapshot, JsonSerializer.Serialize(new { path, pathext = TestPathExt }));
        JsonObject found = Envelope(Invoke(null, temp.Root, temp.Root, "tool", "--env", snapshot, "--why", "--json"), 0);
        Assert.Equal("env_snapshot", found["result"]!["lookup"]!["scope"]!.GetValue<string>());
        foreach (string[] filters in new[] { Array.Empty<string>(), new[] { "--missing" }, new[] { "--duplicates" } })
        {
            JsonObject report = Envelope(Invoke(null, path, temp.Root, ["path", "--json", .. filters]), 1);
            Assert.True(report["ok"]!.GetValue<bool>());
            Assert.Null(report["error"]);
            Assert.Equal(Path.PathSeparator.ToString(), report["result"]!["separator"]!.GetValue<string>());
            Assert.Equal(1, report["result"]!["missing_count"]!.GetValue<int>());
            Assert.Equal(1, report["result"]!["duplicate_count"]!.GetValue<int>());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Jsonl_ValidatesEachRow_AndPreservesBatchError(bool nulInput)
    {
        using var temp = new TempPath();
        string bin = temp.Dir("bin");
        TempPath.Exe(bin, ExeName("tool"));
        string stdin = string.Join(nulInput ? '\0' : '\n', new[] { "tool", "missing", "bin/tool", "tool" });
        CliResult result = Invoke(stdin, bin, temp.Root,
            nulInput ? ["-", "--read0", "--json", "--why"] : ["resolve", "-", "--json", "--why"]);
        Assert.Equal(3, result.Exit);
        Assert.Empty(result.StdErr);
        JsonObject[] rows = result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => JsonNode.Parse(s)!.AsObject()).ToArray();
        Assert.Equal(4, rows.Length);
        foreach (JsonObject row in rows) { Valid(row); Assert.False(row.ContainsKey("tool")); }
        Assert.False(rows[1].ContainsKey("error"));
        Assert.Equal("invalid_command_name", rows[2]["error"]!["code"]!.GetValue<string>());
        Assert.Null(rows[2]["selected"]);
        Assert.Equal(rows[0].ToJsonString(), rows[3].ToJsonString());
        Assert.Equal(result.StdOut, Invoke(null, bin, temp.Root,
            "tool", "missing", "bin/tool", "tool", "--json", "--why").StdOut);
    }

    [Fact]
    public void UsageErrors_AreNotFalselyRequiredToBeJson()
    {
        using var temp = new TempPath();
        foreach (string[] args in new[] { new[] { "--json", "--unknown-option" }, new[] { "tool", "--json", "-0" }, new[] { "completion", "bash", "--json" } })
        {
            CliResult result = Invoke(null, temp.Root, temp.Root, args);
            Assert.Equal(2, result.Exit); Assert.Empty(result.StdOut); Assert.NotEmpty(result.StdErr);
        }
    }

    [Theory]
    [InlineData("missing-required")]
    [InlineData("wrong-tool")]
    [InlineData("wrong-command")]
    [InlineData("wrong-type")]
    [InlineData("success-error")]
    [InlineData("missing-candidates")]
    [InlineData("wrong-index")]
    [InlineData("partial-stat")]
    [InlineData("null-trace")]
    [InlineData("unknown-trace")]
    [InlineData("first-shadow")]
    [InlineData("invalid-hash")]
    [InlineData("invalid-version")]
    [InlineData("null-success")]
    [InlineData("missing-error")]
    [InlineData("wrong-result-shape")]
    public void Schema_RejectsContractViolations(string mutation)
    {
        using var temp = new TempPath();
        string bin = temp.Dir("bin"); TempPath.Exe(bin, ExeName("tool"));
        JsonObject root = Envelope(Invoke(null, bin, temp.Root, "tool", "--json"), 0);
        JsonObject query = root["result"]!.AsObject(), candidate = query["candidates"]![0]!.AsObject();
        switch (mutation)
        {
            case "missing-required": root.Remove("version"); break;
            case "wrong-tool": root["tool"] = "pathx"; break;
            case "wrong-command": root["command"] = "completion"; break;
            case "wrong-type": root["ok"] = "true"; break;
            case "success-error": root["error"] = new JsonObject { ["code"] = "not_found", ["message"] = "missing" }; break;
            case "missing-candidates": query["candidates"] = new JsonArray(); break;
            case "wrong-index": candidate["path_index"] = 0; break;
            case "partial-stat": candidate["size_bytes"] = 0; break;
            case "null-trace": candidate["trace"] = null; break;
            case "unknown-trace": candidate["trace"] = new JsonObject { ["type"] = "unsupported", ["target"] = null, ["chain"] = new JsonArray() }; break;
            case "first-shadow": candidate["shadow"] = new JsonObject { ["kind"] = "later_path_directory", ["by"] = 1 }; break;
            case "invalid-hash": candidate["content_hash"] = "NOT-A-HASH"; break;
            case "invalid-version": root["version"] = "latest"; break;
            case "null-success": root["result"] = null; break;
            case "missing-error": root.Remove("error"); break;
            case "wrong-result-shape": root["command"] = "path"; break;
        }
        Invalid(root);
    }

    [Fact]
    public void Schema_AllowsUnknownExtensionsAndLaterPatch_ButRejectsEnvelopeInsideJsonl()
    {
        using var temp = new TempPath();
        string bin = temp.Dir("bin"); TempPath.Exe(bin, ExeName("tool"));
        JsonObject root = Envelope(Invoke(null, bin, temp.Root, "tool", "--json"), 0);
        root["future_metadata"] = new JsonObject { ["enabled"] = true };
        root["result"]!["candidates"]![0]!["future_hint"] = "compatible extension";
        root["version"] = "0.7.123";
        Valid(root);
        JsonObject row = root["result"]!.DeepClone().AsObject();
        row["tool"] = "whichx";
        Invalid(row);
    }

    [Fact]
    public void ProductIdentityAndHelp_AreIndependentOfSchemaVersionPattern()
    {
        using var temp = new TempPath();
        CliResult version = Invoke(null, temp.Root, temp.Root, "--version");
        Assert.Equal(0, version.Exit); Assert.Equal($"whichx {JsonOut.ToolVersion}\n", version.StdOut); Assert.Empty(version.StdErr);
        CliResult help = Invoke(null, temp.Root, temp.Root, "--help");
        Assert.Equal(0, help.Exit); Assert.Contains("whichx", help.StdOut); Assert.Empty(help.StdErr);
    }
}
