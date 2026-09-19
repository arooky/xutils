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
          0    成功（已定位最后一次变更）
          1    git 子进程失败
          2    用法错误
          3    输入无效（空路径 / 非法 --line / 非法 --history）
          4    资源不存在（非 git 仓 / 路径无历史 / git 不在 PATH）
          5    权限不足
          124  超时
        """;

    /// <summary>"示例 + 退出码表"附加段。</summary>
    internal static string Extra => $"{Examples}\n\n{ExitCodeTable}";
}
