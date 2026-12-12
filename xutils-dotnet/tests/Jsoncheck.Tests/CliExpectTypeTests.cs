using System.Text;
using System.Text.Json;
using Jsoncheck;

namespace Jsoncheck.Tests;

/// <summary>命令级 --expect-type：双轨、组合、优先级、读取前拒绝。</summary>
public partial class CliTests
{
    /// <summary>示例即契约：jsoncheck --expect-type object config.json</summary>
    [Fact]
    public void Example_ExpectTypeObject_ValidatesFile()
    {
        using var tmp = new TempDir();
        tmp.Write("config.json", """{"name":"xutils","ok":true}""");
        CliResult r = RunInCwd(tmp.Root, "--expect-type", "object", "config.json");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.StartsWith("valid\n", r.StdOut);
        Assert.Contains("root_kind  object", r.StdOut);
        Assert.DoesNotContain("expected_type", r.StdOut);
        Assert.Empty(r.StdErr);
    }

    [Theory]
    [InlineData("{}", "object")]
    [InlineData("[]", "array")]
    [InlineData("\"x\"", "string")]
    [InlineData("1.5", "number")]
    [InlineData("true", "boolean")]
    [InlineData("false", "boolean")]
    [InlineData("null", "null")]
    public void ExpectType_SixKinds_HumanAndJson(string json, string type)
    {
        CliResult human = RunWithStdin(json, "--expect-type", type, "-");
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Contains($"root_kind  {type}", human.StdOut);

        CliResult quiet = RunWithStdin(json, "-q", "--expect-type", type, "-");
        Assert.Equal(ExitCodes.Ok, quiet.Exit);
        Assert.Equal("valid\n", quiet.StdOut);

        CliResult envelope = RunWithStdin(json, "--json", "--expect-type", type, "-");
        Assert.Equal(ExitCodes.Ok, envelope.Exit);
        JsonElement result = Envelope(envelope.StdOut).GetProperty("result");
        Assert.True(result.GetProperty("valid").GetBoolean());
        Assert.Equal(type, result.GetProperty("root_kind").GetString());
        Assert.Equal(type, result.GetProperty("expected_type").GetString());
        Assert.Equal(JsonValueKind.String, result.GetProperty("expected_type").ValueKind);
    }

    [Fact]
    public void ExpectType_JsonNullAndStringNull_AreDistinct()
    {
        CliResult jsonNull = RunWithStdin("null", "--json", "--expect-type", "null", "-");
        Assert.Equal(ExitCodes.Ok, jsonNull.Exit);
        JsonElement matched = Envelope(jsonNull.StdOut).GetProperty("result");
        Assert.Equal("null", matched.GetProperty("root_kind").GetString());
        Assert.Equal("null", matched.GetProperty("expected_type").GetString());
        Assert.Contains("\"expected_type\":\"null\"", jsonNull.StdOut.Replace(" ", ""));

        CliResult text = RunWithStdin("\"null\"", "--json", "--expect-type", "null", "-");
        Assert.Equal(ExitCodes.ResultNo, text.Exit);
        JsonElement env = Envelope(text.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("type_mismatch", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("string", env.GetProperty("result").GetProperty("root_kind").GetString());
        Assert.Equal("null", env.GetProperty("result").GetProperty("expected_type").GetString());

        CliResult asString = RunWithStdin("\"null\"", "--expect-type", "string", "-q", "-");
        Assert.Equal(ExitCodes.Ok, asString.Exit);
        Assert.Equal("valid\n", asString.StdOut);
    }

    [Fact]
    public void ExpectType_Unset_OmitsField()
    {
        CliResult r = RunWithStdin("null", "--json", "-");
        Assert.Equal(ExitCodes.Ok, r.Exit);
        Assert.False(Envelope(r.StdOut).GetProperty("result").TryGetProperty("expected_type", out _));
        Assert.DoesNotContain("expected_type", r.StdOut);
    }

    [Fact]
    public void ExpectType_Mismatch_HumanQuietVerboseJson()
    {
        CliResult human = RunWithStdin("""{"a":1}""", "--expect-type", "array", "-");
        Assert.Equal(ExitCodes.ResultNo, human.Exit);
        Assert.StartsWith("invalid\n", human.StdOut);
        Assert.Contains("expected root type 'array', found 'object'", human.StdOut);
        Assert.DoesNotContain("line", human.StdOut);
        Assert.DoesNotContain("column", human.StdOut);
        Assert.Empty(human.StdErr);

        CliResult quiet = RunWithStdin("""{"a":1}""", "-q", "--expect-type", "array", "-");
        Assert.Equal(ExitCodes.ResultNo, quiet.Exit);
        Assert.Equal("invalid\n", quiet.StdOut);

        CliResult verbose = RunWithStdin("""{"a":1}""", "-v", "--expect-type", "array", "-");
        Assert.Equal(ExitCodes.ResultNo, verbose.Exit);
        Assert.Equal(human.StdOut, verbose.StdOut);
        Assert.DoesNotContain("^", verbose.StdErr);
        Assert.DoesNotContain("line=", verbose.StdErr);

        CliResult json = RunWithStdin("""{"a":1}""", "--json", "--expect-type", "array", "-");
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("0.10.0", env.GetProperty("version").GetString());
        Assert.Equal("type_mismatch", env.GetProperty("error").GetProperty("code").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.False(result.GetProperty("valid").GetBoolean());
        Assert.Equal("object", result.GetProperty("root_kind").GetString());
        Assert.Equal(1, result.GetProperty("property_count").GetInt32());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("element_count").ValueKind);
        Assert.Equal(2, result.GetProperty("depth").GetInt32());
        Assert.Equal(7, result.GetProperty("bytes").GetInt32());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("line").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("column").ValueKind);
        Assert.Equal("array", result.GetProperty("expected_type").GetString());
        Assert.False(result.TryGetProperty("get", out _));
        Assert.False(result.TryGetProperty("pretty", out _));
    }

    [Fact]
    public void ExpectType_Pretty_MatchPrintsBody_MismatchKeepsJsonPrettyOnly()
    {
        CliResult match = RunWithStdin("""{"a":1}""", "--pretty", "--expect-type", "object", "-");
        Assert.Equal(ExitCodes.Ok, match.Exit);
        Assert.Equal("{\n  \"a\": 1\n}\n", match.StdOut);

        CliResult mismatch = RunWithStdin("""{"a":1}""", "--pretty", "--expect-type", "array", "-");
        Assert.Equal(ExitCodes.ResultNo, mismatch.Exit);
        Assert.StartsWith("invalid\n", mismatch.StdOut);
        Assert.DoesNotContain("\"a\"", mismatch.StdOut);

        CliResult json = RunWithStdin("""{"a":1}""", "--json", "--pretty", "--expect-type", "array", "-");
        Assert.Equal(ExitCodes.ResultNo, json.Exit);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal("{\n  \"a\": 1\n}\n", result.GetProperty("pretty").GetString());
        Assert.Equal("type_mismatch", Envelope(json.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public void ExpectType_Get_MatchExtracts_MismatchDoesNot()
    {
        CliResult match = RunWithStdin("""{"a":{"b":1}}""", "--expect-type", "object", "--get", "/a/b", "-");
        Assert.Equal(ExitCodes.Ok, match.Exit);
        Assert.Equal("1\n", match.StdOut);

        CliResult json = RunWithStdin("""{"a":{"b":1}}""", "--json", "--expect-type", "object", "--get", "/a/b", "-");
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("get").GetInt32());
        Assert.Equal("object", result.GetProperty("expected_type").GetString());
        Assert.Equal(3, result.GetProperty("depth").GetInt32());

        CliResult mismatch = RunWithStdin("""{"a":1}""", "--expect-type", "array", "--get", "/a", "-");
        Assert.Equal(ExitCodes.ResultNo, mismatch.Exit);
        Assert.Contains("found 'object'", mismatch.StdOut);
        Assert.DoesNotContain("1\n", mismatch.StdOut);
    }

    [Fact]
    public void ExpectType_ErrorPriority_SyntaxDuplicateTypePointer()
    {
        CliResult syntax = RunWithStdin("{", "--expect-type", "array", "--get", "not-a-pointer", "-");
        Assert.Equal(ExitCodes.ResultNo, syntax.Exit);
        Assert.Contains("line", syntax.StdOut);
        Assert.DoesNotContain("type_mismatch", syntax.StdOut);

        CliResult syntaxJson = RunWithStdin("{", "--json", "--expect-type", "array", "--get", "not-a-pointer", "-");
        JsonElement syntaxEnv = Envelope(syntaxJson.StdOut);
        Assert.Equal("invalid_json", syntaxEnv.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("array", syntaxEnv.GetProperty("result").GetProperty("expected_type").GetString());
        Assert.Equal(JsonValueKind.Null, syntaxEnv.GetProperty("result").GetProperty("root_kind").ValueKind);

        CliResult duplicate = RunWithStdin(
            """{"a":1,"a":2}""", "--duplicate-keys", "--expect-type", "array", "--get", "/a", "-");
        Assert.Equal(ExitCodes.ResultNo, duplicate.Exit);
        Assert.Contains("duplicate object key", duplicate.StdOut);
        Assert.DoesNotContain("expected root type", duplicate.StdOut);

        CliResult duplicateJson = RunWithStdin(
            """{"a":1,"a":2}""", "--json", "--duplicate-keys", "--expect-type", "array", "-");
        JsonElement dupEnv = Envelope(duplicateJson.StdOut);
        Assert.Equal("duplicate_keys", dupEnv.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("array", dupEnv.GetProperty("result").GetProperty("expected_type").GetString());
        Assert.False(dupEnv.GetProperty("result").TryGetProperty("get", out _));

        CliResult typeOverPointer = RunWithStdin("{}", "--expect-type", "array", "--get", "not-a-pointer", "-");
        Assert.Equal(ExitCodes.ResultNo, typeOverPointer.Exit);
        Assert.Contains("found 'object'", typeOverPointer.StdOut);
        Assert.DoesNotContain("invalid_pointer", typeOverPointer.StdOut);
        Assert.DoesNotContain("invalid_pointer", typeOverPointer.StdErr);

        CliResult pointer = RunWithStdin("{}", "--expect-type", "object", "--get", "not-a-pointer", "--json", "-");
        Assert.Equal(ExitCodes.InvalidInput, pointer.Exit);
        Assert.Equal("invalid_pointer", Envelope(pointer.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(pointer.StdOut).GetProperty("result").ValueKind);

        CliResult missing = RunWithStdin("{}", "--json", "--expect-type", "object", "--get", "/no", "-");
        Assert.Equal(ExitCodes.ResultNo, missing.Exit);
        JsonElement missingEnv = Envelope(missing.StdOut);
        Assert.Equal("not_found", missingEnv.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("object", missingEnv.GetProperty("result").GetProperty("expected_type").GetString());
        Assert.False(missingEnv.GetProperty("result").TryGetProperty("get", out _));
    }

    [Fact]
    public void ExpectType_StillRejectsPrettyWithGetAndMultiFile()
    {
        CliResult prettyGet = Run("--pretty", "--get", "/a", "--expect-type", "object", "no-such-expect-combo.json");
        Assert.Equal(ExitCodes.Usage, prettyGet.Exit);
        Assert.DoesNotContain("not_found", prettyGet.StdErr);
        Assert.DoesNotContain("path does not exist", prettyGet.StdOut + prettyGet.StdErr);

        using var tmp = new TempDir();
        string a = tmp.Write("a.json", "{}");
        string b = tmp.Write("b.json", "[]");
        CliResult prettyMulti = Run("--pretty", "--expect-type", "object", a, b);
        Assert.Equal(ExitCodes.Usage, prettyMulti.Exit);
        Assert.Empty(prettyMulti.StdOut);

        CliResult getMulti = Run("--get", "/0", "--expect-type", "array", a, b);
        Assert.Equal(ExitCodes.Usage, getMulti.Exit);
        Assert.Empty(getMulti.StdOut);
    }

    [Fact]
    public void ExpectType_MultiFile_ContinuesAndOmitsEmptyColumns()
    {
        using var tmp = new TempDir();
        string obj = tmp.Write("obj.json", """{"a":1}""");
        string arr = tmp.Write("arr.json", "[1,2]");
        string bad = tmp.Write("bad.json", "{");
        string missing = Path.Combine(tmp.Root, "missing.json");

        CliResult mixed = Run("--expect-type", "array", obj, arr, bad);
        Assert.Equal(ExitCodes.ResultNo, mixed.Exit);
        string[] lines = mixed.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.Contains("invalid", lines[0]);
        Assert.Contains("found 'object'", lines[0]);
        Assert.DoesNotContain("line=", lines[0]);
        Assert.DoesNotContain("column=", lines[0]);
        Assert.StartsWith("valid", lines[1]);
        Assert.Contains("line=", lines[2]);

        CliResult quiet = Run("-q", "--expect-type", "array", obj, arr);
        Assert.Equal(ExitCodes.ResultNo, quiet.Exit);
        Assert.Equal("invalid\nvalid\n", quiet.StdOut);

        CliResult json = Run("--json", "--expect-type", "array", obj, missing);
        Assert.Equal(ExitCodes.NotFound, json.Exit);
        JsonElement[] rows = Jsonl(json.StdOut);
        Assert.Equal(2, rows.Length);
        Assert.False(rows[0].GetProperty("ok").GetBoolean());
        Assert.Equal("type_mismatch", rows[0].GetProperty("error").GetProperty("code").GetString());
        Assert.Equal("object", rows[0].GetProperty("result").GetProperty("root_kind").GetString());
        Assert.Equal("array", rows[0].GetProperty("result").GetProperty("expected_type").GetString());
        Assert.Equal(1, rows[0].GetProperty("result").GetProperty("property_count").GetInt32());
        Assert.Equal("not_found", rows[1].GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("result").ValueKind);
    }

    [Theory]
    [InlineData("--expect-type")]
    [InlineData("--expect-type", "Object")]
    [InlineData("--expect-type", "NULL")]
    [InlineData("--expect-type", "true")]
    [InlineData("--expect-type", "false")]
    [InlineData("--expect-type", "")]
    [InlineData("--expect-type", "object", "--expect-type", "array")]
    [InlineData("--expect-type", "null", "--expect-type", "null")]
    public void ExpectType_UsageRejectedBeforeRead(params string[] args)
    {
        string sentinel = "no-such-expect-type-read.json";
        CliResult r = Run([.. args, sentinel]);
        Assert.Equal(ExitCodes.Usage, r.Exit);
        string combined = r.StdOut + r.StdErr;
        Assert.DoesNotContain("path does not exist", combined);
        Assert.DoesNotContain("not_found", combined);
        Assert.DoesNotContain("valid", r.StdOut);
    }

    [Fact]
    public void ExpectType_UsageDoesNotReadStdin()
    {
        CliResult r = RunWithStdin("{\"marker\":1}", "--expect-type", "nope", "-");
        Assert.Equal(ExitCodes.Usage, r.Exit);
        Assert.DoesNotContain("marker", r.StdOut);
        Assert.DoesNotContain("marker", r.StdErr);
        Assert.DoesNotContain("root_kind", r.StdOut);
    }

    [Fact]
    public void ExpectType_StdinBomAndInvalidUtf8()
    {
        CliResult bom = RunWithStdinBytes([0xEF, 0xBB, 0xBF, (byte)'[', (byte)']'], "--json", "--expect-type", "array", "-");
        Assert.Equal(ExitCodes.Ok, bom.Exit);
        JsonElement bomResult = Envelope(bom.StdOut).GetProperty("result");
        Assert.Equal(2, bomResult.GetProperty("bytes").GetInt32());
        Assert.Equal("array", bomResult.GetProperty("expected_type").GetString());

        CliResult bomMismatch = RunProcess([0xEF, 0xBB, 0xBF, (byte)'{', (byte)'}'], "--json", "--expect-type", "string", "-");
        Assert.Equal(ExitCodes.ResultNo, bomMismatch.Exit);
        JsonElement mismatch = Envelope(bomMismatch.StdOut).GetProperty("result");
        Assert.Equal("object", mismatch.GetProperty("root_kind").GetString());
        Assert.Equal("type_mismatch", Envelope(bomMismatch.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(2, mismatch.GetProperty("bytes").GetInt32());
        Assert.Equal(JsonValueKind.Null, mismatch.GetProperty("line").ValueKind);

        CliResult bad = RunProcess([0xFF], "--json", "--expect-type", "object", "-");
        Assert.Equal(ExitCodes.InvalidInput, bad.Exit);
        Assert.Equal("invalid_encoding", Envelope(bad.StdOut).GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, Envelope(bad.StdOut).GetProperty("result").ValueKind);
    }

    [Fact]
    public void ExpectType_FileBomAndInvalidUtf8_Continues()
    {
        using var tmp = new TempDir();
        string bom = Path.Combine(tmp.Root, "bom.json");
        File.WriteAllBytes(bom, [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("{\"a\":1}")]);
        CliResult match = Run("--json", "--expect-type", "object", bom);
        Assert.Equal(ExitCodes.Ok, match.Exit);
        Assert.Equal(7, Envelope(match.StdOut).GetProperty("result").GetProperty("bytes").GetInt32());

        string bad = Path.Combine(tmp.Root, "bad.bin");
        File.WriteAllBytes(bad, [0xFF]);
        string ok = tmp.Write("ok.json", "false");
        CliResult rows = Run("--json", "--expect-type", "boolean", bad, ok);
        Assert.Equal(ExitCodes.InvalidInput, rows.Exit);
        JsonElement[] jsonl = Jsonl(rows.StdOut);
        Assert.Equal("invalid_encoding", jsonl[0].GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, jsonl[0].GetProperty("result").ValueKind);
        Assert.True(jsonl[1].GetProperty("ok").GetBoolean());
        Assert.Equal("boolean", jsonl[1].GetProperty("result").GetProperty("root_kind").GetString());
        Assert.Equal("boolean", jsonl[1].GetProperty("result").GetProperty("expected_type").GetString());
    }
}
