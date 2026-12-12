using System.Text.Json;

namespace Jsoncheck.Tests;

public partial class CliTests
{
    [Fact]
    public void Assertion_HelpExample_ListsBothConditionsWithoutValues()
    {
        using var tmp = new TempDir();
        tmp.Write("config.json", """{"name":"小明"}""");
        var r = RunInCwd(tmp.Root, "--assert", "/name", "--assert", "string:/name", "config.json");
        Assert.Equal(0, r.Exit);
        Assert.Empty(r.StdErr);
        Assert.DoesNotContain("小明", r.StdOut);
        Assert.EndsWith("assert[1] pointer=\"/name\" expected=exists actual=string status=passed\n" +
                       "assert[2] pointer=\"/name\" expected=string actual=string status=passed\n", r.StdOut);
    }

    [Fact]
    public void Assertion_AllResultsInOrder_DistinguishMissingAmbiguousAndNull()
    {
        const string doc = """{"x":null,"a":1,"\u0061":2}""";
        string[] args = ["--assert", "/missing", "--assert", "string:/x", "--assert", "null:/x",
                         "--assert", "/a", "--assert", "/x", "--assert", "/x"];
        var r = RunWithStdin(doc, ["--json", "-q", .. args]);
        Assert.Equal(1, r.Exit);
        Assert.Empty(r.StdErr);
        var env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("assertion_failed", env.GetProperty("error").GetProperty("code").GetString());
        var result = env.GetProperty("result");
        Assert.False(result.GetProperty("valid").GetBoolean());
        Assert.Equal("object", result.GetProperty("root_kind").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("line").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("column").ValueKind);
        var items = result.GetProperty("assertions");
        Assert.Equal(6, items.GetArrayLength());
        Check(items[0], "/missing", null, null, "not_found");
        Check(items[1], "/x", "string", "null", "type_mismatch");
        Check(items[2], "/x", "null", "null", null);
        Check(items[3], "/a", null, null, "ambiguous_pointer");
        Check(items[4], "/x", null, "null", null);
        Assert.Equal(items[4].GetRawText(), items[5].GetRawText());
        var human = RunWithStdin(doc, args);
        Assert.Equal(1, human.Exit);
        Assert.Contains("actual=- status=not_found", human.StdOut);
        Assert.Contains("actual=null status=type_mismatch", human.StdOut);
        Assert.Contains("status=ambiguous_pointer", human.StdOut);
        Assert.Contains("assert[6] pointer=\"/x\" expected=exists actual=null status=passed", human.StdOut);
        Assert.Equal("invalid\n", RunWithStdin(doc, ["-q", .. args]).StdOut);

        static void Check(JsonElement item, string pointer, string? expected, string? actual, string? error)
        {
            Assert.Equal(pointer, item.GetProperty("pointer").GetString());
            Assert.Equal(expected, item.GetProperty("expected_type").GetString());
            Assert.Equal(actual, item.GetProperty("actual_type").GetString());
            Assert.Equal(error is null, item.GetProperty("passed").GetBoolean());
            Assert.Equal(error, item.GetProperty("error_code").GetString());
        }
    }

    [Fact]
    public void Assertion_RootEscapesEmptyKeyAndAllTypes()
    {
        const string doc = """{"a/b":{"~":[null,true,3,"值"]},"":{},"a:b=c":0}""";
        var r = RunWithStdin(doc, "--json", "--assert", "", "--assert", "object:", "--assert", "object:/",
            "--assert", "array:/a~1b/~0", "--assert", "null:/a~1b/~0/0", "--assert", "boolean:/a~1b/~0/1",
            "--assert", "number:/a~1b/~0/2", "--assert", "string:/a~1b/~0/3", "--assert=/a:b=c",
            "--assert", "number:/a:b=c", "-");
        Assert.Equal(0, r.Exit);
        var env = Envelope(r.StdOut);
        Assert.True(env.GetProperty("ok").GetBoolean());
        var items = env.GetProperty("result").GetProperty("assertions");
        Assert.Equal(10, items.GetArrayLength());
        Assert.All(items.EnumerateArray(), item => Assert.True(item.GetProperty("passed").GetBoolean()));
        Assert.Equal("", items[0].GetProperty("pointer").GetString());
        Assert.Equal("/a~1b/~0/0", items[4].GetProperty("pointer").GetString());
        Assert.Equal("/a:b=c", items[8].GetProperty("pointer").GetString());
    }

    [Theory]
    [InlineData("/~2")]
    [InlineData("number:x")]
    [InlineData("invalid")]
    public void Assertion_InvalidPointerBeforeReading(string value)
    {
        var r = Run("--json", "--assert", "/ok", "--assert", value, "missing.json");
        Assert.Equal(3, r.Exit);
        var env = Envelope(r.StdOut);
        Assert.Equal("invalid_pointer", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Theory]
    [InlineData("--assert")]
    [InlineData("--assert", "String:/x")]
    [InlineData("--assert", ":/x")]
    [InlineData("--assert", "/x", "--assert")]
    [InlineData("--assert", "--assert", "/x")]
    [InlineData("--assert", "--pretty")]
    [InlineData("--assert", "-q")]
    [InlineData("--assert", "/x", "--pretty")]
    [InlineData("--assert", "/x", "--get", "/x")]
    [InlineData("--assert", "/x", "--sort-keys")]
    public void Assertion_Misuse(params string[] args)
    {
        var r = RunWithStdin("{}", ["--json", .. args]);
        Assert.Equal(2, r.Exit);
        var env = Envelope(r.StdOut);
        Assert.Equal("usage", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Theory]
    [InlineData("{", "invalid_json")]
    [InlineData("""{"x":1,"x":2}""", "duplicate_keys")]
    [InlineData("{}", "type_mismatch")]
    public void Assertion_PrerequisiteFailuresOmitItems(string json, string code)
    {
        var r = RunWithStdin(json, "--json", "--assert", "/x", "--duplicate-keys", "--expect-type", "array");
        Assert.Equal(1, r.Exit);
        var env = Envelope(r.StdOut);
        Assert.Equal(code, env.GetProperty("error").GetProperty("code").GetString());
        Assert.False(env.GetProperty("result").TryGetProperty("assertions", out _));
    }

    [Fact]
    public void Assertion_JsonlContinuesAndEscapesNewlines()
    {
        const string input = "{}\r\n{\"a\\nb\":true}\n";
        string[] args = ["--input-format", "jsonl", "--assert", "/a\nb", "--assert", "object:", "-"];
        var r = RunWithStdin(input, args);
        Assert.Equal(1, r.Exit);
        Assert.Equal(2, r.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("pointer=\"/a\\nb\" expected=exists actual=- status=not_found", r.StdOut);
        Assert.Contains("record_line=2  assert[1] pointer=\"/a\\nb\" expected=exists actual=boolean status=passed", r.StdOut);
        var rows = Jsonl(RunWithStdin(input, ["--json", .. args]).StdOut);
        Assert.Equal(2, rows.Length);
        Assert.False(rows[0].GetProperty("ok").GetBoolean());
        Assert.True(rows[1].GetProperty("ok").GetBoolean());
        Assert.Equal(2, rows[1].GetProperty("result").GetProperty("record_line").GetInt32());
        Assert.Equal("/a\nb", rows[0].GetProperty("result").GetProperty("assertions")[0].GetProperty("pointer").GetString());
    }

    [Fact]
    public void Assertion_FilesContinueAndUseMaximumExit()
    {
        using var tmp = new TempDir();
        tmp.Write("one", "[]");
        tmp.Write("two", "[1]");
        string[] args = ["--assert", "number:/0", "--assert", "array:", "one", "missing", "two"];
        var r = RunInCwd(tmp.Root, ["--json", .. args]);
        Assert.Equal(4, r.Exit);
        var rows = Jsonl(r.StdOut);
        Assert.Equal(3, rows.Length);
        Assert.Equal("assertion_failed", rows[0].GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, rows[1].GetProperty("result").ValueKind);
        Assert.True(rows[2].GetProperty("ok").GetBoolean());
        var human = RunInCwd(tmp.Root, args);
        Assert.Equal(3, human.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("actual=- status=not_found", human.StdOut);
        Assert.Contains("actual=number status=passed", human.StdOut);
    }
}
