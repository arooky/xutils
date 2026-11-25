using System.CommandLine;
using System.CommandLine.Parsing;
namespace Newerx;
internal static class DocumentationMode
{
 internal static bool Specified(ParseResult parsed,Option option)=>parsed.GetResult(option) is OptionResult {Implicit:false,IdentifierTokenCount:>0};
 internal static bool HasOptions(ParseResult parsed,GlobalOptions options)=>Specified(parsed,options.Completion)||Specified(parsed,options.Man);
 internal static int? TryExecute(ParseResult parsed,GlobalOptions options,Argument<string> first,Argument<string> second,Option<string?> tolerance,Option<bool> recursive,string[] literal)
 {
  if(!HasOptions(parsed,options))return null;
  string? shell=parsed.GetValue(options.Completion);
  bool manual=parsed.GetValue(options.Man);
  if(Specified(parsed,options.Man)&&!manual || shell is not null&&Specified(parsed,options.Man)
   || new Option[]{options.Man,options.Completion}.Any(option=>parsed.GetResult(option) is OptionResult {IdentifierTokenCount:>1})
   || parsed.GetValue(first) is not null||parsed.GetValue(second) is not null||literal.Length>0
   || new Option[]{options.Json,tolerance,recursive}.Any(option=>Specified(parsed,option)))
  { Console.Error.WriteLine("newerx: 补全和手册请单独使用，例如 newerx --completion bash 或 newerx --man。");return ExitCodes.Usage; }
  ArtifactText.Write(shell is null?ManPage.Text:CompletionScripts.For(shell));return ExitCodes.Ok;
 }
}
