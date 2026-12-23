namespace Gitwhy;

internal sealed class ResponseFileCache() : XUtils.Cli.ResponseExpansion<GitwhyException>(
    ResponseFileInput.Open, GitwhyException.Usage)
{
    protected override bool StopAtSeparator => true;

    internal string[] ExpandArguments(IEnumerable<string> arguments, List<string> errors)
    {
        var values = new List<string>();
        bool literal = false;
        foreach (string argument in arguments)
        {
            if (!literal && argument.Length > 1 && argument[0] == '@')
            {
                if (!Replace(argument[1..], out var replacement, out string? error))
                    errors.Add(error ?? "无法读取响应文件。");
                else foreach (string item in replacement!) { values.Add(item); if (item == "--") literal = true; }
            }
            else { values.Add(argument); if (argument == "--") literal = true; }
        }
        return values.ToArray();
    }
}
