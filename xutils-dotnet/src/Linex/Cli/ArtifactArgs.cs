namespace Linex;

/// <summary>
/// 判断原始参数里有没有工件命令。
/// 裸词 completion / man 才是命令；选项值、-- 之后的位置参数、./man 与 ./completion 都仍是统计路径。
/// </summary>
internal static class ArtifactArgs
{
    internal static bool IsArtifact(IReadOnlyList<string> args)
    {
        bool endOfOptions = false;
        bool skipValue = false;
        foreach (string token in args)
        {
            if (skipValue)
            {
                skipValue = false;
                continue;
            }

            if (!endOfOptions && token == "--")
            {
                endOfOptions = true;
                continue;
            }

            if (!endOfOptions && IsGluedValue(token))
            {
                continue;
            }

            if (!endOfOptions && IsValueOption(token))
            {
                skipValue = true;
                continue;
            }

            if (!endOfOptions && token.StartsWith('-') && token != "-")
            {
                continue;
            }

            if (endOfOptions)
            {
                return false;
            }

            return token is "completion" or "man";
        }

        return false;
    }

    private static bool IsValueOption(string token)
        => token is "--longer-than" or "--extensions" or "-e" or "--files0-from" or "--completion";

    private static bool IsGluedValue(string token)
        => token.StartsWith("--longer-than=", StringComparison.Ordinal)
           || token.StartsWith("--files0-from=", StringComparison.Ordinal)
           || token.StartsWith("--extensions=", StringComparison.Ordinal)
           || token.StartsWith("-e=", StringComparison.Ordinal)
           || token.StartsWith("--completion=", StringComparison.Ordinal);
}
