namespace Runx;

/// <summary>
/// --help 附加段落：示例与退出码表（conventions §1.3 / §2）。
/// 每条示例都是真实可运行形态且有对应测试（示例即契约，conventions §6）。
/// </summary>
internal static class HelpText
{
    /// <summary>示例段（转发 RootCommand.Examples，就近维护于命令装配处，conventions §14.2）。</summary>
    internal const string Examples = RootCommand.Examples;

    /// <summary>退出码表（conventions §2；runx 无自定义码段）。</summary>
        internal const string ExitCodeTable = """
        退出码:
          0    成功（子进程退出码 0，或 --dry-run；show / output 读取成功也是 0）
          1    子进程非 0（不透传真实码）、Ctrl+C 取消或输出 I/O 失败
          2    用法错误
          3    输入无效（--timeout / --out / --tail-bytes / 输出流或范围 / 记录损坏）
          4    可执行文件不存在，或记录目录 / run.json 不存在
          5    权限不足
          124  超时（show 不透传 124）
        """;

    /// <summary>"示例 + 退出码表"附加段。</summary>
    internal static string Extra => $"{Examples}\n\n{ExitCodeTable}";
}
