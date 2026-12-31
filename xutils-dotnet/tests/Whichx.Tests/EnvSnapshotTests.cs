using System.Text;
using Whichx;

namespace Whichx.Tests;

/// <summary>--env 快照解析纯函数单测（设计文档 §2.3：非 JSON / 缺 path 字段 → invalid_env_file）。</summary>
public class EnvSnapshotTests
{
    [Fact]
    public void Parse_ValidSnapshot_ReturnsPathAndPathext()
    {
        EnvSnapshotDto dto = EnvSnapshot.Parse(
            """{ "path": "C:\\bin;D:\\tools", "pathext": ".EXE;.CMD" }""", "a.json");
        Assert.Equal("C:\\bin;D:\\tools", dto.Path);
        Assert.Equal(".EXE;.CMD", dto.Pathext);
    }

    [Fact]
    public void Parse_PathextOmitted_ReturnsNull()
    {
        EnvSnapshotDto dto = EnvSnapshot.Parse("""{ "path": "/usr/bin" }""", "a.json");
        Assert.Equal("/usr/bin", dto.Path);
        Assert.Null(dto.Pathext);
    }

    [Fact]
    public void Parse_CaseInsensitiveKeys_Accepted()
    {
        // PowerShell 导出可能写成 Path / PATHEXT 等大小写变体（宽容读取）
        EnvSnapshotDto dto = EnvSnapshot.Parse("""{ "Path": "/bin", "PATHEXT": ".EXE" }""", "a.json");
        Assert.Equal("/bin", dto.Path);
        Assert.Equal(".EXE", dto.Pathext);
    }

    [Fact]
    public void Parse_IgnoresRepeatedAndNestedExtensionFields()
    {
        var dto = EnvSnapshot.Parse("""
            {
              "extra": { "PATH": "nested", "path": "other", "PATHEXT": ".COM" },
              "P\u0041TH": "bin",
              "extra": [{ "pathext": ".CMD" }],
              "PATHEXT": ".EXE"
            }
            """, "a.json");
        Assert.Equal(new EnvSnapshotDto("bin", ".EXE"), dto);
    }

    [Theory]
    [InlineData("""{"path":"private","path":"private"}""", "path")]
    [InlineData("""{"PATH":null,"path":"private"}""", "path")]
    [InlineData("""{"path":"private","p\u0061Th":"other"}""", "path")]
    [InlineData("""{"path":"bin","pathext":".private","pathext":".other"}""", "pathext")]
    [InlineData("""{"path":"bin","PATHEXT":null,"PathExt":".private"}""", "pathext")]
    [InlineData("""{"path":"bin","pathext":".private","pAth\u0045xt":".other"}""", "pathext")]
    public void Parse_RejectsDuplicateKnownKeysWithoutEchoingValues(string text, string field)
    {
        var e = Assert.Throws<WhichxException>(() => EnvSnapshot.Parse(text, "a.json"));
        Assert.Equal("invalid_env_file", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
        Assert.Contains(field, e.Message);
        Assert.Contains("一次", e.Message);
        Assert.DoesNotContain("private", e.Message);
        Assert.DoesNotContain("other", e.Message);
    }

    [Theory]
    [InlineData("not json at all")]          // 非 JSON
    [InlineData("[1, 2]")]                   // JSON 但非对象
    public void Parse_InvalidJson_ThrowsInvalidEnvFile(string text)
    {
        WhichxException e = Assert.Throws<WhichxException>(() => EnvSnapshot.Parse(text, "bad.json"));
        Assert.Equal("invalid_env_file", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
    }

    [Theory]
    [InlineData("{}")]                       // 缺 path 字段
    [InlineData("""{ "path": null }""")]     // path 显式为 null
    [InlineData("""{ "pathext": ".EXE" }""")]
    [InlineData("null")]                     // 整体为 null
    public void Parse_MissingPathField_ThrowsInvalidEnvFile(string text)
    {
        WhichxException e = Assert.Throws<WhichxException>(() => EnvSnapshot.Parse(text, "bad.json"));
        Assert.Equal("invalid_env_file", e.Code);
        Assert.Contains("missing 'path' field", e.Message);
    }

    [Fact]
    public void Load_FileNotFound_ThrowsEnvFileNotFound()
    {
        string missing = Path.Combine(Path.GetTempPath(), "whichx-no-such-snapshot.json");
        WhichxException e = Assert.Throws<WhichxException>(() => EnvSnapshot.Load(missing));
        AssertEnvNotFound(e);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Load_EmptyPath_ThrowsEnvFileNotFound(string path)
    {
        // 空字符串与被运行时当成空路径的空白。v0.6.3 的 GetFullPath 会抛 ArgumentException。
        WhichxException e = Assert.Throws<WhichxException>(() => EnvSnapshot.Load(path));
        AssertEnvNotFound(e);
    }

    [Fact]
    public void Load_EmbeddedNul_ThrowsEnvFileNotFound()
    {
        // NUL 无法经 OS argv 传入，只在 Core 边界覆盖，不伪造进程参数。
        WhichxException e = Assert.Throws<WhichxException>(() => EnvSnapshot.Load("snap\0shot.json"));
        AssertEnvNotFound(e);
        Assert.DoesNotContain("invalid path", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_PlatformIllegalPath_ThrowsEnvFileNotFound()
    {
        string path = OperatingSystem.IsWindows()
            ? "env|snap.json"
            : Path.Combine(Path.GetTempPath(), new string('a', 256));
        WhichxException e = Assert.Throws<WhichxException>(() => EnvSnapshot.Load(path));
        AssertEnvNotFound(e);
    }

    [Fact]
    public void Load_PathTooLong_ThrowsEnvFileNotFound()
    {
        WhichxException e = Assert.Throws<WhichxException>(() => EnvSnapshot.Load(new string('a', 40_000)));
        AssertEnvNotFound(e);
    }

    [Fact]
    public void Load_IllegalUtf8_ThrowsInvalidEnvFile()
    {
        // 0xFF 夹在字符串里：旧的 ReadAllText 会换成 U+FFFD，JSON 仍能解析。
        byte[] head = Encoding.UTF8.GetBytes("{\"path\":\"a");
        byte[] tail = Encoding.UTF8.GetBytes("b\"}");
        byte[] bytes = new byte[head.Length + 1 + tail.Length];
        head.CopyTo(bytes, 0);
        bytes[head.Length] = 0xFF;
        tail.CopyTo(bytes, head.Length + 1);

        WhichxException e = LoadBytes(bytes);
        AssertInvalidEncoding(e);
    }

    [Fact]
    public void Load_TruncatedUtf8Sequence_ThrowsInvalidEnvFile()
    {
        // U+20AC 的 UTF-8 是 E2 82 AC；这里丢掉最后一字节。
        byte[] head = Encoding.UTF8.GetBytes("{\"path\":\"x");
        byte[] tail = Encoding.UTF8.GetBytes("\"}");
        byte[] bytes = new byte[head.Length + 2 + tail.Length];
        head.CopyTo(bytes, 0);
        bytes[head.Length] = 0xE2;
        bytes[head.Length + 1] = 0x82;
        tail.CopyTo(bytes, head.Length + 2);

        WhichxException e = LoadBytes(bytes);
        AssertInvalidEncoding(e);
    }

    [Fact]
    public void Load_TruncatedUtf16_ThrowsInvalidEnvFile()
    {
        // Windows PowerShell 重定向的 UTF-16 LE BOM，正文少一个字节。
        byte[] body = Encoding.Unicode.GetBytes("{\"path\":\"/usr/bin\"}");
        byte[] bytes = new byte[2 + body.Length - 1];
        bytes[0] = 0xFF;
        bytes[1] = 0xFE;
        body.AsSpan(0, body.Length - 1).CopyTo(bytes.AsSpan(2));

        WhichxException e = LoadBytes(bytes);
        AssertInvalidEncoding(e);
    }

    [Fact]
    public void Load_Utf8Bom_ReadsSnapshot()
    {
        byte[] json = Encoding.UTF8.GetBytes("""{"path":"/usr/bin","pathext":".sh"}""");
        byte[] bytes = new byte[3 + json.Length];
        bytes[0] = 0xEF;
        bytes[1] = 0xBB;
        bytes[2] = 0xBF;
        json.CopyTo(bytes, 3);

        EnvSnapshotDto dto = LoadOk(bytes);
        Assert.Equal("/usr/bin", dto.Path);
        Assert.Equal(".sh", dto.Pathext);
        Assert.DoesNotContain('\uFEFF', dto.Path!);
    }

    [Fact]
    public void Load_PowerShellUtf16LeBom_ReadsSnapshot()
    {
        // 合成 Windows PowerShell 5.1「ConvertTo-Json 再重定向」的字节：
        // UTF-16 LE BOM、CRLF、冒号后两个空格。路径是夹具，不读真实环境。
        const string json = "{\r\n    \"path\":  \"C:\\\\Tools\\\\bin\",\r\n    \"pathext\":  \".EXE;.CMD\"\r\n}\r\n";
        byte[] bytes = Utf16LeBom(json);
        Assert.Equal(0xFF, bytes[0]);
        Assert.Equal(0xFE, bytes[1]);

        EnvSnapshotDto dto = LoadOk(bytes);
        Assert.Equal(@"C:\Tools\bin", dto.Path);
        Assert.Equal(".EXE;.CMD", dto.Pathext);
        Assert.DoesNotContain('\uFFFD', dto.Path!);
    }

    [Fact]
    public void Load_Utf16BeBom_ReadsSnapshot()
    {
        byte[] body = new UnicodeEncoding(bigEndian: true, byteOrderMark: false).GetBytes("""{"path":"/opt/bin"}""");
        byte[] bytes = new byte[2 + body.Length];
        bytes[0] = 0xFE;
        bytes[1] = 0xFF;
        body.CopyTo(bytes, 2);

        EnvSnapshotDto dto = LoadOk(bytes);
        Assert.Equal("/opt/bin", dto.Path);
    }

    [Fact]
    public void Load_Utf32LeBom_ReadsSnapshot()
    {
        // FF FE 00 00 必须判成 UTF-32 LE，不能当成 UTF-16 LE。
        byte[] body = new UTF32Encoding(bigEndian: false, byteOrderMark: false).GetBytes("""{"path":"/bin"}""");
        byte[] bytes = new byte[4 + body.Length];
        bytes[0] = 0xFF;
        bytes[1] = 0xFE;
        bytes[2] = 0x00;
        bytes[3] = 0x00;
        body.CopyTo(bytes, 4);

        EnvSnapshotDto dto = LoadOk(bytes);
        Assert.Equal("/bin", dto.Path);
    }

    [Fact]
    public void Load_LiteralReplacementCharacter_IsAccepted()
    {
        // 正文里合法的 U+FFFD（EF BF BD）不是解码失败。
        byte[] head = Encoding.UTF8.GetBytes("{\"path\":\"a");
        byte[] tail = Encoding.UTF8.GetBytes("b\"}");
        byte[] bytes = new byte[head.Length + 3 + tail.Length];
        head.CopyTo(bytes, 0);
        bytes[head.Length] = 0xEF;
        bytes[head.Length + 1] = 0xBF;
        bytes[head.Length + 2] = 0xBD;
        tail.CopyTo(bytes, head.Length + 3);

        EnvSnapshotDto dto = LoadOk(bytes);
        Assert.Equal("a\uFFFDb", dto.Path);
    }

    private static byte[] Utf16LeBom(string text)
    {
        byte[] body = Encoding.Unicode.GetBytes(text);
        byte[] all = new byte[2 + body.Length];
        all[0] = 0xFF;
        all[1] = 0xFE;
        body.CopyTo(all, 2);
        return all;
    }

    private static WhichxException LoadBytes(byte[] bytes)
    {
        string path = WriteTemp(bytes);
        try
        {
            return Assert.Throws<WhichxException>(() => EnvSnapshot.Load(path));
        }
        finally
        {
            TryDelete(path);
        }
    }

    private static EnvSnapshotDto LoadOk(byte[] bytes)
    {
        string path = WriteTemp(bytes);
        try
        {
            return EnvSnapshot.Load(path);
        }
        finally
        {
            TryDelete(path);
        }
    }

    private static void AssertEnvNotFound(WhichxException exception)
    {
        Assert.Equal("env_file_not_found", exception.Code);
        Assert.Equal(ExitCodes.NotFound, exception.ExitCode);
        Assert.Contains("env snapshot file not found", exception.Message);
        Assert.DoesNotContain("ArgumentException", exception.Message, StringComparison.Ordinal);
    }

    private static void AssertInvalidEncoding(WhichxException e)
    {
        Assert.Equal("invalid_env_file", e.Code);
        Assert.Equal(ExitCodes.InvalidInput, e.ExitCode);
        Assert.Contains("invalid encoding", e.Message);
        Assert.DoesNotContain("\uFFFD", e.Message);
    }

    private static string WriteTemp(byte[] bytes)
    {
        string path = Path.Combine(Path.GetTempPath(), "whichx-env-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
    }
}
