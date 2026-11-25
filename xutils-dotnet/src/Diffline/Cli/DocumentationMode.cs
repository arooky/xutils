using System.CommandLine;
using System.CommandLine.Parsing;
namespace Diffline;
internal static class DocumentationMode
{
 internal static bool Specified(ParseResult parsed,Option option)=>parsed.GetResult(option) is OptionResult {Implicit:false,IdentifierTokenCount:>0};
 internal static bool HasOptions(ParseResult parsed,GlobalOptions options)=>Specified(parsed,options.Completion)||Specified(parsed,options.Man);
 internal static int? TryExecute(ParseResult parsed,GlobalOptions options,Argument<string> left,Argument<string> right,string[] literal)
 {
  if(!HasOptions(parsed,options))return null;
  string? shell=parsed.GetValue(options.Completion);
  Option[] business=[options.Json,options.IgnoreSpace,options.IgnoreCase,options.CollapseSpace];
  bool manual=parsed.GetValue(options.Man);
  if(Specified(parsed,options.Man)&&!manual || shell is not null&&Specified(parsed,options.Man)
   || new Option[]{options.Man,options.Completion}.Any(option=>parsed.GetResult(option) is OptionResult {IdentifierTokenCount:>1})
   || parsed.GetValue(left) is not null||parsed.GetValue(right) is not null||literal.Length>0||business.Any(option=>Specified(parsed,option)))
  {Console.Error.WriteLine("diffline: 补全和手册请单独使用，例如 diffline --completion bash 或 diffline --man。");return ExitCodes.Usage;}
  ArtifactText.Write(shell is null?ManPage.Text:CompletionScripts.For(shell));return ExitCodes.Ok;
 }
}
