namespace Envx;

/// <summary>任务示例与变量查询的业务结果；完整错误表放手册。</summary>
internal static class HelpText
{
    internal const string Examples = RootCommand.Examples;
    internal static string Extra => $"{Examples}\n\n查询结果：0 已设置（含空值），1 未设置。\n检查时全部满足返回 0，否则返回 1。missing 为缺失，empty 为空，non_empty 为非空。\n--names-from 每行一个名称，只检查当前进程。清单不能为空，最多 1 MiB 和 65536 项。\n减号开头的位置名称放在 -- 后。\n--file - 读到输入结束；Windows终端可按 Ctrl+Z 后回车结束。";
}
