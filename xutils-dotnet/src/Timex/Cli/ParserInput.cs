using System.CommandLine;
using System.CommandLine.Parsing;

namespace Timex;

/// <summary>为解析器明确提供根标识，用户 argv 即使首项同名也仍是参数。</summary>
internal static class ParserInput
{
    internal static ParseResult Parse(Command root, IEnumerable<string> arguments, ResponseFileCache responses)
        => root.Parse([root.Name, .. arguments], responses.Configuration);
}
