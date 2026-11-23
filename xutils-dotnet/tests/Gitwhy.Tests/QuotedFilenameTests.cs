namespace Gitwhy.Tests;
public class QuotedFilenameTests
{
    [Theory]
    [InlineData("\"a\\\\b.txt\"", "a\\b.txt")]
    [InlineData("\"a\\\"b.txt\"", "a\"b.txt")]
    [InlineData("\"a\\tb.txt\"", "a\tb.txt")]
    [InlineData("\"a\\nb.txt\"", "a\nb.txt")]
    [InlineData("\"\\344\\270\\255\\346\\226\\207.txt\"", "中文.txt")]
    public void Lines_DecodesGitQuotedFilename(string encoded,string expected)
    {
        string text=new string('a',40)+" 1 1 1\nauthor A\nauthor-mail <a@x>\nauthor-time 0\nauthor-tz +0000\nsummary s\nfilename "+encoded+"\n\tSOURCE-LINE-MUST-NOT-ECHO\n";
        Assert.Equal(expected,Assert.Single(GitBlameParser.ParseLines(text)).OriginalPath);
    }

    [Theory]
    [InlineData("\"unterminated")]
    [InlineData("\"bad\\q\"")]
    [InlineData("\"bad\\777\"")]
    [InlineData("\"bad\\377\"")]
    public void Lines_InvalidGitPathQuote_DoesNotReturnPartialPath(string encoded)
    {
        string text=new string('a',40)+" 1 1 1\nfilename "+encoded+"\n\tbody\n";
        var error=Assert.Throws<GitwhyException>(()=>GitBlameParser.ParseLines(text));
        Assert.Equal("git_failed",error.Code);
        Assert.DoesNotContain(encoded,error.Message);
    }
}
