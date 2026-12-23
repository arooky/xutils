namespace Newerx;

internal sealed class ResponseFileCache() : XUtils.Cli.ResponseExpansion<NewerxException>(
    ResponseFileInput.Open, NewerxException.Usage)
{
    private bool frozen;
    protected override bool IsFrozen => frozen;
    internal void Freeze() => frozen = true;

    internal IEnumerable<string> Expand(IEnumerable<string> arguments)
    {
        // 原解析已完整展开每个顶层替换。这里只重放成功的结果，不重读也不再次扣费。
        foreach (string argument in arguments)
        {
            if (argument.Length > 1 && argument[0] == '@' && CachedTokens(argument[1..]) is { } tokens)
                foreach (string token in tokens) yield return token;
            else yield return argument;
        }
    }
}
