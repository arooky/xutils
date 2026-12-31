namespace Envx;

/// <summary>任务示例与变量查询的业务结果；完整错误表放手册。</summary>
internal static class HelpText
{
    internal const string Examples = RootCommand.Examples;
    internal static string Extra => Examples + """


        查询结果：0 已设置（含空值），1 未设置。
        检查时全部满足返回 0，否则返回 1。missing 为缺失，empty 为空，non_empty 为非空。
        --names-from 每行一个名称，只检查当前进程。清单不能为空，最多 1 MiB 和 65536 项。
        减号开头的位置名称放在 -- 后。单独的 - 仅可作配置键，用 --file .env -- - 查询。
        配置键去掉两端空白后不能为空，不能含 NUL。值按原文保留。
        名称和值显示时转义控制字符与反斜杠。用 --json 读取原始字段。
        单名查询加 -q 直接输出原值或拆分条目，可能含控制字符。
        --file - 读到输入结束。Windows 终端可按 Ctrl+Z 后回车结束。
        """;
}
