using System.Text;
using System.Text.Json;

namespace Jsoncheck.Tests;

public partial class CliTests
{
    [Fact]
    public void DuplicateKeys_EscapesEveryHit_WhileKeepingDecodedNamesAndBytePositions()
    {
        const string raw = "中文\e[31m\n\r\t\u202e";
        const string shown = @"中文\x1b[31m\n\r\t\u202e";
        const string literal = @"中文\\x1b[31m\\n\\r\\t\\u202e";
        const string input = """
            {"a/b~":{"中文\u001b[31m\n\r\t\u202e":1,"中文\u001b[31m\n\r\t\u202e":2,"中文\\x1b[31m\\n\\r\\t\\u202e":3,"中文\\x1b[31m\\n\\r\\t\\u202e":4}}
            """;
        var human = RunWithStdin(input, "--duplicate-keys", "--no-color", "-");
        Assert.Equal(1, human.Exit);
        Assert.Empty(human.StdErr);
        Assert.Contains($"message    duplicate object key '{shown}'\n", human.StdOut);
        foreach (string name in new[] { shown, literal })
            Assert.Contains($"pointer    /a~1b~0/{name}\nkey        {name}\n", human.StdOut);
        Assert.DoesNotContain('\e', human.StdOut);
        Assert.DoesNotContain('\u202e', human.StdOut);

        var json = RunWithStdin(input, "--duplicate-keys", "--json", "-");
        Assert.Equal(1, json.Exit);
        var result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal($"duplicate object key '{raw}'", result.GetProperty("message").GetString());
        var hits = result.GetProperty("duplicates");
        Assert.Equal(2, hits.GetArrayLength());
        Assert.Equal(raw, hits[0].GetProperty("key").GetString());
        Assert.Equal("/a~1b~0/" + raw, hits[0].GetProperty("pointer").GetString());
        Assert.Equal(shown, hits[1].GetProperty("key").GetString());
        Assert.Equal(1, hits[0].GetProperty("line").GetInt32());
        int second = input.IndexOf(',') + 1;
        Assert.Equal(1 + Encoding.UTF8.GetByteCount(input.AsSpan(0, second)), hits[0].GetProperty("column").GetInt32());
        Assert.Equal(2, hits[0].GetProperty("occurrence").GetInt32());

        var row = RunWithStdin(input, "--input-format", "jsonl", "--duplicate-keys", "-");
        Assert.EndsWith($"duplicate object key '{shown}'\n", row.StdOut);
        Assert.Equal("invalid\n", RunWithStdin(input, "-q", "--duplicate-keys").StdOut);
    }

    [Fact]
    public void PointerDiagnostics_PreserveJsonQuotesAndRawGetValues()
    {
        const string pointer = "/键\e\u202e\\n\n\"";
        var missing = RunWithStdin("{}", "--get", pointer);
        Assert.Equal(1, missing.Exit);
        Assert.Contains("/键\\x1b\\u202e\\\\n\\n\"", missing.StdOut);

        var assertion = RunWithStdin("{}", "--assert", pointer);
        Assert.Equal(1, assertion.Exit);
        Assert.DoesNotContain('\u202e', assertion.StdOut);
        Assert.DoesNotContain('\e', assertion.StdOut);
        string quoted = assertion.StdOut.Split("pointer=")[1].Split(" expected=")[0];
        Assert.Equal(pointer, JsonDocument.Parse(quoted).RootElement.GetString());
        var quality = RunWithStdin("{}", "--input-format", "jsonl", "--quality", "--assert", pointer);
        Assert.Contains(quoted, quality.StdOut);
        var get = RunWithStdin("""{"x":"键\u001b\u202e\\n\n\""}""", "--get", "/x");
        Assert.Equal(pointer[1..], JsonDocument.Parse(get.StdOut).RootElement.GetString());
    }

    [Fact]
    public void VerboseExcerpt_EscapesControlsAndOffsetsCaretWithoutChangingColumn()
    {
        var syntax = RunWithStdin("{\t\"a\":\e\u202e}", "-v", "--no-color");
        Assert.Equal(1, syntax.Exit);
        Assert.Contains("column     7\n", syntax.StdOut);
        Assert.Contains("  {\\t\"a\":\\x1b\\u202e}\n         ^\n", syntax.StdErr);
        Assert.DoesNotContain('\e', syntax.StdOut + syntax.StdErr);
        Assert.DoesNotContain('\u202e', syntax.StdOut + syntax.StdErr);
    }
}
