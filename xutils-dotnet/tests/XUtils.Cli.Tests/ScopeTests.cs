namespace XUtils.Cli.Tests;

[CollectionDefinition("console",DisableParallelization=true)]
public sealed class ConsoleCollection;

[Collection("console")]
public class ScopeTests
{
    [Fact]
    public void Scope_RestoresEveryOriginalStreamAndKeepsItOpen()
    {
        TextReader input=Console.In;TextWriter output=Console.Out,error=Console.Error;
        var replacement=new StringReader("合成输入");var a=new StringWriter();var b=new StringWriter();
        using(var scope=new StandardStreams.StreamScope(replacement,a,b))
        {Assert.Equal("合成输入",Console.In.ReadLine());Console.Write("输出");Console.Error.Write("错误");}
        Assert.Same(input,Console.In);Assert.Same(output,Console.Out);Assert.Same(error,Console.Error);
        Assert.Equal("输出",a.ToString());Assert.Equal("错误",b.ToString());
    }

    [Fact]
    public async Task AsyncFailure_StillRestoresConsole()
    {
        TextReader input=Console.In;TextWriter output=Console.Out,error=Console.Error;
        await Assert.ThrowsAsync<InvalidOperationException>(()=>StandardStreams.RunAsync(
            async ()=>{await Task.Yield();throw new InvalidOperationException("合成失败");}));
        Assert.Same(input,Console.In);Assert.Same(output,Console.Out);Assert.Same(error,Console.Error);
    }
    private sealed class FlushFailureWriter : StringWriter
    {
        public override void Flush() => throw new IOException("合成flush失败");
    }

    [Fact]
    public void FlushFailure_DoesNotLeaveGlobalConsoleReplaced()
    {
        TextReader input=Console.In;TextWriter output=Console.Out,error=Console.Error;
        var scope=new StandardStreams.StreamScope(null,new FlushFailureWriter(),new StringWriter());
        Assert.Throws<IOException>(()=>scope.Dispose());
        Assert.Same(input,Console.In);Assert.Same(output,Console.Out);Assert.Same(error,Console.Error);
        scope.Dispose();
    }

}
