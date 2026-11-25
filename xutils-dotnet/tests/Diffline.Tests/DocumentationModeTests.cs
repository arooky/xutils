using Diffline;
using System.CommandLine;
namespace Diffline.Tests;
public partial class CliTests
{
 [Theory]
 [InlineData("bash")][InlineData("zsh")][InlineData("pwsh")]
 public void Completion_IsDeterministicAndStandalone(string shell)
 {
  CliResult first=Run("--completion",shell),second=Run("--quiet","--completion",shell);
  Assert.Equal(0,first.Exit);Assert.Empty(first.StdErr);Assert.Equal(first.StdOut,second.StdOut);
  Assert.Equal(first.StdOut,Run("--completion",shell).StdOut);Assert.DoesNotContain("\r",first.StdOut);
 }
 public static TheoryData<string[]> InvalidDocs=>new()
 {
  new[]{"--man=false"},new[]{"--man","--man"},new[]{"--completion","fish"},new[]{"--completion"},
  new[]{"--json","--man"},new[]{"--ignore-case","--man"},new[]{"--man","--completion","bash"},
  new[]{"--man","before.txt","after.txt"},new[]{"--man","--","before.txt"},
  new[]{"--completion","bash","--completion","bash"},new[]{"--completion","bash","-","before.txt"},
 };
 [Theory,MemberData(nameof(InvalidDocs))]
 public void DocsRejectMixedInputsWithoutReading(string[] args)
 {CliResult result=Run(args);Assert.Equal(2,result.Exit);Assert.Empty(result.StdOut);Assert.NotEmpty(result.StdErr);}
 [Fact]
 public void PhysicalSeparator_PreservesPathIdentityAndDoesNotExpandResponseFiles()
 {
  using var dir=new TempDir();dir.Write("--man","相同\n");dir.Write("@file.txt","相同\n");
  CliResult result=RunInCwd(dir.Root,"--json","--","--man","@file.txt");
  Assert.Equal(0,result.Exit);Assert.Empty(result.StdErr);Assert.True(Envelope(result.StdOut).GetProperty("result").GetProperty("identical").GetBoolean());
  Assert.Equal("--man",Envelope(result.StdOut).GetProperty("result").GetProperty("left").GetString());
  Assert.Equal("@file.txt",Envelope(result.StdOut).GetProperty("result").GetProperty("right").GetString());
  Assert.Equal(2,RunInCwd(dir.Root,"--json","--unknown","--","--man","@file.txt").Exit);
  Assert.Equal(0,RunInCwd(dir.Root,"--json","--ignore-case","--","--man","--man").Exit);
 }
 [Fact]
 public void CurrentRootName_IsAUserPathNotAnExecutableMarker()
 {
  string name=RootCommand.Build(out _).Name;using var dir=new TempDir();dir.Write(name,"left\n");dir.Write("other","right\n");
  CliResult result=RunInCwd(dir.Root,name,"other");Assert.Equal(1,result.Exit);Assert.Empty(result.StdErr);Assert.Contains("left       "+name+"\n",result.StdOut);
 }
 [Theory]
 [InlineData("diffline")][InlineData("diffline.exe")]
 public void ToolNamedInputs_PreserveBothPositionsAndResult(string name)
 {
  using var dir=new TempDir();dir.Write(name,"left\n");dir.Write("other","right\n");dir.Write("equal","left\n");
  foreach((string left,string right,int exit) in new[]{(name,"other",1),("other",name,1),(name,"equal",0),(name,name,0)})
  {
   CliResult human=RunInCwd(dir.Root,left,right);Assert.Equal(exit,human.Exit);Assert.Empty(human.StdErr);
   Assert.Contains("left       "+left+"\n",human.StdOut);Assert.Contains("right      "+right+"\n",human.StdOut);
   foreach(string[] prefix in new[]{new[]{"--json"},new[]{"--json","--no-color"},new[]{"--json","--"}})
   {
    CliResult machine=RunInCwd(dir.Root,[..prefix,left,right]);Assert.Equal(exit,machine.Exit);Assert.Empty(machine.StdErr);
    var result=Envelope(machine.StdOut).GetProperty("result");Assert.Equal(left,result.GetProperty("left").GetString());Assert.Equal(right,result.GetProperty("right").GetString());Assert.Equal(exit==0,result.GetProperty("identical").GetBoolean());
   }
  }
 }
 [Fact]
 public void ResponseFiles_CacheNormalizedPathsAndPreserveOfficialGrammar()
 {
  using var dir=new TempDir();string leaf=dir.Write("leaf.rsp","# 注释\n--json\n");string outer=dir.Write("outer.rsp",$"@\"{leaf}\" @\"{leaf}\" \"left path\" right\n");
  var root=RootCommand.Build(out GlobalOptions globals);var cache=new ResponseFileCache();
  var parsed=root.Parse([root.Name,"@"+outer],cache.Configuration);Assert.Empty(parsed.Errors);Assert.True(parsed.GetValue(globals.Json));Assert.Equal(2,cache.FileReadCount);
  Assert.Equal("left path",parsed.GetValue((System.CommandLine.Argument<string>)root.Arguments[0]));
  File.WriteAllText(leaf,"--unknown");var repeated=root.Parse([root.Name,"@"+Path.GetDirectoryName(outer)+"/./outer.rsp"],cache.Configuration);Assert.Empty(repeated.Errors);Assert.Equal(2,cache.FileReadCount);
 }
 [Fact]
 public void ResponseCyclesAndDirectories_AreUsageErrorsAndDoNotReadStdin()
 {
  using var dir=new TempDir();dir.Write("cycle.rsp","@cycle.rsp");dir.Write("a.rsp","@b.rsp");dir.Write("b.rsp","@a.rsp");Directory.CreateDirectory(Path.Combine(dir.Root,"directory.rsp"));
  foreach(string name in new[]{"cycle.rsp","a.rsp","directory.rsp"})
  {
   CliResult result=RunInCwd(dir.Root,"--json","@"+name);Assert.Equal(2,result.Exit);Assert.Empty(result.StdErr);Assert.Equal("usage",Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
  }
 }
 [Fact]
 public void ManAndCompletionNames_AreOrdinaryInputs()
 {using var dir=new TempDir();dir.Write("man","same\n");dir.Write("completion","same\n");Assert.Equal(0,RunInCwd(dir.Root,"--json","man","completion").Exit);}
 [Fact]
 public void MissingInputsAndUnknownOptions_AreStructuredInJson()
 {
  foreach(string[] args in new[]{new[]{"--json"},new[]{"--json","before.txt"},new[]{"--json","--unknown"}})
  {CliResult result=Run(args);Assert.Equal(2,result.Exit);Assert.Empty(result.StdErr);Assert.Equal("usage",Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());}
 }
 [Fact]
 public void MissingShellHasConcreteRecovery()
 {CliResult result=Run("--completion");Assert.Equal(2,result.Exit);Assert.Contains("--completion后需要shell名称",result.StdErr);}
 [Theory]
 [InlineData("--json=wat")][InlineData("--quiet=wat")][InlineData("--no-color=wat")]
 [InlineData("--ignore-space=wat")][InlineData("--ignore-case=wat")][InlineData("--collapse-space=wat")]
 public void InvalidBooleanAttachment_CannotBecomeAnInput(string option)
 {
  using var dir=new TempDir();dir.Write("wat","same\n");dir.Write("right.txt","same\n");
  CliResult result=RunInCwd(dir.Root,option,"right.txt");Assert.Equal(2,result.Exit);
  Assert.DoesNotContain("identical",result.StdOut+result.StdErr);Assert.Contains("true或false",result.StdOut+result.StdErr);
 }
 [Fact]
 public void ValidBooleanValuesAndLiteralBooleanLikeFileRemainCompatible()
 {
  using var dir=new TempDir();dir.Write("--json=wat","same\n");dir.Write("a","A\n");dir.Write("b","a\n");
  Assert.Equal(0,RunInCwd(dir.Root,"--json","--ignore-case=true","a","b").Exit);
  Assert.Equal(0,RunInCwd(dir.Root,"--json","--ignore-case","true","a","b").Exit);
  Assert.Equal(1,RunInCwd(dir.Root,"--json","--ignore-case=false","a","b").Exit);
  Assert.Equal(0,RunInCwd(dir.Root,"--json","--","--json=wat","--json=wat").Exit);
  dir.Write("wat","same\n");dir.Write("right.txt","same\n");dir.Write("response.txt","--json=wat right.txt");
  Assert.Equal(2,RunInCwd(dir.Root,"@response.txt").Exit);
  dir.Write("valid-response.txt","--json --ignore-case=true a b");Assert.Equal(0,RunInCwd(dir.Root,"@valid-response.txt").Exit);
 }

 [Theory]
 [InlineData("--verbose=wat")][InlineData("-v=wat")]
 public void ValuelessOptionAttachment_CannotBecomeAnInput(string option)
 {
  using var dir=new TempDir();dir.Write("wat","same\n");dir.Write("right.txt","same\n");dir.Write("--verbose=wat","same\n");
  CliResult result=RunInCwd(dir.Root,"--json",option,"right.txt");Assert.Equal(2,result.Exit);Assert.Equal("usage",Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
  Assert.Equal(0,RunInCwd(dir.Root,"--json","-vv","wat","right.txt").Exit);
  Assert.Equal(0,RunInCwd(dir.Root,"--json","--","--verbose=wat","--verbose=wat").Exit);
 }

 [Theory]
 [InlineData("-vv=wat")][InlineData("-vq=wat")][InlineData("-qwat")][InlineData("-vwat")]
 public void MalformedBundledOption_CannotLeakIntoPathPosition(string option)
 {
  using var dir=new TempDir();dir.Write("wat","same\n");dir.Write("right.txt","same\n");
  CliResult result=RunInCwd(dir.Root,"--json",option,"right.txt");Assert.Equal(2,result.Exit);Assert.Equal("usage",Envelope(result.StdOut).GetProperty("error").GetProperty("code").GetString());
 }
 [Fact]
 public void ValidBundledBooleanValuesRemainCompatible()
 {
  using var dir=new TempDir();dir.Write("wat","same\n");dir.Write("right.txt","same\n");
  foreach(string option in new[]{"-qfalse","-vq=false","-vqfalse","-q=true"})Assert.Equal(0,RunInCwd(dir.Root,"--json",option,"wat","right.txt").Exit);
 }

}
