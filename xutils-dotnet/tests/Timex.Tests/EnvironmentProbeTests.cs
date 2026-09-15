using Timex;

namespace Timex.Tests;

/// <summary>
/// 环境快照采集测试：TryCapture() 含真实环境读取副作用，断言各字段被正确填充
/// （os/arch/cpus/memory/cwd 均为正值/非空、cwd 为绝对路径），不对具体值精确匹配。
/// </summary>
public class EnvironmentProbeTests
{
    [Fact]
    public void TryCapture_AllFieldsPopulated()
    {
        EnvironmentDto? dto = EnvironmentProbe.TryCapture();
        Assert.NotNull(dto);
        Assert.False(string.IsNullOrWhiteSpace(dto!.OsName));
        Assert.False(string.IsNullOrWhiteSpace(dto.OsVersion));
        Assert.Contains(dto.OsArch, new[] { "x64", "arm64", "x86" });
        Assert.True(dto.ProcessorCount > 0);
        Assert.True(dto.TotalMemoryBytes > 0);
        Assert.False(string.IsNullOrWhiteSpace(dto.Cwd));
        Assert.True(Path.IsPathRooted(dto.Cwd));
    }
}
