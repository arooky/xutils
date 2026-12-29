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
    internal bool Redirected { get; init; }

    /// <summary>构建全局选项并挂载到根命令（conventions §1.2 保留 flag；Recursive 使其对所有子命令生效）。</summary>
    internal static GlobalOptions AttachTo(RootCommand root)
    {
        var jsonOption = new Option<bool>("--json")
        {
            Description = "输出 JSON 结果",
            Recursive = true,
        };
        var quietOption = new Option<bool>("--quiet", "-q")
        {
            Description = "只输出结果",
            Recursive = true,
        };
        var verboseOption = new Option<bool>("--verbose", "-v")
        {
            Description = "显示路径解释过程",
            Recursive = true,
        };
        var noColorOption = new Option<bool>("--no-color")
        {
            Description = "不使用颜色",
            Recursive = true,
        };
        var asOption = new Option<string>("--as")
        {
            Description = "选择路径风格：自动识别、Windows 或 Unix",
            DefaultValueFactory = _ => "auto",
            HelpName = "auto|windows|unix",
            Recursive = true,
        };
        asOption.AcceptOnlyFromAmong("auto", "windows", "unix"); // 非法取值 → 解析错误 → 退出码 2（§2.1）
        var zeroOption = new Option<bool>("--zero", "-0")
        {
            Description = "用 NUL 分隔结果（不与 --json 同用）",
            Recursive = true,
        };
        var read0Option = new Option<bool>("--read0")
        {
            // 仅长名：低频脚本向 flag，不占用短字母空间；与输出侧 -0 构成对称命名对（§2.6）
            Description = "路径参数为 - 时读取 UTF-8 清单。末项缺 NUL 仍接受，请先检查原始清单",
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
