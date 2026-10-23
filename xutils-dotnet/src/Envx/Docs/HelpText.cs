namespace Envx;

/// <summary>
/// --help 附加段落：示例与退出码表（conventions §1.3 / §2）。
/// 每条示例都是真实可运行形态且有对应测试（示例即契约，conventions §6）。
/// </summary>
internal static class HelpText
{
    /// <summary>示例段（转发 RootCommand.Examples，就近维护于命令装配处，conventions §14.2）。</summary>
    internal const string Examples = RootCommand.Examples;

    /// <summary>退出码表（conventions §2；envx 无自定义码段）。</summary>
    internal const string ExitCodeTable = """
        退出码:
          0    变量已设置（含空值）；无参数时列出完成
          1    变量未设置；读取 stdin 失败
          2    用法错误
          3    输入无效（空名称 / 含 '=' / 未知或不受支持的 --target / 非法文件行 / 非法 UTF-8）
          4    --file 指定的文件不存在
          5    --file 无权读取
        """;

    /// <summary>"示例 + 退出码表"附加段。</summary>
    internal static string Extra => $"{Examples}\n\n{ExitCodeTable}";
}
