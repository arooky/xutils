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
        Assert.Equal("env_file_not_found", e.Code);
        Assert.Equal(ExitCodes.NotFound, e.ExitCode);
    }
}
