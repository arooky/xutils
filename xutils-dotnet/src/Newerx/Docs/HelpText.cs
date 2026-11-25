namespace Newerx;
internal static class HelpText
{
 internal const string Examples=RootCommand.Examples;
 internal static string Extra => "第一路径严格更新返回0；第二更新、相同或落在容差内返回1。\n比较时只读修改时间，不消费标准输入；递归不跟随链接。减号开头路径放在 -- 后。\n\n"+Examples;
}
