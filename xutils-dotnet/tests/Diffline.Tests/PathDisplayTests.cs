using System.Text.Json;
using XUtils.Cli;

namespace Diffline.Tests;

public partial class CliTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Summary_EscapesBothPathsBeforeAddingColor(bool color)
    {
        const string left = "中文😀\n\r\t\e[31m\u007f\u0085\u2028\u2029\u202e";
        const string right = @"中文😀\n\r\t\x1b[31m\x7f\x85\u2028\u2029\u202e";
        var report = new DiffReport(left, right, true, 0, 0, 0, null, []);
        string text = report.ToHumanBlock(color, verbose: false).ToString();
        string Label(string field) => color ? $"\e[36m{field.PadRight(10)}\e[0m" : field.PadRight(10);
        Assert.Contains(Label("left") + " " + right + "\n", text);
        Assert.Contains(Label("right") + @" 中文😀\\n\\r\\t\\x1b[31m\\x7f\\x85\\u2028\\u2029\\u202e" + "\n", text);
        Assert.Equal(6, text.Count(c => c == '\n'));
        Assert.Equal(color ? 12 : 0, text.Count(c => c == '\e'));
    }

    [Fact]
    public void DisplayText_ProtectsAllDirectionControlsAndKeepsQuotedJsonReadable()
    {
        const string controls = "\u061c\u200e\u200f\u202a\u202b\u202c\u202d\u202e\u2066\u2067\u2068\u2069";
        const string plain = "路径/组合e\u0301/中文😀";
        Assert.Same(plain, DisplayText.Escape(plain));
        foreach (char c in controls)
            Assert.Equal($"\\u{(int)c:x4}", DisplayText.Escape(c.ToString()));
        string quoted = "\"\\\\n\\n" + controls + plain + "\"";
        string protectedText = DisplayText.EscapeJsonControls(quoted);
        Assert.DoesNotContain(protectedText, c => controls.Contains(c));
        Assert.Equal("\\n\n" + controls + plain, JsonSerializer.Deserialize<string>(protectedText));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnusualFileName_OnlyChangesTheHumanDisplay(bool onRight)
    {
        using var dir = new TempDir();
        string name = OperatingSystem.IsWindows() ? "中文\u202e.txt" : "中文\n\t\e\\n\u202e.txt";
        string escaped = OperatingSystem.IsWindows() ? @"中文\u202e.txt" : @"中文\n\t\x1b\\n\u202e.txt";
        dir.Write(name, "相同\n甲\n");
        dir.Write("other", "相同\n乙\n");
        string left = onRight ? "other" : name;
        string right = onRight ? name : "other";
        var human = RunInCwd(dir.Root, "--no-color", "-v", left, right);
        Assert.Equal(1, human.Exit);
        Assert.Empty(human.StdErr);
        Assert.Contains((onRight ? "right      " : "left       ") + escaped + "\n", human.StdOut);
        Assert.StartsWith("change left=2 right=2\n", human.StdOut);
        Assert.Equal(8, human.StdOut.Count(c => c == '\n'));
        Assert.Equal("0 0 1 2\n", RunInCwd(dir.Root, "-q", left, right).StdOut);

        var json = RunInCwd(dir.Root, "--json", left, right);
        Assert.Equal(1, json.Exit);
        var result = Envelope(json.StdOut).GetProperty("result");
        Assert.Equal(left, result.GetProperty("left").GetString());
        Assert.Equal(right, result.GetProperty("right").GetString());
        Assert.Equal(2, result.GetProperty("first_line").GetInt32());
        var hunk = Assert.Single(result.GetProperty("hunks").EnumerateArray());
        Assert.Equal(2, hunk.GetProperty("left_start").GetInt32());
        Assert.Equal(2, hunk.GetProperty("right_start").GetInt32());

        var missing = RunInCwd(dir.Root, "--no-color", name + ".missing", "other");
        Assert.Equal(4, missing.Exit);
        Assert.Empty(missing.StdOut);
        Assert.Contains(escaped + ".missing", missing.StdErr);
        Assert.Equal(2, missing.StdErr.Count(c => c == '\n'));
        var error = RunInCwd(dir.Root, "--json", name + ".missing", "other");
        Assert.Contains(name + ".missing", Envelope(error.StdOut).GetProperty("error").GetProperty("message").GetString());
    }
}
