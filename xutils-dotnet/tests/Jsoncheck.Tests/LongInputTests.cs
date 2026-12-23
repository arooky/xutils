using System.Text;
using System.Text.Json;

namespace Jsoncheck.Tests;

public class LongInputTests
{
    private const int Block = JsonValidation.Block;

    private static void Equivalent(string input, string? expectedType = null)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(input);
        CheckResult expected = JsonChecker.Check(bytes, "长值", expectedType: expectedType);
        foreach (int read in new[] { 4093, Block })
        {
            var result = CommandRuntime.ValidateStream(new MemoryStream(bytes), "长值", expectedType, read);
            Assert.Equal(expected, result);
        }
    }

    [Fact]
    public void Numbers_KeepGrammarAndPositionsAcrossWindows()
    {
        string digits = new('7', Block * 2 + 31);
        foreach (string value in new[] { digits, "-" + digits, "0." + digits, "1e-" + digits,
            "-" + digits + "." + digits + "E+" + digits, digits + ".", digits + "e", digits + "E-",
            digits + ".1.0", digits + "e4E5", "0" + digits, "-0" + digits, digits + "?", digits + "-" })
        {
            Equivalent(value);
            Equivalent("[0, \n" + value + ",true]", "array");
        }
        Equivalent("\uFEFF{\r\n\"a\":" + digits + ",\"b\":[3.14,null,?]}");
        Equivalent("[" + digits + ",\n{}]\nfalse");
    }

    [Fact]
    public void QuotedValues_KeepEscapesScalarsAndOriginalOffsets()
    {
        foreach (string tail in new[] { @"\uD834\uDD1E", @"\\uD800", @"\uDBFF\udfff", @"\uD834",
            @"\uD834\u0041", @"\uDC00", @"\uDDD", @"\u002G", @"\X", "\\\"", "文😀", "\t", "\n" })
        for (int shift = 0; shift <= Math.Min(12, tail.Length); shift++)
        {
            string body = new string('a', Block - 1 - shift) + tail + new string('b', Block + 9);
            Equivalent("\"" + body + "\"");
            Equivalent("[1,\r\n \"" + body + "\",{}]", "object");
        }
        string large = new('a', Block * 2 + 9);
        foreach (string ending in new[] { "", "\\", "\\u", "\\u12", "\\uD800", "\\uD800\\uDFFF", "\" true", "\"\n]" })
            Equivalent("\uFEFF\"😀" + large + ending);
        Equivalent("[" + new string(' ', Block * 2) + "\"x\", \"" + large + "\\uD800\"]");
        Equivalent("[1," + new string('\n', Block * 2) + "false,?]");
        Equivalent("[1," + new string(' ', Block * 2) + "\"x\",?]");
        Equivalent("[" + string.Concat(Enumerable.Repeat("\"" + large + "\",", 3)) + "false]");
    }

    [Fact]
    public void LongPropertyNames_StillCountDistinctDecodedRootKeys()
    {
        string key = new('x', Block + 33);
        string value = new('a', Block + 20);
        Equivalent($$"""{"{{key}}a":0,"{{key}}\u0061":{"{{key}}":"{{value}}"},"{{key}}b":1}""");
        Equivalent($$"""{"a":{"{{key}}":"{{value}}"},"b":"{{value}}","a":"{{value}}"}""");
        Equivalent($$"""{"k"{{new string(' ', 2 * Block)}}:true,"x":0}""");
        Equivalent($$"""{"k":"{{value}}","{{key}}\uD800":1}""");
        Equivalent($$"""{"k":"{{value}}","{{key}}":[1,]}""");
    }

    [Fact]
    public void WhitespaceAfterKey_ReportsOriginalColonPositionAndName()
    {
        foreach (string spaces in new[] { new string(' ', Block * 2), new string('\n', Block * 2),
            new string(' ', Block) + "\n" + new string(' ', Block), new string('\n', Block) + "  " })
        {
            foreach (string end in new[] { ":1}", "", "!", ":false,?}" })
            {
                Equivalent("{\"a\":0,\n\"\\u0061\"" + spaces + end);
                Equivalent("[{\"中\":1,\"x\"" + spaces + end + "]");
            }
            Equivalent("{\"\\ud800\"" + spaces + ":true}");
            Equivalent("[\"abc\\\"" + spaces + "\"]");
        }
    }

    [Fact]
    public void Jsonl_SplitCrLfBomInvalidUtf8AndFinalRecord_AgreeWithWholeRecords()
    {
        byte[][] items = [[], [.. Encoding.UTF8.GetPreamble(), .. "{}"u8], [.. "!"u8, 0xf0, 0x90],
            Encoding.UTF8.GetBytes("\"" + new string('中', Block) + "\\uD83D\\uDE02\""),
            [.. "true\r"u8], [.. Encoding.UTF8.GetPreamble(), 0xff], [.. "1\r"u8]];
        using var input = new MemoryStream();
        for (int i = 0; i < items.Length; i++)
        {
            input.Write(items[i]);
            if (i + 1 != items.Length) input.Write("\r\n"u8);
        }
        var expected = items.Select((data, index) =>
        {
            try
            {
                return JsonChecker.Check(data, "-", allowLeadingBom: false) with { RecordLine = index + 1 };
            }
            catch (JsoncheckException error) when (error.Code == "invalid_encoding")
            {
                return CheckResult.InvalidEncoding("-", data.Length, index + 1);
            }
        }).ToArray();
        foreach (int size in new[] { 1, 2, 7, 8192, Block })
        {
            input.Position = 0;
            Assert.Equal(expected, JsonlFramer.Validate(input, "-", null, false, size).Select(row => row.Result));
        }
    }

    [Fact]
    public void Window_AllocationsDoNotFollowPayloadLength()
    {
        int length = 4 * 1024 * 1024;
        var input = new byte[length];
        foreach (bool quoted in new[] { false, true })
        foreach (bool jsonl in new[] { false, true })
        {
            input.AsSpan().Fill((byte)'5');
            if (quoted) input[0] = input[^1] = (byte)'"';
            using var stream = new MemoryStream(input);
            long start = GC.GetAllocatedBytesForCurrentThread();
            var result = jsonl ? JsonlFramer.Validate(stream, "-", null, true).Single().Result
                : CommandRuntime.ValidateStream(stream, "-", null, excerpt: new());
            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.True(result.Valid);
            Assert.Equal(length, result.Bytes);
            Assert.Equal(quoted ? "string" : "number", result.RootKind);
            // 包含读块、解析窗口、读者和摘录，留出数个窗口供宿主差异。不能分配一份输入。
            Assert.InRange(allocated, 1, 8 * Block);
        }
    }

    [Fact]
    public void ModelLimit_CountsEntireLineAndResumesAtTheNext()
    {
        var input = new MemoryStream("12345\r\n1234567\r\n1"u8.ToArray());
        var rows = JsonlFramer.Read(input, 2, maxBytes: 5).ToArray();
        Assert.Equal("12345"u8.ToArray(), rows[0].Content);
        Assert.Null(rows[0].Oversized);
        Assert.Equal(7, rows[1].Oversized);
        Assert.Empty(rows[1].Content);
        Assert.Equal("1"u8.ToArray(), rows[2].Content);
        Assert.Equal(3, rows[2].RecordLine);
        var ctx = new RunContext(true, false, 0, false, false, false, true, null, null, false, "jsonl");
        var result = CommandRuntime.CheckRecord(ctx, "-", rows[1]);
        Assert.Equal("input_too_large", result.ErrorCode);
        Assert.Equal(2, result.RecordLine);
        Assert.Equal(7, result.Bytes);
        Assert.Null(result.Line);
        var quality = new QualityReport([PointerAssertion.Parse("")], 1);
        quality.Count(1, result);
        Assert.Equal(3, quality.ExitCode);
        Assert.Equal(1, quality.OversizedRecords);
        Assert.Equal(0, quality.InvalidJson);
        Assert.Equal("input_too_large", quality.ErrorCode);
        Assert.Equal("input_too_large", Assert.Throws<JsoncheckException>(() =>
            CommandRuntime.ReadDocument(new MemoryStream("123456"u8.ToArray()), "-", 5)).Code);
        Assert.Equal(5, CommandRuntime.ReadDocument(new MemoryStream("12345"u8.ToArray()), "-", 5).Length);
    }

    [Fact]
    public void WhitespaceAfterShortKey_DoesNotGrowWindow()
    {
        byte[] bytes = new byte[Block * 64];
        bytes.AsSpan().Fill((byte)' ');
        "{\"k\""u8.CopyTo(bytes);
        ":true}"u8.CopyTo(bytes.AsSpan(^6));
        using var stream = new MemoryStream(bytes);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var result = CommandRuntime.ValidateStream(stream, "-", null);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(result.Valid);
        Assert.Equal(1, result.PropertyCount);
        Assert.Equal(bytes.Length, result.Bytes);
        Assert.InRange(allocated, 1, 8 * Block);
    }
}

public partial class CliTests
{
    [Fact]
    public void LongRoot_AssertionsAndQualityUseTheSameTypeAndKeepFailurePriority()
    {
        string text = "\"" + new string('a', JsonValidation.Block * 2) + "\"";
        var result = RunWithStdin(text, "--json", "--assert", "string:", "--assert", "number:", "--assert", "string:");
        Assert.Equal(1, result.Exit);
        var items = Envelope(result.StdOut).GetProperty("result").GetProperty("assertions");
        Assert.Equal([true, false, true], items.EnumerateArray().Select(item => item.GetProperty("passed").GetBoolean()));
        var quality = RunWithStdin(text + "\r\ntrue\n!\n" + text,
            [.. Quality, "--json", "--assert", "string:", "--expect-type", "string"]);
        Assert.Equal(1, quality.Exit);
        var report = Envelope(quality.StdOut).GetProperty("result");
        Assert.Equal(4, report.GetProperty("records").GetInt32());
        Assert.Equal(2, report.GetProperty("valid").GetInt32());
        Assert.Equal(1, report.GetProperty("invalid_json").GetInt32());
        Assert.Equal(1, report.GetProperty("root_type_mismatches").GetInt32());
        Assert.Equal(2, report.GetProperty("pointers")[0].GetProperty("passed").GetInt32());
        Assert.False(report.TryGetProperty("oversized_records", out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidUtf8_StopsBeforeNextRead_AndSyntaxStillCountsAllBytes(bool model)
    {
        using var stream = new PrefixThenFailStream([.. "!"u8, 0xff, 0x20], 2);
        var error = Assert.Throws<JsoncheckException>(() =>
        {
            if (model) CommandRuntime.ReadDocument(stream, "-");
            else CommandRuntime.ValidateStream(stream, "-", null);
        });
        Assert.Equal("invalid_encoding", error.Code);
        Assert.Equal(2, stream.Position);
        byte[] bytes = new byte[JsonValidation.Block * 3];
        bytes[0] = (byte)'!';
        Assert.Equal(bytes.Length, CommandRuntime.ValidateStream(new MemoryStream(bytes), "-", null).Bytes);
        bytes[^1] = 0xff;
        Assert.Equal("invalid_encoding", Assert.Throws<JsoncheckException>(() =>
            CommandRuntime.ValidateStream(new MemoryStream(bytes), "-", null)).Code);
    }

    [Theory]
    [InlineData("--json")]
    [InlineData("--json", "--get", "/k")]
    public void Pipe_InvalidUtf8_DoesNotWaitForMoreInput(params string[] args)
    {
        using var proc = StartJsonlProcess(args);
        try
        {
            proc.StandardInput.BaseStream.Write([0x21, 0xff]);
            proc.StandardInput.BaseStream.Flush();
            Assert.True(proc.WaitForExit(8000), "非法 UTF-8 后仍在等待管道关闭");
            Assert.Equal(3, proc.ExitCode);
            Assert.Equal("invalid_encoding", Envelope(proc.StandardOutput.ReadToEnd()).GetProperty("error").GetProperty("code").GetString());
            Assert.Empty(proc.StandardError.ReadToEnd());
        }
        finally
        {
            if (!proc.HasExited) proc.Kill(entireProcessTree: true);
        }
    }

    [Fact]
    public void Verbose_LongLine_PreservesBytePositionAndBoundedUnicodeContext()
    {
        string prefix = new string(' ', 2 * JsonValidation.Block) + "  [\"中文😀\",";
        string text = prefix + "!" + new string(' ', JsonValidation.Block);
        foreach (string[] args in new string[][] { [], ["--get", "/x"], ["--input-format", "jsonl"] })
        {
            var run = RunWithStdin(text, ["--json", "-v", .. args]);
            Assert.Equal(1, run.Exit);
            var result = Envelope(run.StdOut).GetProperty("result");
            Assert.Equal(Encoding.UTF8.GetByteCount(prefix) + 1, result.GetProperty("column").GetInt64());
            Assert.Equal(Encoding.UTF8.GetByteCount(text), result.GetProperty("bytes").GetInt64());
            Assert.Contains("中文😀\",!", run.StdErr);
            Assert.Contains("^", run.StdErr);
            Assert.DoesNotContain('\ufffd', run.StdErr);
            Assert.True(run.StdErr.Length < 1024);
        }
    }

    [Fact]
    public void Verbose_CaretAfterCompactedString_UsesOriginalBytes()
    {
        string prefix = "\"" + new string('x', JsonValidation.Block - 1);
        var result = RunWithStdin(prefix + "\"]", "-v", "--json");
        Assert.Equal(1, result.Exit);
        Assert.Contains("xxxxxxxxxxxx\"]", result.StdErr);
        Assert.Contains("^", result.StdErr);
        Assert.True(result.StdErr.Length < 1024);
    }
}
