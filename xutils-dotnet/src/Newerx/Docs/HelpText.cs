namespace Newerx;
internal static class HelpText
{
 internal const string Examples=RootCommand.Examples;
 internal const string Extra = """
     0  第一项比第二项新，且时间差超过容差。
     1  第二项更新、时间相等或差值在容差内（含边界）。
     检查失败时先排查。路径缺失返回 4，无权读取返回 5。
     首次构建时若产物尚未生成，请先确认输入和输出路径。
     只读修改时间，不消费标准输入。递归不跟随链接。减号开头路径放在 -- 后。
     Linux 递归遇到非 UTF-8 名称时返回 3，请先检查提示的目录。
     """;
}
