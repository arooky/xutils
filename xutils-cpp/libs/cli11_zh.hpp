#pragma once

#include <CLI/CLI.hpp>

#include <string>
#include <string_view>

namespace xutils {

// 交给 CLI11 保留选项、分组和子命令的生成逻辑。示例中的换行和缩进有含义。
inline void use_chinese_help(CLI::App& app) {
    auto formatter = app.get_formatter();
    app.option_defaults()->group("选项");
    app.group("子命令");
    formatter->enable_description_formatting(false);
    formatter->enable_footer_formatting(false);
    formatter->label("POSITIONALS", "位置参数");
    formatter->label("SUBCOMMANDS", "子命令");
    formatter->label("SUBCOMMAND", "子命令");
    formatter->label("Excludes", "互斥");
    formatter->label("Needs", "需要");
    formatter->label("REQUIRED", "必填");
    formatter->label("TEXT", "文本");
    formatter->label("INT", "整数");
    formatter->label("UINT", "非负整数");
}

// CLI11 为子命令自动复制的帮助选项会独立使用英文默认组。
inline void localize_subcommand_help(CLI::App& app) {
    for (auto* sub : app.get_subcommands({})) {
        if (auto* help = sub->get_help_ptr()) {
            help->group("选项");
        }
    }
}

// 只替换 CLI11 已知的诊断模板。未识别的原因原样保留，避免丢失参数值。
inline std::string argument_error(const CLI::App& app, const CLI::ParseError& error) {
    const std::string_view text = error.what();
    // CLI11 可能先报告缺少路径，漏掉导致解析失败的未知选项。
    if (text.ends_with(" is required")) {
        for (const auto& arg : app.remaining(true)) {
            if (arg == "--") break;
            if (arg.size() > 1 && arg.front() == '-') {
                return "无法识别参数：" + arg;
            }
        }
        if (text == "A subcommand is required") return "请提供文件路径或操作名";
        if (text == "names is required") return "请指定至少一个进程名";
        if (text == "path is required") return "请指定文件或目录路径";
    }
    constexpr std::string_view extra = "The following argument was not expected: ";
    constexpr std::string_view extras = "The following arguments were not expected: ";
    if (text.starts_with(extra)) {
        return "无法识别参数：" + std::string(text.substr(extra.size()));
    }
    if (text.starts_with(extras)) {
        return "无法识别这些参数：" + std::string(text.substr(extras.size()));
    }
    constexpr std::string_view required = " is required";
    if (text.ends_with(required)) {
        return "缺少必填参数：" + std::string(text.substr(0, text.size() - required.size()));
    }
    auto pos = text.find(": 1 required ");
    if (pos != text.npos) {
        return "请为 " + std::string(text.substr(0, pos)) + " 提供一个值";
    }
    constexpr std::string_view repeated = ": At most 1 required but received ";
    pos = text.find(repeated);
    if (pos != text.npos) {
        return std::string(text.substr(0, pos)) + " 只接受一个值，实际收到 " +
               std::string(text.substr(pos + repeated.size())) + " 个";
    }
    constexpr std::string_view excludes = " excludes ";
    pos = text.find(excludes);
    if (pos != text.npos) {
        return std::string(text.substr(0, pos)) + " 不能与 " + std::string(text.substr(pos + excludes.size())) + " 同时使用";
    }
    return std::string(text);
}

}  // namespace xutils
