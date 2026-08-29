namespace Whichx;

/// <summary>颜色与终端检测（conventions §3.3：--no-color > NO_COLOR 环境变量 > 非 TTY）。</summary>
public static class ConsoleMode
{
    /// <summary>纯函数版颜色判定，便于单测：flag 优先，其次 NO_COLOR 非空即禁用，最后非 TTY 自动禁用。</summary>
    public static bool ShouldUseColor(bool noColorFlag, string? noColorEnv, bool isTty)
        => !noColorFlag && string.IsNullOrEmpty(noColorEnv) && isTty;

    /// <summary>stderr 是否启用颜色（颜色仅用于人类轨的错误前缀，无色时信息不丢失）。</summary>
    public static bool StderrColorEnabled(bool noColorFlag)
        => ShouldUseColor(noColorFlag, Environment.GetEnvironmentVariable("NO_COLOR"), !Console.IsErrorRedirected);

    /// <summary>错误前缀：启用颜色时以 ANSI 红色呈现（自实现转义，不引第三方库）。</summary>
    public static string ErrorPrefix(bool color) => color ? "\e[31mwhichx:\e[0m" : "whichx:";
}
