#include "run.hpp"
#include "../../../../libs/cli11_zh.hpp"
#include "../../../../libs/scoped_console_utf8.hpp"

#include "execute.hpp"
#include "help.hpp"
#include "options.hpp"

#include "core/exit_codes.hpp"
#include "output/envelope.hpp"
#include "version.hpp"

#include <CLI/CLI.hpp>

#include <cstdio>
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

namespace pidofx::cli {
namespace {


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
        std::cerr << "pidofx: 无法读取命令行\n";
        return core::kExitUsage;
    }
#else
    std::vector<std::string> argv_u8;
    argv_u8.reserve(static_cast<std::size_t>(argc));
    for (int i = 0; i < argc; ++i) {
        argv_u8.emplace_back(argv[i] != nullptr ? argv[i] : "");
    }
#endif
    for (std::size_t i = 1; i < argv_u8.size(); ++i) {
        if (argv_u8[i] == "--") {
            break;
        }
        if (argv_u8[i] == "--json") {
            opts.json = true;
        }
    }

    CLI::App app{std::string(kHelpDescription)};
    app.name("pidofx");
    xutils::use_chinese_help(app);
    app.usage("用法：pidofx [选项] 进程名...");
    app.allow_windows_style_options(false);
    app.set_help_flag("-h,--help", "帮助");
    app.set_version_flag("-V,--version", std::string("pidofx ") + pidofx::kToolVersion, "显示版本");
    app.add_flag("--json", opts.json, "输出 JSON，便于脚本读取");
    app.add_flag("-q,--quiet", opts.quiet, "只输出结果本身");
    app.add_flag("--no-color", opts.no_color, "禁用颜色");
    app.add_flag("-v,--verbose", opts.verbose, "详细模式：附进程名（可叠加 -vv）");
    app.add_flag("--command-line", opts.command_line, "同时按其他进程的命令行子串匹配，不回显原文")->disable_flag_override();
    app.add_flag("--show-command-line", opts.show_command_line, "输出命中进程的命令行，可能包含私密参数")->disable_flag_override();
    app.add_flag("--parent", opts.parent, "每个命中附带 ppid，不组树");
    app.add_flag("--diagnostics", opts.diagnostics, "配合 --parent，显示父进程号读取状态");
    app.add_flag("--paths", opts.paths, "每个命中附带可执行路径");
    app.add_flag("--started", opts.started, "每个命中附带启动时刻（UTC RFC3339）");
    app.add_flag("--memory", opts.memory, "每个命中附带 RSS 字节");
    app.add_option("names", opts.names, "进程名（可多个，并集匹配）")->required();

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
        std::cout << "pidofx " << pidofx::kToolVersion << '\n';
        return core::kExitOk;
    } catch (const CLI::ParseError& e) {
        if (opts.json) {
            output::write_error_envelope(std::cout, "usage_error", e.what());
        } else {
            std::cerr << "pidofx: 参数错误，请检查选项及进程名（" << xutils::argument_error(app, e) << "）。请用 pidofx --help 查看用法。\n";
        }
        return core::kExitUsage;
    }

    auto report = exec_query(opts);
    if (report.exit_code == core::kExitUsage && opts.json) {
        output::write_error_envelope(std::cout, "usage_error",
                                     report.error ? report.error->message : "用法错误");
        return report.exit_code;
    }
    output::write_query(std::cout, std::cerr, report, render_opts(opts));
    return report.exit_code;
}

int run(int argc, char** argv) {
    const xutils::ScopedConsoleUtf8 console;
    const int result = run_impl(argc, argv);
    std::cout.flush();
    const bool output_failed = !std::cout;
    const bool stdout_failed = std::fflush(stdout) == EOF || std::ferror(stdout) != 0 || output_failed;
    if (stdout_failed) {
        std::cerr << "pidofx: 无法写入标准输出\n";
    }
    std::cerr.flush();
    const bool diagnostic_failed = !std::cerr;
    const bool stderr_failed = std::fflush(stderr) == EOF || std::ferror(stderr) != 0 || diagnostic_failed;
    // 既有业务错误保留；成功才由输出失败改为一般失败。不再向 stdout 补发 JSON。
    return result == core::kExitOk && (stdout_failed || stderr_failed) ? core::kExitNo : result;
}

}  // namespace pidofx::cli
