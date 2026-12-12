namespace XUtils.Cli;

/// <summary>仅判定是否启用颜色。各工具负责选择输出流、前缀和着色内容。</summary>
public static class TerminalColor
{
    public static bool Enabled(bool noColorFlag, string? noColorEnv, bool isTty)
        => !noColorFlag && string.IsNullOrEmpty(noColorEnv) && isTty;

    public static bool Stdout(bool noColorFlag)
        => Enabled(noColorFlag, Environment.GetEnvironmentVariable("NO_COLOR"), !Console.IsOutputRedirected);

    public static bool Stderr(bool noColorFlag)
        => Enabled(noColorFlag, Environment.GetEnvironmentVariable("NO_COLOR"), !Console.IsErrorRedirected);
}
