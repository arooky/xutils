using System.CommandLine;

namespace Pathx;

/// <summary>
/// 全局选项集合，便于各子命令统一读取（设计文档 §2.1）。
/// 定义与装配集中于此：Program 只负责调用，命令类只负责读值。
/// </summary>
internal sealed record GlobalOptions(
    Option<bool> Json,
    Option<bool> Quiet,
    Option<bool> Verbose,
    Option<bool> NoColor,
    Option<string> As,
    Option<bool> Zero,
    Option<bool> Read0)
{
    /// <summary>构建全局选项并挂载到根命令（conventions §1.2 保留 flag；Recursive 使其对所有子命令生效）。</summary>
    internal static GlobalOptions AttachTo(RootCommand root)
    {
        var jsonOption = new Option<bool>("--json")
        {
            Description = "机器可读输出（envelope；stdin 批处理时为 JSONL）",
            Recursive = true,
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "只输出结果本身，抑制提示性信息",
            Recursive = true,
        };
        var verboseOption = new Option<bool>("--verbose", "-v")
        {
            Description = "详细模式（词法处理说明写 stderr）",
            Recursive = true,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "禁用颜色（同时尊重 NO_COLOR 环境变量与非 TTY 检测）",
            Recursive = true,
        };
        var asOption = new Option<string>("--as")
        {
            Description = "平台风格：输入解释规则 + 输出分隔符（auto=联合解析并跟随输入；windows=强制 \\；unix=POSIX 规则并强制 /）",
            DefaultValueFactory = _ => "auto",
            HelpName = "auto|windows|unix",
            Recursive = true,
        };
        asOption.AcceptOnlyFromAmong("auto", "windows", "unix"); // 非法取值 → 解析错误 → 退出码 2（§2.1）
        var zeroOption = new Option<bool>("--zero", "-0")
        {
            Description = "人类轨输出以 NUL（\\0）结尾代替换行（与 --json 互斥；含空格/换行的路径可安全喂给 xargs -0）",
            Recursive = true,
        };
        var read0Option = new Option<bool>("--read0")
        {
            // 仅长名：低频脚本向 flag，不占用短字母空间；与输出侧 -0 构成对称命名对（§2.6）
            Description = "stdin 批处理时以 NUL（\\0）为记录终止符读取（对接 find -print0；仅路径参数为 - 时可用）",
            Recursive = true,
        };

        root.Options.Add(jsonOption);
        root.Options.Add(quietOption);
        root.Options.Add(verboseOption);
        root.Options.Add(noColorOption);
        root.Options.Add(asOption);
        root.Options.Add(zeroOption);
        root.Options.Add(read0Option);

        return new GlobalOptions(
            jsonOption, quietOption, verboseOption, noColorOption, asOption, zeroOption, read0Option);
    }
}
