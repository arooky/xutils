using System.CommandLine;
using Timex;

namespace Timex.Tests;

public class CommandBindingTests
{
    [Theory]
    [InlineData("--timeout", "1s", "1s")]
    [InlineData("--timeout=1s", "1s")]
    [InlineData("--timeout:1s", "1s")]
    [InlineData("--runs", "2", "2")]
    [InlineData("-vv", "--timeout", "1s", "1s")]
    public void EqualOptionValue_DoesNotBecomeAnExtraCommandArgument(params string[] prefix)
    {
        string[] args = [.. prefix, "--child=value", "中文 空格", "--runs", "2"];
        var responses = new ResponseFileCache();
        var root = RootCommand.Build(args, [], responses, out _);
        var parsed = ParserInput.Parse(root, args, responses);
        responses.Freeze();
        var command = (Argument<string[]>)root.Arguments.Single();
        Assert.Equal(new[] { prefix[^1], "--child=value", "中文 空格", "--runs", "2" },
            CommandBinding.Restore(args, parsed, command, responses));
    }

    [Fact]
    public void ResponseOrigin_UsesBoundArgumentsAndDoesNotReopenDeletedFile()
    {
        string temporary = Directory.CreateTempSubdirectory("timex-response-").FullName;
        try
        {
            string file = Path.Combine(temporary, "命令 文件.rsp");
            File.WriteAllText(file, "1s\n--child=value\n\"中文 空格\"\n");
            string[] args = ["--timeout", "1s", "@" + file];
            var responses = new ResponseFileCache();
            var root = RootCommand.Build(args, [], responses, out _);
            var parsed = ParserInput.Parse(root, args, responses);
            Assert.Empty(parsed.Errors);
            responses.Freeze();
            Assert.Equal(1, responses.FileReadCount);
            File.Delete(file);
            Assert.Equal(new[] { "1s", "--child=value", "中文 空格" },
                CommandBinding.Restore(args, parsed, (Argument<string[]>)root.Arguments.Single(), responses));
            Assert.Equal(1, responses.FileReadCount);
        }
        finally { Directory.Delete(temporary, recursive: true); }
    }

    [Fact]
    public void OptionResponseBeforePhysicalCommand_IsReadOnlyOnceEvenDuringSourceLookup()
    {
        string temporary = Directory.CreateTempSubdirectory("timex-response-options-").FullName;
        try
        {
            string file = Path.Combine(temporary, "前置选项.rsp");
            File.WriteAllText(file, "--timeout 1s\n");
            string[] args = ["@" + file, "1s", "--child=value", "中文 空格"];
            var responses = new ResponseFileCache();
            var root = RootCommand.Build(args, [], responses, out _);
            var parsed = ParserInput.Parse(root, args, responses);
            Assert.Empty(parsed.Errors);
            responses.Freeze();
            File.Delete(file);
            Assert.Equal(new[] { "1s", "--child=value", "中文 空格" },
                CommandBinding.Restore(args, parsed, (Argument<string[]>)root.Arguments.Single(), responses));
            Assert.Equal(1, responses.FileReadCount);
        }
        finally { Directory.Delete(temporary, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirstUserArgumentMatchingRootName_IsKeptWithImplicitDualOwnership(bool leadingOption)
    {
        var responses = new ResponseFileCache();
        var root = RootCommand.Build([], [], responses, out _);
        string[] args = [.. leadingOption ? new[] { "--no-color" } : [], root.Name,
            "--child=value", "中文 空格", "--runs", "2"];
        var parsed = ParserInput.Parse(root, args, responses);
        responses.Freeze();
        Assert.Empty(parsed.Errors);
        var command = (Argument<string[]>)root.Arguments.Single();
        Assert.Equal(root.Name, parsed.GetResult(command)!.Tokens[0].Value);
        Assert.Equal(2, parsed.GetValue((Option<int>)root.Options.Single(option => option.Name == "--runs")));
        Assert.Equal(new[] { root.Name, "--child=value", "中文 空格", "--runs", "2" },
            CommandBinding.Restore(args, parsed, command, responses));
    }

    [Fact]
    public void ResponseFirstCommandMatchingRootName_IsKeptWithoutReopening()
    {
        string temporary = Directory.CreateTempSubdirectory("timex-response-root-").FullName;
        try
        {
            var responses = new ResponseFileCache();
            var root = RootCommand.Build([], [], responses, out _);
            string file = Path.Combine(temporary, "同名命令.rsp");
            File.WriteAllText(file, root.Name + "\n--child=value\n\"中文 空格\"\n");
            string[] args = ["@" + file];
            var parsed = ParserInput.Parse(root, args, responses);
            responses.Freeze();
            File.Delete(file);
            Assert.Empty(parsed.Errors);
            Assert.Equal(new[] { root.Name, "--child=value", "中文 空格" },
                CommandBinding.Restore(args, parsed, (Argument<string[]>)root.Arguments.Single(), responses));
            Assert.Equal(1, responses.FileReadCount);
        }
        finally { Directory.Delete(temporary, recursive: true); }
    }
}
