namespace Timex;

/// <summary>
/// --help 附加段落：示例与退出码表（conventions §1.3 / §2）。
/// 每条示例都是真实可运行形态且有对应测试（示例即契约，conventions §6）。
/// </summary>
internal static class HelpText
{
    /// <summary>示例段（平坦设计：timex [options] -- COMMAND [ARGS...]）。</summary>
    internal const string Examples = """
        示例:
          timex -- dotnet build                        单次计时
          timex --runs 5 --warmup 1 -- dotnet build    1 轮预热 + 5 轮统计
          timex --timeout 10s -- long-running-app      超时 10s 后终止
          timex --json --runs 3 -- echo hello          JSON 机器轨输出
        """;

    /// <summary>退出码表（conventions §2；timex 无自定义码段）。</summary>
    internal const string ExitCodeTable = """
        退出码:
          0    成功（计时完成）
          1    命令失败（无法启动）
          2    用法错误
          3    输入无效
          124  超时
        """;

    /// <summary>"示例 + 退出码表"附加段。</summary>
    internal static string Extra => $"{Examples}\n\n{ExitCodeTable}";
}
