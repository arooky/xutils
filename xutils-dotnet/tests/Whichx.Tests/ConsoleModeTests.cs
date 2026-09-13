using Whichx;

namespace Whichx.Tests;

/// <summary>颜色判定纯函数测试（conventions §3.3：--no-color > NO_COLOR > 非 TTY）。</summary>
public class ConsoleModeTests
{
    [Theory]
    [InlineData(true, null, true, false)]      // flag 优先：禁用
    [InlineData(false, "1", true, false)]      // NO_COLOR 非空：禁用
    [InlineData(false, "", true, true)]        // NO_COLOR 空串视为未设置
    [InlineData(false, null, false, false)]    // 非 TTY：禁用
    [InlineData(false, null, true, true)]      // 全通过：启用
    public void ShouldUseColor_DetectionOrder(bool noColorFlag, string? env, bool isTty, bool expected)
        => Assert.Equal(expected, ConsoleMode.ShouldUseColor(noColorFlag, env, isTty));

    [Fact]
    public void ErrorPrefix_ColorWrapsAnsi_NoColorPlain()
    {
        Assert.Equal("whichx:", ConsoleMode.ErrorPrefix(color: false));
        Assert.Equal("\e[31mwhichx:\e[0m", ConsoleMode.ErrorPrefix(color: true));
    }
}
