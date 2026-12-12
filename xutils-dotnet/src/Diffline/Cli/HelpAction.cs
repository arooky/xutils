using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Diffline;

/// <summary>-V/--version 动作：输出工具名与语义化版本（conventions §1.2：tool semver）。</summary>
internal sealed class VersionAction : SynchronousCommandLineAction
{
    public override int Invoke(ParseResult parseResult)
    {
        Console.WriteLine($"{JsonOut.ToolName} {JsonOut.ToolVersion}");
        return ExitCodes.Ok;
    }
}

/// <summary>按真实任务呈现一份简短选项表；完整错误/字段说明放手册。</summary>
internal sealed class DifflineHelpAction(System.CommandLine.RootCommand root) : SynchronousCommandLineAction
{
 public override int Invoke(ParseResult parseResult)
 {
  Console.WriteLine(root.Description);Console.WriteLine("\n用法:");
  Console.WriteLine("  diffline [options] <left> <right>\n  diffline --completion <bash|zsh|pwsh>\n  diffline --man");
  Console.WriteLine("\n"+HelpText.Examples);
  Console.WriteLine("\n"+HelpText.Extra);
  Console.WriteLine("\n选项:");
  var rows=root.Options.Where(option=>!option.Hidden).Select(option=>
  {
   string label=string.Join(", ",option.Aliases.Prepend(option.Name).OrderBy(name=>name.StartsWith("--",StringComparison.Ordinal)?1:0).ThenBy(name=>name,StringComparer.Ordinal));
   if(option.Arity.MaximumNumberOfValues>0&&option is not Option<bool>)label+=$" <{option.HelpName??"value"}>";
   return(Label:label,option.Description);
  }).ToArray();
  int width=rows.Max(row=>row.Label.Length);
  foreach(var row in rows)Console.WriteLine($"  {row.Label.PadRight(width)}  {row.Description}");
  return ExitCodes.Ok;
 }
}
