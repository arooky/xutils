namespace Newerx;

/// <summary>
/// --help 附加段落：示例与退出码表（conventions §1.3 / §2）。
/// 每条示例都是真实可运行形态且有对应测试（示例即契约，conventions §6）。
/// </summary>
internal static class HelpText
{
    /// <summary>示例段（转发 RootCommand.Examples，就近维护于命令装配处，conventions §14.2）。</summary>
    internal const string Examples = RootCommand.Examples;

    /// <summary>退出码表（conventions §2；newerx 无自定义码段）。</summary>
    internal const string ExitCodeTable = """
        退出码:
          0    第一参数 mtime 超出容差且新于第二
          1    第一参数更旧，或两路径 mtime 相同 / 落入容差
          2    用法错误
          3    输入无效（空路径 / 非普通文件或目录 / 重解析点 / 非法 duration / --recursive 不是两个目录）
          4    资源不存在（含递归扫描中消失）
          5    权限不足（含递归扫描中的属性或枚举）
        """;

    /// <summary>"示例 + 退出码表"附加段。</summary>
    internal static string Extra => $"{Examples}\n\n{ExitCodeTable}";
}
