using Linex;

namespace Linex.Tests;

/// <summary>工件命令和同名路径的分词（设计文档 §2.5）。纯函数，不碰控制台。</summary>
public class ArtifactArgsTests
{
    [Theory]
    [InlineData(new[] { "completion", "bash" }, true)]
    [InlineData(new[] { "man" }, true)]
    [InlineData(new[] { "-q", "completion", "zsh" }, true)]
    [InlineData(new[] { "--histogram", "man" }, true)]
    [InlineData(new[] { "--text-metrics", "man" }, true)]
    [InlineData(new[] { "--text-metrics", "./man" }, false)]
    [InlineData(new[] { "--longer-than", "10", "completion", "bash" }, true)]
    [InlineData(new[] { "--extensions", "cs", "man" }, true)]
    [InlineData(new[] { "-e", "cs", "man" }, true)]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "./man" }, false)]
    [InlineData(new[] { "./completion" }, false)]
    [InlineData(new[] { "--", "man" }, false)]
    [InlineData(new[] { "--", "completion", "bash" }, false)]
    [InlineData(new[] { "-e", "man", "note.txt" }, false)]
    [InlineData(new[] { "--extensions", "completion", "note.txt" }, false)]
    [InlineData(new[] { "--extensions=man", "note.txt" }, false)]
    [InlineData(new[] { "--longer-than", "man" }, false)]
    [InlineData(new[] { "--longer-than=10", "./man" }, false)]
    [InlineData(new[] { "-e=man", "note.txt" }, false)]
    [InlineData(new[] { "-" }, false)]
    [InlineData(new[] { "note.txt" }, false)]
    [InlineData(new[] { "MAN" }, false)]
    public void ClassifiesCommandVersusPath(string[] args, bool artifact)
    {
        Assert.Equal(artifact, ArtifactArgs.IsArtifact(args));
    }
}
