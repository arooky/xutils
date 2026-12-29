namespace Linex;

/// <summary>
/// --help 附加段落：示例与退出码表（conventions §1.3 / §2）。
/// 每条示例都是真实可运行形态且有对应测试（示例即契约，conventions §6）。
/// </summary>
internal static class HelpText
{
    /// <summary>示例段（转发 RootCommand.Examples，就近维护于命令装配处，conventions §14.2）。</summary>
    internal const string Examples = RootCommand.Examples;

    /// <summary>退出码表（conventions §2；linex 无自定义码段）。</summary>
    internal const string ExitCodeTable = """
        退出码:
          0    成功
          1    部分文件跳过或读失败
          2    用法错误
          3    输入无效（非法 UTF-8 / 非普通文件 / 非法扩展名 / 负的 --longer-than / 统计溢出）
          4    资源不存在
          5    权限不足
        """;

    /// <summary>"示例 + 退出码表"附加段。</summary>
    internal static string Extra => """
        省略路径时统计当前目录；- 读取标准输入，多路径合并统计。
        普通文件和重定向文本分块读取，按 Unicode 标量计算行长。
        Linux 目录内非 UTF-8 名称会被跳过，保留其余统计并返回 1。
        --files0-from - 读取路径清单，空清单统计零个文件，清单中的 - 是文件名。
        --text-metrics、--histogram、--longer-than 互斥；扩展名只筛目录。
        减号开头或名为man/completion的文件用 ./名称，或放在 -- 后。
        旧调用 linex completion <shell> / linex man 继续可用。
        """;
}
