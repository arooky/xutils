using System.CommandLine;
using System.CommandLine.Parsing;
namespace Newerx;
/// <summary>按实际位置Token身份核验原始参数来源；合法时长值不会被误当未知选项。</summary>
internal static class ParserInputPolicy
{
 internal static ParseResult Parse(System.CommandLine.RootCommand root,IEnumerable<string> arguments,ParserConfiguration configuration)
  // 明确区分根标识与Main收到的用户argv；SCL不能把第一路径恰好同工具名时吞作根命令。
  => root.Parse([root.Name,..arguments],configuration);

 internal static string[] Errors(System.CommandLine.RootCommand root, ParseResult parsed, string[] original, ResponseFileCache responses)
 {
  responses.Freeze();
  string[] expanded=responses.Expand(original).ToArray();
  var plain=new ParserConfiguration { ResponseFileTokenReplacer=null };
  ParseResult probe=Parse(root,expanded,plain);
  // 只在公开解析器确认展开与实际分词完全相同时定位，不自行猜测响应文件文法或相同文本归属。
  if(!probe.Tokens.Select(token=>(token.Value,token.Type)).SequenceEqual(parsed.Tokens.Select(token=>(token.Value,token.Type))))
   return ["无法核定参数归属，请将两个路径放在 -- 后。"];
  var positions=root.Arguments.SelectMany(argument=>parsed.GetResult(argument)?.Tokens??[]).ToArray();
  var indices=Enumerable.Range(0,parsed.Tokens.Count).Where(index=>positions.Any(token=>ReferenceEquals(token,parsed.Tokens[index]))).ToHashSet();
  for(int index=0;index<expanded.Length;index++)
  {
   string argument=expanded[index];if(argument=="--")break;
   if(argument=="-"||!argument.StartsWith('-'))continue;
   // 正常选项/合法组合不做前缀重复解析；只有可能泄漏位置Token的原参数需要按实际身份定位。
   ParseResult single=Parse(root,[argument],plain);
   if(!root.Arguments.Any(position=>single.GetResult(position) is ArgumentResult {Tokens.Count:>0}))continue;
   int before=index==0?0:Parse(root,expanded[..index],plain).Tokens.Count;
   int after=Parse(root,expanded[..(index+1)],plain).Tokens.Count;
   if(Enumerable.Range(before,Math.Max(0,after-before)).Any(indices.Contains))
    return ["选项附加内容不能作为路径；请检查选项拼写，路径请单独给出，或放在 -- 后。"];
  }
  return [];
 }
}
