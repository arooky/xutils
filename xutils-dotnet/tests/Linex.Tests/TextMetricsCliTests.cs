using System.Text.Json;
using Linex;

namespace Linex.Tests;

/// <summary>--text-metrics 的命令级覆盖。行统计与量度来自同一次读取。</summary>
public partial class CliTests
{
    /// <summary>示例即契约：linex --text-metrics samples/fixtures/tree/src/main.cpp</summary>
    [Fact]
    public void Example_TextMetrics_MainCpp()
    {
        using var tmp = new TempDir();
        string relative = Path.Combine("samples", "fixtures", "tree", "src", "main.cpp");
        tmp.Write(relative.Replace('\\', '/'), "int main() { return 0; }\n");
        string arg = relative.Replace('\\', '/');

        CliResult human = RunInCwd(tmp.Root, "--text-metrics", "--no-color", arg);
        Assert.Equal(ExitCodes.Ok, human.Exit);
        Assert.Contains("lines      1\n", human.StdOut);
        Assert.Contains("empty      0\n", human.StdOut);
        Assert.Contains("nonempty   1\n", human.StdOut);
        Assert.Contains("longest    24\n", human.StdOut);
        Assert.Contains("bytes      25\n", human.StdOut);
        Assert.Contains("scalars    25\n", human.StdOut);
        Assert.Contains("words      6\n", human.StdOut);

        CliResult json = RunInCwd(tmp.Root, "--json", "--text-metrics", arg);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("lines").GetInt32());
        Assert.Equal(24, result.GetProperty("longest").GetInt32());
        AssertMetrics(result.GetProperty("metrics"), 25, 25, 6);
        AssertMetrics(result.GetProperty("items")[0].GetProperty("metrics"), 25, 25, 6);
        Assert.False(result.TryGetProperty("histogram", out _));
        Assert.False(result.TryGetProperty("longer_than", out _));
    }

    /// <summary>示例即契约：linex -q --text-metrics samples/fixtures/tree/src/main.cpp</summary>
    [Fact]
    public void Example_TextMetricsQuiet_MainCpp()
    {
        using var tmp = new TempDir();
        string relative = Path.Combine("samples", "fixtures", "tree", "src", "main.cpp");
        tmp.Write(relative.Replace('\\', '/'), "int main() { return 0; }\n");
        string arg = relative.Replace('\\', '/');
        CliResult quiet = RunInCwd(tmp.Root, "-q", "--text-metrics", arg);
        Assert.Equal(ExitCodes.Ok, quiet.Exit);
        Assert.Equal("1 0 1 24 25 25 6\n", quiet.StdOut);

        CliResult plain = RunInCwd(tmp.Root, "-q", arg);
        Assert.Equal("1 0 1 24\n", plain.StdOut);
    }

    [Fact]
    public void TextMetrics_Omitted_LeavesOldJsonShape()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteBytes("a.txt", "a\n"u8.ToArray());
        CliResult json = Run("--json", path);
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.False(result.TryGetProperty("metrics", out _));
        Assert.False(result.GetProperty("items")[0].TryGetProperty("metrics", out _));
        Assert.Equal(1, result.GetProperty("lines").GetInt32());
        Assert.Equal(1, result.GetProperty("longest").GetInt32());
    }

    [Fact]
    public void TextMetrics_EmptyBomAndNewlines()
    {
        using var tmp = new TempDir();
        string empty = tmp.WriteBytes("empty.txt", []);
        string bom = tmp.WriteBytes("bom.txt", [0xEF, 0xBB, 0xBF]);
        string lf = tmp.WriteBytes("lf.txt", "\n"u8.ToArray());
        string crlf = tmp.WriteBytes("crlf.txt", "\r\n"u8.ToArray());
        string bare = tmp.WriteBytes("bare.txt", "hello"u8.ToArray());

        Assert.Equal("0 0 0 0 0 0 0\n", Run("-q", "--text-metrics", empty).StdOut);
        Assert.Equal("0 0 0 0 3 0 0\n", Run("-q", "--text-metrics", bom).StdOut);
        Assert.Equal("1 1 0 0 1 1 0\n", Run("-q", "--text-metrics", lf).StdOut);
        Assert.Equal("1 1 0 0 2 2 0\n", Run("-q", "--text-metrics", crlf).StdOut);
        Assert.Equal("1 0 1 5 5 5 1\n", Run("-q", "--text-metrics", bare).StdOut);
        Assert.Equal("1 0 1 5\n", Run("-q", bare).StdOut);
    }

    [Fact]
    public void TextMetrics_MixedNewlines_KeepLineStats()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteBytes("mix.txt", "a\nb\r\nc\rd"u8.ToArray());
        CliResult quiet = Run("-q", "--text-metrics", path);
        Assert.Equal(ExitCodes.Ok, quiet.Exit);
        Assert.Equal("4 0 4 1 8 8 4\n", quiet.StdOut);
        Assert.Equal("4 0 4 1\n", Run("-q", path).StdOut);
    }

    [Fact]
    public void TextMetrics_ScriptsWordsAndScalars()
    {
        using var tmp = new TempDir();
        string ascii = tmp.WriteBytes("ascii.txt", "hello world"u8.ToArray());
        string emoji = tmp.WriteBytes("emoji.txt", [0xF0, 0x9F, 0x98, 0x80]);
        string combining = tmp.WriteBytes("comb.txt", [0x65, 0xCC, 0x81]);
        string zwj = tmp.WriteBytes("zwj.txt", [0xF0, 0x9F, 0x91, 0xA8, 0xE2, 0x80, 0x8D, 0xF0, 0x9F, 0x91, 0xA9]);
        string nbsp = tmp.WriteBytes("nbsp.txt", [0x61, 0xC2, 0xA0, 0x62]);
        string zwsp = tmp.WriteBytes("zwsp.txt", [0x61, 0xE2, 0x80, 0x8B, 0x62]);
        string cjk = tmp.WriteBytes("cjk.txt", [0xE4, 0xBD, 0xA0, 0xE5, 0xA5, 0xBD, 0xE4, 0xB8, 0x96, 0xE7, 0x95, 0x8C]);
        string cjkSplit = tmp.WriteBytes(
            "split.txt",
            [0xE4, 0xBD, 0xA0, 0xE5, 0xA5, 0xBD, 0x20, 0xE4, 0xB8, 0x96, 0xE7, 0x95, 0x8C]);

        Assert.Equal("1 0 1 11 11 11 2\n", Run("-q", "--text-metrics", ascii).StdOut);
        Assert.Equal("1 0 1 1 4 1 1\n", Run("-q", "--text-metrics", emoji).StdOut);
        Assert.Equal("1 0 1 2 3 2 1\n", Run("-q", "--text-metrics", combining).StdOut);
        Assert.Equal("1 0 1 3 11 3 1\n", Run("-q", "--text-metrics", zwj).StdOut);
        Assert.Equal("1 0 1 3 4 3 2\n", Run("-q", "--text-metrics", nbsp).StdOut);
        Assert.Equal("1 0 1 3 5 3 1\n", Run("-q", "--text-metrics", zwsp).StdOut);
        Assert.Equal("1 0 1 4 12 4 1\n", Run("-q", "--text-metrics", cjk).StdOut);
        Assert.Equal("1 0 1 5 13 5 2\n", Run("-q", "--text-metrics", cjkSplit).StdOut);
    }

    [Fact]
    public void TextMetrics_InvalidUtf8_Exit3WithoutMetrics()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteBytes("bad.txt", [0xFF]);
        CliResult human = Run("--text-metrics", path);
        Assert.Equal(ExitCodes.InvalidInput, human.Exit);
        Assert.Equal("", human.StdOut);
        Assert.Contains("invalid UTF-8", human.StdErr);

        CliResult json = Run("--json", "--text-metrics", path);
        JsonElement env = Envelope(json.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid_encoding", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
    }

    [Fact]
    public void TextMetrics_StdinRawBytes_IncludeBom()
    {
        byte[] payload = [0xEF, 0xBB, 0xBF, (byte)'a', (byte)'\n'];
        CliResult quiet = RunPipe(payload, "-q", "--text-metrics", "-");
        Assert.Equal(ExitCodes.Ok, quiet.Exit);
        Assert.Equal("1 0 1 1 5 2 1\n", quiet.StdOut);

        CliResult json = RunPipe(payload, "--json", "--text-metrics", "-");
        JsonElement result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal("-", result.GetProperty("items")[0].GetProperty("path").GetString());
        Assert.Equal(1, result.GetProperty("lines").GetInt32());
        Assert.Equal(1, result.GetProperty("longest").GetInt32());
        AssertMetrics(result.GetProperty("metrics"), 5, 2, 1);

        CliResult bad = RunPipe([0x80], "--text-metrics", "-");
        Assert.Equal(ExitCodes.InvalidInput, bad.Exit);
        Assert.Equal("", bad.StdOut);
    }

    [Fact]
    public void TextMetrics_MultiFile_SumsAndDedupes()
    {
        using var tmp = new TempDir();
        string a = tmp.WriteBytes("a.txt", "hi\n"u8.ToArray());
        string b = tmp.WriteBytes("b.txt", [0xE4, 0xBD, 0xA0, 0x20, 0xE5, 0xA5, 0xBD]);
        CliResult once = Run("--json", "--text-metrics", a, b);
        JsonElement result = Envelope(once.StdOut).GetProperty("result");
        Assert.Equal(2, result.GetProperty("files").GetInt32());
        Assert.Equal(2, result.GetProperty("lines").GetInt32());
        Assert.Equal(0, result.GetProperty("empty").GetInt32());
        Assert.Equal(2, result.GetProperty("nonempty").GetInt32());
        Assert.Equal(3, result.GetProperty("longest").GetInt32());
        AssertMetrics(result.GetProperty("metrics"), 10, 6, 3);
        Assert.Equal(2, result.GetProperty("items").GetArrayLength());

        CliResult twice = Run("-q", "--text-metrics", a, a);
        Assert.Equal(Run("-q", "--text-metrics", a).StdOut, twice.StdOut);
    }

    [Fact]
    public void TextMetrics_Verbose_ShowsPerFile()
    {
        using var tmp = new TempDir();
        string path = tmp.WriteBytes("a.txt", "aa\n"u8.ToArray());
        CliResult verbose = Run("-v", "--no-color", "--text-metrics", path);
        Assert.Equal(ExitCodes.Ok, verbose.Exit);
        Assert.Contains($"      1       0       1       2       3       3       1 {path}\n", verbose.StdOut);
        Assert.Contains("bytes      3\n", verbose.StdOut);

        CliResult plain = Run("-v", "--no-color", path);
        Assert.Contains($"      1       0       1       2 {path}\n", plain.StdOut);
        Assert.DoesNotContain("bytes", plain.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void TextMetrics_ExtensionsStillFilterDirectory()
    {
        using var tmp = new TempDir();
        tmp.WriteBytes("keep.md", "你\n"u8.ToArray());
        tmp.WriteBytes("skip.cs", "x\n"u8.ToArray());
        CliResult r = Run("--json", "--text-metrics", "--extensions", "md", tmp.Root);
        Assert.Equal(ExitCodes.Ok, r.Exit);
        JsonElement result = Envelope(r.StdOut).GetProperty("result");
        Assert.Equal(1, result.GetProperty("files").GetInt32());
        Assert.Equal(1, result.GetProperty("lines").GetInt32());
        AssertMetrics(result.GetProperty("metrics"), 4, 2, 1);
    }

    [Fact]
    public void TextMetrics_DirectorySkipAndPartialFailure()
    {
        using var tmp = new TempDir();
        string scan = Path.Combine(tmp.Root, "scan");
        string outside = Path.Combine(tmp.Root, "outside");
        Directory.CreateDirectory(scan);
        Directory.CreateDirectory(outside);
        tmp.WriteBytes("scan/ok.txt", "ab\n\n"u8.ToArray());
        File.WriteAllBytes(Path.Combine(scan, "blob.bin"), [1, 0, 2]);
        File.WriteAllBytes(Path.Combine(outside, "secret.txt"), "SECRET\n"u8.ToArray());
        tmp.DirectoryReparse("scan/jump", outside);

        CliResult r = Run("--json", "--text-metrics", scan);
        Assert.Equal(ExitCodes.ResultNo, r.Exit);
        JsonElement env = Envelope(r.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("partial_failure", env.GetProperty("error").GetProperty("code").GetString());
        JsonElement result = env.GetProperty("result");
        Assert.Equal(1, result.GetProperty("files").GetInt32());
        Assert.Equal(2, result.GetProperty("lines").GetInt32());
        Assert.Equal(1, result.GetProperty("empty").GetInt32());
        Assert.Equal(1, result.GetProperty("nonempty").GetInt32());
        Assert.Equal(2, result.GetProperty("longest").GetInt32());
        AssertMetrics(result.GetProperty("metrics"), 4, 4, 1);
        Assert.Equal("binary_file", result.GetProperty("errors")[0].GetProperty("code").GetString());
        Assert.DoesNotContain("SECRET", r.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("secret.txt", result.GetProperty("items").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TextMetrics_Projections_RejectedBeforeRead()
    {
        string missing = Path.Combine(Path.GetTempPath(), "linex-missing-" + Guid.NewGuid().ToString("N") + ".txt");
        CliResult histogram = Run("--text-metrics", "--histogram", missing);
        Assert.Equal(ExitCodes.Usage, histogram.Exit);
        Assert.Equal("", histogram.StdOut);
        Assert.Contains("cannot combine --text-metrics", histogram.StdErr);

        CliResult longer = Run("--json", "--longer-than", "1", "--text-metrics", missing);
        Assert.Equal(ExitCodes.Usage, longer.Exit);
        JsonElement env = Envelope(longer.StdOut);
        Assert.False(env.GetProperty("ok").GetBoolean());
        Assert.Equal("usage", env.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(JsonValueKind.Null, env.GetProperty("result").ValueKind);
        Assert.False(File.Exists(missing));
    }

    private static void AssertMetrics(JsonElement metrics, long bytes, long scalars, long words)
    {
        Assert.Equal(JsonValueKind.Number, metrics.GetProperty("bytes").ValueKind);
        Assert.Equal(JsonValueKind.Number, metrics.GetProperty("scalars").ValueKind);
        Assert.Equal(JsonValueKind.Number, metrics.GetProperty("words").ValueKind);
        Assert.Equal(bytes, metrics.GetProperty("bytes").GetInt64());
        Assert.Equal(scalars, metrics.GetProperty("scalars").GetInt64());
        Assert.Equal(words, metrics.GetProperty("words").GetInt64());
        Assert.Equal(3, metrics.EnumerateObject().Count());
    }
}
