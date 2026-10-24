#include "run.hpp"

#include "execute.hpp"
#include "help.hpp"
#include "options.hpp"

#include "core/exit_codes.hpp"
#include "output/envelope.hpp"
#include "version.hpp"

#include <CLI/CLI.hpp>

#include <cstdint>
#include <iostream>
#include <string>
#include <vector>

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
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

void configure_stdio_utf8() {
#ifdef _WIN32
    SetConsoleOutputCP(CP_UTF8);
    SetConsoleCP(CP_UTF8);
#endif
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

int run(int argc, char** argv) {
    configure_stdio_utf8();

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
    app.allow_windows_style_options(false);
    app.set_help_flag("-h,--help", "帮助");
    app.set_version_flag("-V,--version", std::string("headx ") + headx::kToolVersion);
    app.add_flag("--json", opts.json, "机器轨 JSON 输出");
    app.add_flag("-q,--quiet", opts.quiet, "只输出结果本身");
    app.add_flag("--no-color", opts.no_color, "禁用颜色");
    app.add_flag("-v,--verbose", opts.verbose, "详细模式（可叠加 -vv）");
    app.add_flag("--entries", opts.entries, "列出 zip 中央目录文件名（只读，不解压）");
    app.add_flag("--chunks", opts.chunks, "列出 png 在 IHDR 之后的 chunk 类型与长度（只读）");
    app.add_flag("--pe", opts.pe, "列出 PE 节表与导入 DLL 名（只读摘要）");
    app.add_flag("--sections", opts.sections, "列出 wasm section 的 id、偏移与 payload 长度（只读）");
    app.add_flag("--custom-names", opts.custom_names,
                 "读取 wasm 自定义节名称（必须与 --sections 同用；只读名称）");
    app.add_flag("--load-commands", opts.load_commands,
                 "列出 thin Mach-O load command 的 cmd、偏移与 cmdsize（只读，fat 为空）");

    std::string hex_text;
    CLI::Validator hex_count{hex_count_error, "1–4096 的十进制整数", "HEX_N"};
    auto* hex_opt = app.add_option("--hex", hex_text, "预览偏移 0 起的已读原始前缀，N 为十进制整数 1–4096")
                        ->type_name("N")
                        ->multi_option_policy(CLI::MultiOptionPolicy::Throw)
                        ->check(hex_count);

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
            output::write_error_envelope(std::cout, "usage_error", e.what());
        } else {
            std::cerr << "headx: " << e.what() << '\n';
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

    auto report = exec_inspect(opts, paths);
    if (report.exit_code == core::kExitUsage && opts.json && report.files.empty()) {
        output::write_error_envelope(std::cout, "usage_error",
                                     report.error ? report.error->message : "缺少路径参数");
        return report.exit_code;
    }
    output::write_inspect(std::cout, std::cerr, report, render_opts(opts));
    return report.exit_code;
}

}  // namespace headx::cli
