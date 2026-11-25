using System.CommandLine;
using System.CommandLine.Parsing;

namespace Timex;

/// <summary>复用SCL响应文件规则，只缓存本次解析实际读取的替换结果，绑定定位不得再次读文件。</summary>
internal sealed class ResponseFileCache
{
    private sealed record Replacement(bool Success, IReadOnlyList<string>? Tokens, string? Error);
    private readonly Dictionary<string, Replacement> _replacements = new(StringComparer.Ordinal);
    private readonly TryReplaceToken _original;
    private bool _frozen;

    internal ParserConfiguration Configuration { get; }
    internal int FileReadCount { get; private set; }

    internal ResponseFileCache()
    {
        Configuration = new ParserConfiguration();
        _original = Configuration.ResponseFileTokenReplacer!;
        Configuration.ResponseFileTokenReplacer = Replace;
    }

    internal void Freeze() => _frozen = true;

    private bool Replace(string token, out IReadOnlyList<string>? replacements, out string? error)
    {
        if (!_replacements.TryGetValue(token, out Replacement? entry))
        {
            if (_frozen) throw TimexException.UsageError("无法定位原命令参数；请将被测命令放在 -- 后。");
            bool success = _original(token, out IReadOnlyList<string>? result, out string? reason);
            FileReadCount++;
            entry = new Replacement(success, result?.ToArray(), reason);
            _replacements.Add(token, entry);
        }
        replacements = entry.Tokens;
        error = entry.Error;
        return entry.Success;
    }
}
