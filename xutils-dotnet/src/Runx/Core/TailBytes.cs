using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;

namespace Runx;

/// <summary>
/// <c>--tail-bytes</c> 取值（纯函数）。只接受十进制整数 1..1048576。
/// 缺值与重复由调用方或解析器映射为退出码 2；空值、非法与越界为退出码 3。
/// </summary>
internal static class TailBytes
{
    internal const int Min = 1;
    internal const int Max = 1_048_576;

    /// <summary>
    /// 读取显式 <c>--tail-bytes</c>。未出现时返回 null。
    /// 重复指定或没有 token 时抛出用法错误（退出码 2）。值本身非法时抛出 <c>invalid_tail_bytes</c>。
    /// </summary>
    internal static int? Read(ParseResult parseResult, Option<string?> option)
    {
        if (parseResult.GetResult(option) is not OptionResult result || result.Implicit || result.IdentifierTokenCount == 0)
        {
            return null;
        }

        if (result.IdentifierTokenCount != 1 || result.Tokens.Count != 1)
        {
            throw RunxException.Usage("--tail-bytes 只能指定一次，且必须带一个十进制整数");
        }

        return Parse(result.Tokens[0].Value);
    }

    /// <summary>解析一个 token。仅 ASCII 数字；允许前导零；数值必须落在闭区间内。</summary>
    internal static int Parse(string token)
    {
        if (!TryParse(token, out int value))
        {
            throw RunxException.InvalidTailBytes(token);
        }

        return value;
    }

    internal static bool TryParse(string token, out int value)
    {
        value = 0;
        if (token.Length == 0)
        {
            return false;
        }

        for (int i = 0; i < token.Length; i++)
        {
            if (token[i] is < '0' or > '9')
            {
                return false;
            }
        }

        if (!long.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed))
        {
            return false;
        }

        if (parsed < Min || parsed > Max)
        {
            return false;
        }

        value = (int)parsed;
        return true;
    }
}
