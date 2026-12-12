using System.Text;
using System.Text.Json;

namespace Jsoncheck.Tests;

public class IncrementalTests
{
    [Fact]
    public void StreamingAndDom_HaveEquivalentMetadataAndFailures()
    {
        string[] documents = ["", "{}", "[]", "true", "false", "null", "1.234e+89", "   ", "[1,2,]",
            "{\"x\":1,\r\n\"中\": ]", "\uFEFF", "\uFEFF [ {}, [true], 0, false, [], null ]\r\n",
            """{"中文😀":1234,"key":["xxx",null],"\u006bey":0}""", "{\"v\": \"x\\u1234\"}",
            "false true", "\"unfinished", "[1", new string('[', 64) + "0" + new string(']', 64),
            new string('[', 65) + new string(']', 65), "[\"" + new string('文', 70000) + "\"]"];
        foreach (string document in documents)
        foreach (string? expected in new string?[] { null, "number" })
        {
            byte[] bytes = Encoding.UTF8.GetBytes(document);
            CheckResult dom = JsonChecker.Check(bytes, "input", expectedType: expected);
            foreach (int block in new[] { 3, 4, 7, 13, 64, 65536 })
                Assert.Equal(dom, CommandRuntime.ValidateStream(new MemoryStream(bytes), "input", expected, block));
        }
    }

    [Fact]
    public void Streaming_InvalidEncodingEvenAfterSyntaxError()
    {
        foreach (byte[] bytes in new byte[][] { [0x22, 0x31, 0xE2, 0x82], [.. "not json "u8, 0xff] })
            Assert.Equal("invalid_encoding", Assert.Throws<JsoncheckException>(
                () => CommandRuntime.ValidateStream(new MemoryStream(bytes), "-", null, 3)).Code);
    }

    [Fact]
    public void BatchedAssertions_MatchIndependentEvaluationAcrossRecords()
    {
        string[] values = ["array:/a/b", "/a/b/2", "/a/b/0", "/a/b/01", "/a/b/99", "null:/a/b/0",
            "object:", "/a/b/2", "/a/b/2/c", "/a/b/2/missing", "/a/b/2/c", "/a/~0~1", "/x"];
        var requests = values.Select(PointerAssertion.Parse).ToArray();
        var plan = new AssertionPlan(requests);
        foreach (string text in new[] { """{"a":{"b":[null,true,{"c":4}],"~/":5}}""",
            """{"a":{"b":[1,2,{"c":3,"\u0063":4}]}}""", """{"a":{"b":1,"\u0062":2},"x":1}""",
            """{"a":1,"a":2}""", "{}", "[]", "false" })
        {
            using var doc = JsonDocument.Parse(text);
            var expected = requests.Select(req =>
            {
                var status = JsonPointer.Evaluate(doc.RootElement, req.Tokens, out var node, out _);
                return req.Result(status, node);
            }).ToArray();
            Assert.Equal(expected, plan.Evaluate(doc.RootElement));
        }
    }
}
