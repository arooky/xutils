using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;

namespace Newerx;
public static class Program
{
 public static int Main(string[] args)
 {
  try { return XUtils.Cli.StandardStreams.Run(()=>Run(args)); }
  catch(IOException) { ReportFailure("newerx: 输出失败，请检查管道或重定向。"); return ExitCodes.ResultNo; }
  catch(Exception error) when(error is not (OutOfMemoryException or OperationCanceledException))
  { ReportFailure("newerx: 无法完成时间比较。"); return ExitCodes.ResultNo; }
 }
 private static void ReportFailure(string message)
 {
  try
  {
   if(Console.IsErrorRedirected)
   { using Stream error=Console.OpenStandardError(); error.Write(System.Text.Encoding.UTF8.GetBytes(message+"\n")); }
   else Console.Error.WriteLine(message);
  }
  catch(IOException) { }
 }
 internal static int Run(string[] args)
 {
  int separator=Array.IndexOf(args,"--");
  string[] cli=separator<0?args:args[..separator];
  string[] literal=separator<0?[]:args[(separator+1)..];
  System.CommandLine.RootCommand root=RootCommand.Build(out GlobalOptions globals,literal);
  var responses=new ResponseFileCache();
  ParseResult parsed=ParserInputPolicy.Parse(root,cli,responses.Configuration);
  if(parsed.Action is NewerxHelpAction or VersionAction)
   return ((SynchronousCommandLineAction)parsed.Action).Invoke(parsed);
  string[] bindingErrors=ParserInputPolicy.Errors(root,parsed,cli,responses);
  if(parsed.Errors.Count>0||bindingErrors.Length>0)
  {
   string[] errors=bindingErrors.Concat(parsed.Errors.Select(error=>error.Message)).ToArray();
   if(parsed.GetValue(globals.Json)&&!DocumentationMode.HasOptions(parsed,globals))
    Console.WriteLine(JsonOut.FailEnvelope(NewerxException.Usage(string.Join("; ",errors))));
   else
   {
    foreach(string error in errors)Console.Error.WriteLine($"newerx: {error}");
    Console.Error.WriteLine("请给出两个待比较路径，例如 newerx source.txt build.txt；用 newerx --help 查看用法。");
   }
   return ExitCodes.Usage;
  }
  return parsed.Invoke(new InvocationConfiguration {EnableDefaultExceptionHandler=false});
 }
}
