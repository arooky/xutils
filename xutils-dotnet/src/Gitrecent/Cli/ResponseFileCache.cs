namespace Gitrecent;

internal sealed class ResponseFileCache() : XUtils.Cli.ResponseExpansion<GitrecentException>(
    ResponseFileInput.Open, GitrecentException.Usage)
{
    protected override bool BindLiteral(List<string> arguments, string value)
    {
        if (!value.StartsWith('@') || arguments.Count == 0 || arguments[^1] != "--staged-content")
            return false;
        arguments[^1] += "=" + value;
        return true;
    }
}
