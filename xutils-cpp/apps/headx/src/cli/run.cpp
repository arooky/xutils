#include "run.hpp"
#include "../../../../libs/cli11_zh.hpp"
#include "../../../../libs/scoped_console_utf8.hpp"

#include "execute.hpp"
#include "help.hpp"
#include "options.hpp"

#include "core/exit_codes.hpp"
#include "docs/completion.hpp"
#include "docs/man_page.hpp"
#include "output/envelope.hpp"
#include "version.hpp"

#include <CLI/CLI.hpp>

#include <cstdint>
#include <iostream>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <fcntl.h>
#include <io.h>
#include <stdio.h>
#include <windows.h>
#else
#include <cstdio>
#endif

namespace headx::cli {
namespace {

std::string hex_count_error(std::string& input) {
    if (input.empty() || input.size() > 4 || input[0] < '1' || input[0] > '9') {
        return "--hex 的 N 必须是 1–4096 的十进制整数";
    }
    unsigned value = 0;
    for (unsigned char c : input) {
        if (c < '0' || c > '9') {
            return "--hex 的 N 必须是 1–4096 的十进制整数";
        }
        value = value * 10u + static_cast<unsigned>(c - '0');
    }
    if (value < 1u || value > 4096u) {
        return "--hex 的 N 必须是 1–4096 的十进制整数";
    }
    return {};
}

bool is_help_or_version(const std::string& arg) {
    return arg == "-h" || arg == "--help" || arg == "-V" || arg == "--version";
}

bool is_quiet_verbose_color(const std::string& arg) {
    if (arg == "-q" || arg == "--quiet" || arg == "--no-color" || arg == "-v" || arg == "--verbose") {
        return true;
    }
    return arg.size() >= 2 && arg[0] == '-' && arg[1] == 'v' && arg.find_first_not_of('v', 1) == std::string::npos;
}

bool is_data_flag(const std::string& arg) {
    return arg == "--json" || arg == "--preview" || arg == "--entries" || arg == "--diagnose" ||
           arg == "--chunks" || arg == "--pe" || arg == "--sections" ||
           arg == "--custom-names" || arg == "--load-commands" || arg == "--macho-links" || arg == "--pe-links" ||
           arg == "--files0-from" || arg.starts_with("--files0-from=") || arg == "--hex";
}

void write_artifact_stdout(std::string_view bytes) {
#ifdef _WIN32
    std::cout.flush();
    _setmode(_fileno(stdout), _O_BINARY);
    if (!bytes.empty()) {
        std::fwrite(bytes.data(), 1, bytes.size(), stdout);
    }
    std::fflush(stdout);
#else
    std::cout.write(bytes.data(), static_cast<std::streamsize>(bytes.size()));
    std::cout.flush();
#endif
}

// 第一个位置参数是 completion / man 时走工件命令。`--` 出现在它之前则仍是路径。
// 含 -h/-V 时交给普通解析，保持帮助和版本。成功时返回退出码；不是工件命令时返回 nullopt。
std::optional<int> try_artifact(const std::vector<std::string>& argv) {
    bool saw_data = false;
    bool saw_json = false;
    bool saw_unknown = false;
    std::size_t i = 1;
    for (; i < argv.size(); ++i) {
        const std::string& arg = argv[i];
        if (arg == "--" || is_help_or_version(arg)) {
            return std::nullopt;
        }
        if (is_quiet_verbose_color(arg)) {
            continue;
        }
        if (is_data_flag(arg)) {
            saw_data = true;
            if (arg == "--json") {
                saw_json = true;
            }
            if (arg == "--files0-from" && i + 1 < argv.size()) {
                ++i;
            } else if (arg == "--hex" && i + 1 < argv.size() && (argv[i + 1].empty() || argv[i + 1][0] != '-')) {
                ++i;
            }
            continue;
        }
        if (!arg.empty() && arg[0] == '-') {
            saw_unknown = true;
            continue;
        }
        break;
    }
    if (i >= argv.size() || (argv[i] != "man" && argv[i] != "completion")) {
        return std::nullopt;
    }
    const bool is_man = argv[i] == "man";
    std::vector<std::string> rest;
    for (std::size_t j = i + 1; j < argv.size(); ++j) {
        const std::string& arg = argv[j];
        if (arg == "--") {
            for (std::size_t k = j + 1; k < argv.size(); ++k) {
                rest.push_back(argv[k]);
            }
            break;
        }
        if (arg == "-h" || arg == "--help") {
            std::cout << (is_man ? kManHelp : kCompletionHelp);
            return core::kExitOk;
        }
        if (arg == "-V" || arg == "--version") {
            std::cout << "headx " << headx::kToolVersion << '\n';
            return core::kExitOk;
        }
        if (is_quiet_verbose_color(arg)) {
            continue;
        }
        if (arg == "--json") {
            saw_json = true;
            saw_data = true;
            continue;
        }
        if (is_data_flag(arg) || (!arg.empty() && arg[0] == '-')) {
            saw_data = true;
            if (arg == "--hex" && j + 1 < argv.size() && (argv[j + 1].empty() || argv[j + 1][0] != '-')) {
                ++j;
            }
            continue;
        }
        rest.push_back(arg);
    }
    auto fail = [](const char* message) -> std::optional<int> {
        std::cerr << "headx: " << message << "；用 headx completion --help 或 headx man --help 查看用法。\n";
        return core::kExitUsage;
    };
    if (saw_json) {
        return fail("补全脚本和手册不支持 --json");
    }
    if (saw_unknown) {
        return fail("生成补全脚本或手册时不支持该选项");
    }
    if (saw_data) {
        return fail("查看文件的选项不能用于生成补全脚本或手册");
    }
    if (is_man) {
        if (!rest.empty()) {
            return fail("man 不接受额外参数");
        }
        write_artifact_stdout(docs::man_page());
        return core::kExitOk;
    }
    if (rest.size() != 1 || (rest[0] != "bash" && rest[0] != "zsh" && rest[0] != "pwsh")) {
        return fail("completion 只接受 bash、zsh 或 pwsh");
    }
    write_artifact_stdout(docs::completion_script(rest[0]));
    return core::kExitOk;
}

output::RenderOptions render_opts(const GlobalOptions& opts) {
    output::RenderOptions r;
    r.json = opts.json;
    r.quiet = opts.quiet;
    r.no_color = opts.no_color;
    r.verbose = opts.quiet ? 0 : opts.verbose;
    return r;
}

}  // namespace

static int run_impl(int argc, char** argv) {

    GlobalOptions opts;

#ifdef _WIN32
    (void)argc;
    (void)argv;
    std::vector<std::string> argv_u8 = utf8_command_line();
    if (argv_u8.empty()) {
        std::cerr << "headx: 无法读取命令行\n";
        return core::kExitUsage;
    }
#else
    std::vector<std::string> argv_u8;
    argv_u8.reserve(static_cast<size_t>(argc));
    for (int i = 0; i < argc; ++i) {
        argv_u8.emplace_back(argv[i] != nullptr ? argv[i] : "");
    }
#endif
    if (const auto artifact = try_artifact(argv_u8)) {
        return *artifact;
    }
    for (size_t i = 1; i < argv_u8.size(); ++i) {
        if (argv_u8[i] == "--") {
            break;
        }
        if (argv_u8[i] == "--json") {
            opts.json = true;
        }
    }

    CLI::App app{std::string(kHelpDescription)};
    app.name("headx");
    xutils::use_chinese_help(app);
    app.usage("用法：headx [选项] 文件...");
    app.allow_windows_style_options(false);
    app.set_help_flag("-h,--help", "帮助");
    app.set_version_flag("-V,--version", std::string("headx ") + headx::kToolVersion, "显示版本");
    app.add_flag("--json", opts.json, "输出 JSON，便于脚本读取");
    app.add_flag("-q,--quiet", opts.quiet, "只输出文件类型");
    app.add_flag("--no-color", opts.no_color, "禁用颜色");
    app.add_flag("-v,--verbose", opts.verbose, "显示详细诊断，可叠加 -vv");
    app.add_flag("--preview", opts.preview, "显示开头至多 8 字节和文本首行预览，可能含敏感内容");
    app.add_flag("--entries", opts.entries, "列出 ZIP 内的文件名，不解压");
    app.add_flag("--diagnose", opts.diagnose, "配合 --entries 说明 ZIP 目录是否列全和受限原因");
    app.add_flag("--chunks", opts.chunks, "列出 PNG 头部之后的数据块类型和长度");
    app.add_flag("--pe", opts.pe, "列出 PE 文件的节和导入 DLL");
    app.add_flag("--sections", opts.sections, "列出 WASM 节的编号、位置和长度");
    app.add_flag("--custom-names", opts.custom_names,
                 "显示 WASM 自定义节名称，需配合 --sections");
    app.add_flag("--load-commands", opts.load_commands,
                 "列出单架构 Mach-O 的加载命令；多架构文件返回空列表");
    app.add_flag("--macho-links", opts.macho_links,
                 "列出单架构 Mach-O 的依赖库和搜索路径；多架构文件返回空列表");

    app.add_flag("--pe-links", opts.pe_links, "列出 PE 延迟加载的 DLL 和导出信息；其他格式忽略");

    std::string hex_text;
    CLI::Validator hex_count{hex_count_error, "1..4096", "HEX_N"};
    auto* hex_opt = app.add_option("--hex", hex_text, "以十六进制预览文件开头 N 字节，N 为 1–4096")
                        ->type_name("N")
                        ->multi_option_policy(CLI::MultiOptionPolicy::Throw)
                        ->check(hex_count);

    std::string files0;
    auto* list = app.add_option("--files0-from", files0, "读取 UTF-8 路径清单，每项以 NUL 结束，- 从标准输入读取")
                     ->type_name("文件|-")->multi_option_policy(CLI::MultiOptionPolicy::Throw);
    std::vector<std::string> paths;
    app.add_option("paths", paths, "文件路径")->expected(-1);

    try {
        std::vector<char*> argv_ptr;
        argv_ptr.reserve(argv_u8.size());
        for (auto& s : argv_u8) {
            argv_ptr.push_back(s.data());
        }
        app.parse(static_cast<int>(argv_ptr.size()), argv_ptr.data());
    } catch (const CLI::CallForHelp&) {
        std::cout << app.help() << kHelpFooter;
        return core::kExitOk;
    } catch (const CLI::CallForAllHelp&) {
        std::cout << app.help() << kHelpFooter;
        return core::kExitOk;
    } catch (const CLI::CallForVersion&) {
        std::cout << "headx " << headx::kToolVersion << '\n';
        return core::kExitOk;
    } catch (const CLI::ParseError& e) {
        if (opts.json) {
            output::write_error_envelope(std::cout, "usage_error", std::string(e.what()) + "；用 headx --help 查看参数和示例。");
        } else {
            std::cerr << "headx: " << xutils::argument_error(app, e) << "；用 headx --help 查看参数和示例。\n";
        }
        return core::kExitUsage;
    }

    if (hex_opt->count() > 0) {
        std::uint32_t value = 0;
        for (unsigned char c : hex_text) {
            value = value * 10u + static_cast<std::uint32_t>(c - '0');
        }
        opts.hex_bytes = value;
    }

    if (list->count()) opts.files0_from = files0;
    auto report = exec_inspect(opts, paths);
    if (report.exit_code == core::kExitUsage && opts.json && report.files.empty()) {
        output::write_error_envelope(std::cout, "usage_error",
                                     report.error ? report.error->message : "缺少路径参数");
        return report.exit_code;
    }
    output::write_inspect(std::cout, std::cerr, report, render_opts(opts));
    return report.exit_code;
}

// 在最外层统一检查所有命令的输出，包括帮助、版本和C stdio工件写入。
int run(int argc, char** argv) {
    const xutils::ScopedConsoleUtf8 console;
    const int result = run_impl(argc, argv);
    std::cout.flush();
    const bool stdout_failed = !std::cout || std::fflush(stdout) == EOF || std::ferror(stdout) != 0;
    if (stdout_failed) {
        std::cerr << "headx: 无法写入标准输出\n";
    }
    std::cerr.flush();
    const bool stderr_failed = !std::cerr || std::fflush(stderr) == EOF || std::ferror(stderr) != 0;
    return stdout_failed || stderr_failed ? core::kExitNo : result;
}

}  // namespace headx::cli
