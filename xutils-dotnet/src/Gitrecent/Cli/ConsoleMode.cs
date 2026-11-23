using System.Text;

namespace Gitrecent;

/// <summary>颜色与终端检测（conventions §3.3：--no-color > NO_COLOR 环境变量 > 非 TTY）。</summary>
internal static class ConsoleMode
{
    /// <summary>仅装配无BOM UTF8标准双流，退出时恢复writer，不改控制台代码页或stdin。</summary>
    internal static int RunUtf8Output(Func<int> action)
    {
        TextWriter oldOut = Console.Out;
        TextWriter oldError = Console.Error;
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var output = new StreamWriter(Console.OpenStandardOutput(), encoding, leaveOpen: true) { AutoFlush = true };
        using var error = new StreamWriter(Console.OpenStandardError(), encoding, leaveOpen: true) { AutoFlush = true };
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            return action();
        }
        finally
        {
            Console.SetOut(oldOut);
            Console.SetError(oldError);
        }
    }

    /// <summary>纯函数版颜色判定，便于单测：flag 优先，其次 NO_COLOR 非空即禁用，最后非 TTY 自动禁用。</summary>
    internal static bool ShouldUseColor(bool noColorFlag, string? noColorEnv, bool isTty)
        => !noColorFlag && string.IsNullOrEmpty(noColorEnv) && isTty;

    /// <summary>stdout 是否启用颜色（人类轨摘要着色）。</summary>
    internal static bool StdoutColorEnabled(bool noColorFlag)
        => ShouldUseColor(noColorFlag, Environment.GetEnvironmentVariable("NO_COLOR"), !Console.IsOutputRedirected);

    /// <summary>stderr 是否启用颜色（错误前缀着色，无色时信息不丢失）。</summary>
    internal static bool StderrColorEnabled(bool noColorFlag)
        => ShouldUseColor(noColorFlag, Environment.GetEnvironmentVariable("NO_COLOR"), !Console.IsErrorRedirected);

    /// <summary>错误前缀：启用颜色时以 ANSI 红色呈现（自实现转义，不引第三方库）。</summary>
    internal static string ErrorPrefix(bool color) => color ? "\e[31mgitrecent:\e[0m" : "gitrecent:";
}
