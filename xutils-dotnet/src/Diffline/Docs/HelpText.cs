namespace Diffline;
internal static class HelpText
{
 internal const string Examples=RootCommand.Examples;
 internal const string Extra="""
左右两个输入都须明确给出，最多一侧用 - 读标准输入；./- 表示文件。
0表示相同，1表示有差异；资源不足或取消也返回1，并说明原因。
空白选项可组合；先去首尾空白，再合并空格/TAB，最后按大小写规则比较。
减号或@开头的文件写 ./名称，或放在 -- 后；手册和补全请单独生成。
摘要与诊断转义路径中的反斜杠和控制字符。脚本读取原路径请用 --json。
""";
}
