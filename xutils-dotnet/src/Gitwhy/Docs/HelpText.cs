namespace Gitwhy;

/// <summary>
/// --help 附加段落：示例与退出码表（conventions §1.3 / §2）。
/// 每条示例都是真实可运行形态且有对应测试（示例即契约，conventions §6）。
/// </summary>
internal static class HelpText
{
    /// <summary>示例段（转发 RootCommand.Examples，就近维护于命令装配处，conventions §14.2）。</summary>
    internal const string Examples = RootCommand.Examples;

    /// <summary>退出码表（conventions §2；gitwhy 无自定义码段）。</summary>
    internal const string ExitCodeTable = """
        退出码:
          0    成功（已定位变更，或已给出区间内每一行）
          1    git 子进程失败
          2    用法错误（缺参数 / flag 组合互斥）
          3    输入无效（空路径 / 非法行号或区间 / 非法修订 / 输出超限）
          4    资源不存在（非 git 仓 / 无历史 / 快照缺路径 / git 不在 PATH）
          5    权限不足
          124  超时
        """;

    /// <summary>"示例 + 退出码表"附加段。</summary>
    internal static string Extra => Examples + "\n\n摘要、历史、行归属和诊断会转义控制字符与反斜杠。读取原字段用 --json。";
}
