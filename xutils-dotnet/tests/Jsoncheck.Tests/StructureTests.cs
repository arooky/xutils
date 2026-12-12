using System.Text;
using System.Text.Json;

namespace Jsoncheck.Tests;

public partial class CliTests
{
    [Fact]
    public void Diff_HelpExamples_CompareByIndexAndDecodedKeysWithoutValues()
    {
        using var tmp = new TempDir();
        string before = """{"z":0,"api":{"a/b~":[null,{"id":7788},[]],"old":{"child":2}}}""";
        string after = """{"api":{"new":null,"a/b~":[null,{"id":"secret"},[],true]},"z":1}""";
        tmp.Write("before.json", before);
        tmp.Write("after.json", after);
        string[] args = ["diff", "before.json", "after.json", "--structure"];
        var human = RunInCwd(tmp.Root, args);
        Assert.Equal(1, human.Exit);
        Assert.Empty(human.StdErr);
        Assert.Equal("结构不同，共 4 处变化\n类型变化 \"/api/a~1b~0/1/id\"  number -> string\n" +
            "新增 \"/api/a~1b~0/3\"  - -> boolean\n新增 \"/api/new\"  - -> null\n缺失 \"/api/old\"  object -> -\n", human.StdOut);
        Assert.Equal("different\n", RunInCwd(tmp.Root, [.. args, "-q"]).StdOut);

        var report = RunInCwd(tmp.Root, [.. args, "--pointer", "/api", "--json"]);
        Assert.Equal(1, report.Exit);
        Assert.Empty(report.StdErr);
        Assert.DoesNotContain("secret", report.StdOut);
        Assert.DoesNotContain("7788", report.StdOut);
        var env = Envelope(report.StdOut);
        Assert.Equal("diff", env.GetProperty("command").GetString());
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("structure_mismatch", env.GetProperty("error").GetProperty("code").GetString());
        var result = env.GetProperty("result");
        Assert.False(result.GetProperty("equal").GetBoolean());
        Assert.Equal("/api", result.GetProperty("pointer").GetString());
        var changes = result.GetProperty("changes");
        Assert.Equal(4, changes.GetArrayLength());
        Assert.Equal("/api/a~1b~0/1/id", changes[0].GetProperty("pointer").GetString());
        Assert.Equal("type_changed", changes[0].GetProperty("kind").GetString());
        Assert.Equal("added", changes[2].GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, changes[2].GetProperty("before_type").ValueKind);
        Assert.Equal("null", changes[2].GetProperty("after_type").GetString());
        Assert.Equal("missing", changes[3].GetProperty("kind").GetString());
        Assert.Equal(before, File.ReadAllText(Path.Combine(tmp.Root, "before.json")));
        Assert.Equal(after, File.ReadAllText(Path.Combine(tmp.Root, "after.json")));
        Assert.Contains("缺失 \"/api/a~1b~0/3\"", RunInCwd(tmp.Root, "diff", "after.json", "before.json",
            "--structure", "--pointer", "/api/a~1b~0/3").StdOut);
    }

    [Fact]
    public void Diff_Equal_AndDiffFileIsCompatible()
    {
        using var tmp = new TempDir();
        tmp.Write("diff", "{}");
        tmp.Write("old", """{"x":true,"y":[1,"old"]}""");
        tmp.Write("new", """{"y":[8.1,"new"],"\u0078":false}""");
        tmp.Write("--file", "{}");
        Assert.Equal("valid\n", RunInCwd(tmp.Root, "diff", "-q").StdOut);
        Assert.Equal(3, Jsonl(RunInCwd(tmp.Root, "diff", "old", "new", "--json").StdOut).Length);
        Assert.Equal("equal\n", RunInCwd(tmp.Root, "diff", "--structure", "-q", "--", "--file", "diff").StdOut);
        var result = RunInCwd(tmp.Root, "--json", "diff", "old", "new", "--structure", "--pointer", "", "-q");
        Assert.Equal(0, result.Exit);
        var env = Envelope(result.StdOut);
        Assert.True(env.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("error").ValueKind);
        Assert.True(env.GetProperty("result").GetProperty("equal").GetBoolean());
        Assert.Equal(0, env.GetProperty("result").GetProperty("changes").GetArrayLength());
    }

    [Theory]
    [InlineData("--structure", "a", "b")]
    [InlineData("diff", "a", "--structure")]
    [InlineData("diff", "a", "-", "--structure")]
    [InlineData("diff", "a", "b", "--structure", "--input-format", "jsonl")]
    [InlineData("diff", "a", "b", "--structure", "--assert", "/p")]
    [InlineData("diff", "a", "b", "--structure", "--pretty=false")]
    [InlineData("diff", "a", "b", "--structure", "--structure")]
    [InlineData("diff", "a", "b", "--structure=false")]
    [InlineData("diff", "a", "b", "--pointer", "/x")]
    [InlineData("diff", "a", "b", "--structure", "--pointer", "/x", "--pointer", "/y")]
    [InlineData("diff", "a", "b", "--structure", "--pointer")]
    public void Diff_Usage_BeforeIO(params string[] args)
    {
        var r = Run(["--json", .. args]);
        Assert.Equal(2, r.Exit);
        Assert.Equal("usage", Envelope(r.StdOut).GetProperty("error").GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("{}", "/~", "invalid_pointer")]
    [InlineData("{}", "/not-found", "pointer_not_found")]
    [InlineData("""{"a":1,"\u0061":2}""", "/a/b", "ambiguous_pointer")]
    [InlineData("""{"a":1,"\u0061":2}""", "", "duplicate_keys")]
    [InlineData("""{"a":[{"x":1,"x":2}]}""", "", "duplicate_keys")]
    [InlineData("""{"a":"secret",oops}""", "", "invalid_json")]
    public void Diff_InputErrors_NoValueExcerpt(string left, string pointer, string code)
    {
        using var tmp = new TempDir();
        tmp.Write("a", left);
        tmp.Write("b", "{}");
        var r = RunInCwd(tmp.Root, "diff", "a", "b", "--structure", "--pointer", pointer, "-v", "--json");
        Assert.Equal(3, r.Exit);
        Assert.Empty(r.StdErr);
        Assert.DoesNotContain("secret", r.StdOut);
        var env = Envelope(r.StdOut);
        Assert.Equal(code, env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void Diff_Bom_InvalidBytes_MissingFile_AndScopedDuplicates()
    {
        using var tmp = new TempDir();
        tmp.Write("a", """{"x":1,"x":2,"safe":true}""");
        string file = tmp.Write("b", "{}");
        File.WriteAllText(file, """{"safe":false}""", new UTF8Encoding(true));
        string[] args = ["diff", "a", "b", "--structure", "--pointer", "/safe"];
        Assert.Equal(0, RunInCwd(tmp.Root, args).Exit);
        File.WriteAllBytes(file, [0xff]);
        Assert.Equal(3, RunInCwd(tmp.Root, args).Exit);
        Assert.Equal(4, RunInCwd(tmp.Root, "diff", "a", "no-such-file", "--structure").Exit);
    }

    [Fact]
    public void Diff_LargeObject_StableOrdinalAndRootChange()
    {
        var keys = Enumerable.Range(0, 10000).Select(i => $"k{i}").ToArray();
        using var before = JsonDocument.Parse("{" + string.Join(",", keys.Select(x => $"\"{x}\":1")) + "}");
        using var after = JsonDocument.Parse("{}");
        var result = StructureDiff.Compare(before.RootElement, after.RootElement, "", []);
        Assert.Equal(keys.Order(StringComparer.Ordinal).Select(k => "/" + k), result.Changes.Select(c => c.Pointer));
        using var scalar = JsonDocument.Parse("false");
        Assert.Equal(new StructureChange("", "type_changed", "object", "boolean"),
            Assert.Single(StructureDiff.Compare(before.RootElement, scalar.RootElement, "", []).Changes));
    }
}
