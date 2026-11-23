namespace XUtils.Cli.Tests;

public class UnicodeConsoleReaderTests
{
    [Fact]
    public void ShortReads_PreserveUnicodeAndLineFraming()
    {
        string input="中文😀/目录\r\n第二条\n末条";int position=0;
        using var reader=new StandardStreams.UnicodeConsoleReader(target =>
        {
            int count=Math.Min(1,input.Length-position);
            input.AsSpan(position,count).CopyTo(target);position+=count;return count;
        });
        Assert.Equal("中文😀/目录",reader.ReadLine());Assert.Equal("第二条",reader.ReadLine());
        Assert.Equal("末条",reader.ReadLine());Assert.Null(reader.ReadLine());
    }

    [Fact]
    public void NullRecords_AreNotLineSplit()
    {
        string input="中文\0a\nb\0";int position=0;
        using var reader=new StandardStreams.UnicodeConsoleReader(target =>
        {
            int count=Math.Min(target.Length,input.Length-position);
            input.AsSpan(position,count).CopyTo(target);position+=count;return count;
        });
        Assert.Equal(input,reader.ReadToEnd());
    }

    [Fact]
    public void ConsoleCtrlZAtLineStart_IsEndOfInput()
    {
        int calls=0;using var reader=new StandardStreams.UnicodeConsoleReader(target =>
        {calls++;target[0]='\u001A';target[1]='\r';target[2]='\n';return 3;});
        Assert.Equal(-1,reader.Read());Assert.Equal(-1,reader.Peek());Assert.Equal(1,calls);
    }

    [Fact]
    public void ReadFailure_IsNotTurnedIntoEof()
    {
        var error=new IOException("合成读取错误");using var reader=new StandardStreams.UnicodeConsoleReader(_ =>throw error);
        Assert.Same(error,Assert.Throws<IOException>(()=>reader.Read()));
    }
    [Fact]
    public void CtrlZInsideDataAtReadBoundary_IsNotEof()
    {
        string input="a\u001Ab";int position=0;
        using var reader=new StandardStreams.UnicodeConsoleReader(target=>
        {if(position==input.Length)return 0;target[0]=input[position++];return 1;});
        Assert.Equal(input,reader.ReadToEnd());
    }

}
