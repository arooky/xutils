using System.Text;
using System.Text.Json.Serialization;

namespace Pathx;

/// <summary>人类轨的结果输出（stdout 只放结果数据，conventions §3.1）。</summary>
public interface IHumanOutput
{
    /// <summary>人类轨文本（单值或多行块）。</summary>
    string HumanValue { get; }

    /// <summary>
    /// 该结果对应的退出码：判定类命令（isabs / same）用退出码表达结果（conventions §2），
    /// 且此时 ok=true、error=null（设计文档 §2.3）。其余命令成功即 0。
    /// </summary>
    int ExitCode => ExitCodes.Ok;
}

/// <summary>normalize 的 result（JSON schema：input, normalized，设计文档 §4.2）。</summary>
public sealed record NormalizeResult(string Input, string Normalized) : IHumanOutput
{
    string IHumanOutput.HumanValue => Normalized;
}

/// <summary>absolute 的 result（JSON schema：input, base, absolute，设计文档 §4.2）。</summary>
public sealed record AbsoluteResult(string Input, string Base, string Absolute) : IHumanOutput
{
    string IHumanOutput.HumanValue => Absolute;
}

/// <summary>
/// relative 的 result（JSON schema：from, to, relative, base, fell_back_to_absolute，设计文档 §2.4/§4.2）。
/// v0.3 向后兼容扩展：未传 --base 时 Base / FellBackToAbsolute 为 null 并从 JSON 输出中省略，
/// 保证 v0.1 机器轨字节不变（消费方按字段名取值，缺失与 null 语义等价）。
/// 回退时 Relative 字段承载 to 的绝对形态，由 FellBackToAbsolute=true 显式标注。
/// </summary>
public sealed record RelativeResult(
    string From,
    string To,
    string Relative,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Base = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? FellBackToAbsolute = null) : IHumanOutput
{
    string IHumanOutput.HumanValue => Relative;
}

/// <summary>
/// split 的 result（JSON schema：input, kind, root, dir, components[], file_name, stem,
/// extension, extensions[]，设计文档 §2.2/§4.2；不适用的字段为 null）。
/// </summary>
public sealed record SplitResult(
    string Input,
    string Kind,
    string? Root,
    string? Dir,
    string[] Components,
    string? FileName,
    string? Stem,
    string? Extension,
    string[]? Extensions) : IHumanOutput
{
    /// <summary>人类轨：对齐的键值块；数组以逗号列表显示，空数组/null 值留空（§2.2）。</summary>
    string IHumanOutput.HumanValue
    {
        get
        {
            var sb = new StringBuilder();
            AppendRow(sb, "kind", Kind);
            AppendRow(sb, "root", Root);
            AppendRow(sb, "dir", Dir);
            AppendRow(sb, "components", string.Join(", ", Components));
            AppendRow(sb, "file_name", FileName);
            AppendRow(sb, "stem", Stem);
            AppendRow(sb, "extension", Extension);
            AppendRow(sb, "extensions", Extensions is null ? null : string.Join(", ", Extensions), last: true);
            return sb.ToString();
        }
    }

    private static void AppendRow(StringBuilder sb, string key, string? value, bool last = false)
    {
        sb.Append($"{key,-10} {value}".TrimEnd());
        if (!last)
        {
            sb.Append('\n');
        }
    }
}

/// <summary>isabs 的 result（JSON schema：input, absolute, kind，设计文档 §2.3/§4.2）。</summary>
public sealed record IsAbsResult(string Input, bool Absolute, string Kind) : IHumanOutput
{
    /// <summary>人类轨：true / false 单词一行。</summary>
    string IHumanOutput.HumanValue => Absolute ? "true" : "false";

    /// <summary>0 = 绝对，1 = 相对（“相对”是合法判定结果而非错误）。</summary>
    int IHumanOutput.ExitCode => Absolute ? ExitCodes.Ok : ExitCodes.ResultNo;
}

/// <summary>
/// same 的 result（JSON schema：a, b, mode, ignore_case, same, resolved_a, resolved_b，设计文档 §2.3/§4.2）。
/// ignore_case 为本次比较实际生效的大小写策略；物理模式按文件身份比较，固定为 null。
/// </summary>
public sealed record SameResult(
    string A,
    string B,
    string Mode,
    bool? IgnoreCase,
    bool Same,
    string ResolvedA,
    string ResolvedB) : IHumanOutput
{
    /// <summary>人类轨：same / different 单词一行。</summary>
    string IHumanOutput.HumanValue => Same ? "same" : "different";

    /// <summary>0 = 相同，1 = 不同（脚本可直接 pathx same a b &amp;&amp; ...）。</summary>
    int IHumanOutput.ExitCode => Same ? ExitCodes.Ok : ExitCodes.ResultNo;
}

/// <summary>resolve 的 result（JSON schema：input, resolved, mode, is_symlink，设计文档 §2.3/§4.2）。</summary>
public sealed record ResolveResult(string Input, string Resolved, string Mode, bool IsSymlink) : IHumanOutput
{
    string IHumanOutput.HumanValue => Resolved;
}

/// <summary>convert 的 result（JSON schema：input, to, converted，设计文档 §2.3/§4.2）。</summary>
public sealed record ConvertResult(string Input, string To, string Converted) : IHumanOutput
{
    string IHumanOutput.HumanValue => Converted;
}

/// <summary>
/// uri 的 result（JSON schema：input, direction, uri, path，设计文档 §2.3/§4.2）。
/// 两方向共用同一 schema，不适用字段为 null。
/// </summary>
public sealed record UriResult(string Input, string Direction, string? Uri, string? Path) : IHumanOutput
{
    string IHumanOutput.HumanValue => Uri ?? Path ?? "";
}

/// <summary>quote 的 result（JSON schema：input, shell, raw, quoted，设计文档 §2.3/§4.2）。</summary>
public sealed record QuoteResult(string Input, string Shell, bool Raw, string Quoted) : IHumanOutput
{
    string IHumanOutput.HumanValue => Quoted;
}

/// <summary>
/// basename 的 result（JSON schema：input, basename, suffix, stripped，设计文档 §2.4/§4.2）。
/// suffix / stripped 在未传 --strip 时为 null（不适用字段为 null 的既有语义）。
/// </summary>
public sealed record BasenameResult(string Input, string Basename, string? Suffix, bool? Stripped) : IHumanOutput
{
    string IHumanOutput.HumanValue => Basename;
}

/// <summary>
/// join 的 result（JSON schema：segments, result，设计文档 §2.7/§4.2，v0.5）。
/// segments 为原始输入段数组（按位置顺序，未经规范化）；result 为拼接+规范化后的路径。
/// 人类轨与 JSON 轨同源于本模型：人类轨只输出 result 值（stdout 只放结果数据）。
/// </summary>
public sealed record JoinResult(string[] Segments, string Result) : IHumanOutput
{
    string IHumanOutput.HumanValue => Result;
}

/// <summary>
/// dirname 的 result（JSON schema：input, dirname，设计文档 §2.8/§4.2，v0.6）。
/// 人类轨输出父目录路径（单一值，与 basename 对称）。
/// </summary>
public sealed record DirnameResult(string Input, string Dirname) : IHumanOutput
{
    string IHumanOutput.HumanValue => Dirname;
}

/// <summary>
/// is-under 的 result（JSON schema：input, base, or_self, is_under, resolved_input, resolved_base，设计文档 §2.8/§4.2，v0.6）。
/// 判定类命令：人类轨输出 true/false，退出码 0=是 under，1=不是 under（同 isabs/same 模式）。
/// </summary>
public sealed record IsUnderResult(
    string Input,
    string Base,
    bool OrSelf,
    bool IsUnder,
    string ResolvedInput,
    string ResolvedBase) : IHumanOutput
{
    /// <summary>人类轨：true / false 单词一行。</summary>
    string IHumanOutput.HumanValue => IsUnder ? "true" : "false";

    /// <summary>0 = 是 under，1 = 不是 under（合法判定结果而非错误）。</summary>
    int IHumanOutput.ExitCode => IsUnder ? ExitCodes.Ok : ExitCodes.ResultNo;
}

/// <summary>
/// commonpath 的 result（JSON schema：paths, common，设计文档 §2.9/§4.2，v0.7）。
/// 人类轨只输出公共路径本身；无公共目录时由 Core 抛 no_common_path，不产出本模型。
/// </summary>
public sealed record CommonPathResult(string[] Paths, string Common) : IHumanOutput
{
    string IHumanOutput.HumanValue => Common;
}

/// <summary>
/// change-extension 的 result（JSON schema：input, path，设计文档 §2.10/§4.2，v0.8）。
/// 人类轨只输出替换后的路径；与 JSON 的 path 字段同源。
/// </summary>
public sealed record ChangeExtensionResult(string Input, string Path) : IHumanOutput
{
    string IHumanOutput.HumanValue => Path;
}
