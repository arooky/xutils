#include "run.hpp"
#include "../../../../libs/cli11_zh.hpp"
#include "../../../../libs/scoped_console_utf8.hpp"

#include "completion.hpp"
#include "execute.hpp"
#include "help.hpp"
#include "options.hpp"

#include "core/exit_codes.hpp"
#include "output/envelope.hpp"
#include "version.hpp"

#include <CLI/CLI.hpp>

#include <cstdio>
#include <iostream>
#include <memory>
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

namespace ownx::cli {
namespace {


output::RenderOptions render_opts(const GlobalOptions& opts) {
    output::RenderOptions r;
    r.json = opts.json;
    r.diagnostics = opts.diagnostics;
    r.explain = opts.explain;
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
        std::cerr << "ownx: 无法读取命令行\n";
        return core::kExitUsage;
    }
#else
    std::vector<std::string> argv_u8;
    argv_u8.reserve(static_cast<std::size_t>(argc));
    for (int i = 0; i < argc; ++i) {
        argv_u8.emplace_back(argv[i] != nullptr ? argv[i] : "");
    }
#endif
    std::vector<std::string> parse_args;
    parse_args.reserve(argv_u8.size());
    bool end_opts = false;
    bool saw_command = false;
    for (std::size_t i = 0; i < argv_u8.size(); ++i) {
        const std::string& arg = argv_u8[i];
        if (i > 0 && !end_opts && arg == "--") {
            end_opts = true;
            parse_args.push_back(arg);
            continue;
        }
        if (i > 0 && !end_opts && (arg == "--completion" || arg.rfind("--completion=", 0) == 0)) {
            std::string_view shell;
            if (i == 1 && argv_u8.size() == 3 && arg == "--completion") {
                shell = argv_u8[2];
            } else if (i == 1 && argv_u8.size() == 2 && arg != "--completion") {
                shell = std::string_view(arg).substr(std::string_view("--completion=").size());
            }
            const auto script = completion_script(shell);
            if (script.empty()) {
                std::cerr << "ownx: --completion 须独立使用，请指定 bash、zsh 或 pwsh\n";
                return core::kExitUsage;
            }
            std::cout << script;
            return core::kExitOk;
        }
        if (i > 0 && !end_opts && arg == "--explain") {
            opts.explain = true;
            continue;
        }
        if (i > 0 && !end_opts && arg == "--diagnostics") {
            opts.diagnostics = true;
            continue;
        }
        if (i > 0 && !end_opts && arg == "--json") {
            opts.json = true;
            continue;
        }
        if (i > 0 && !end_opts && !saw_command && !arg.empty() && arg[0] != '-') {
            saw_command = arg == "port" || arg == "udp" || arg == "file" || arg == "dll" ||
                          arg == "pid" || arg == "socket" || arg == "files" || arg == "maps" || arg == "service";
            if (arg == "socket") {
                opts.mode = QueryMode::Socket;
                opts.command = "socket";
            } else if (arg == "maps") {
                opts.mode = QueryMode::Maps;
                opts.command = "maps";
            } else if (arg == "files") {
                opts.mode = QueryMode::Files;
                opts.command = "files";
            }
        }
        parse_args.push_back(arg);
    }

    CLI::App app{std::string(kHelpDescription)};
    app.name("ownx");
    xutils::use_chinese_help(app);
    app.usage("用法：ownx [选项] 端口 或 ownx 子命令 [参数]");
    app.footer(std::string(kHelpFooter));
    app.require_subcommand(0, 1);
    app.allow_windows_style_options(false);
    app.set_help_flag("-h,--help", "帮助");
    app.set_version_flag("-V,--version", std::string("ownx ") + ownx::kToolVersion, "显示版本");
    app.add_flag("--explain", opts.explain, "说明依据和局限，TCP 端口按地址列出 PID 和未归属条数");
    app.add_flag("--diagnostics", opts.diagnostics, "说明已见、可见范围内未见或无法确认的原因");
    app.add_option("--completion", "独立生成静态补全脚本（bash、zsh、pwsh）");
    app.add_flag("--json", opts.json, "输出 JSON，便于脚本读取");
    app.add_flag("-q,--quiet", opts.quiet, "只输出结果本身");
    app.add_flag("--no-color", opts.no_color, "禁用颜色");
    app.add_flag("-v,--verbose", opts.verbose, "详细模式（可叠加 -vv；字段见子命令帮助）");
    app.add_option("port", opts.port_text, "TCP 端口（1–65535）");

    auto* port_cmd = app.add_subcommand("port", "查询谁在监听指定 TCP 端口（ownx <port> 的别名）");
    port_cmd->group("按资源查持有者");
    port_cmd->footer(std::string(kPortHelp));
    port_cmd->add_option("port", opts.port_text, "TCP 端口（1–65535）")->required();
    port_cmd->callback([&]() {
        opts.mode = QueryMode::Port;
        opts.command = "ownx";
    });

    auto* udp_cmd = app.add_subcommand("udp", "查询谁占用指定 UDP 端口");
    udp_cmd->group("按资源查持有者");
    udp_cmd->footer(std::string(kUdpHelp));
    udp_cmd->add_option("port", opts.port_text, "UDP 端口（1–65535）")->required();
    udp_cmd->callback([&]() {
        opts.mode = QueryMode::Udp;
        opts.command = "udp";
    });

    auto* file_cmd = app.add_subcommand("file", "查询谁占用指定文件");
    file_cmd->group("按资源查持有者");
    file_cmd->footer(std::string(kFileHelp));
    file_cmd->add_option("path", opts.path_text, "文件路径")->required();
    file_cmd->callback([&]() {
        opts.mode = QueryMode::File;
        opts.command = "file";
    });

    auto* dll_cmd = app.add_subcommand("dll", "查询哪些进程加载了指定模块");
    dll_cmd->group("按资源查持有者");
    dll_cmd->footer(std::string(kDllHelp));
    dll_cmd->add_option("name", opts.module_text, "模块文件名")->required();
    dll_cmd->callback([&]() {
        opts.mode = QueryMode::Dll;
        opts.command = "dll";
    });

    auto* pid_cmd = app.add_subcommand("pid", "查询指定进程正在 LISTEN 的 TCP 端口");
    pid_cmd->group("按进程查资源");
    pid_cmd->footer(std::string(kPidHelp));
    pid_cmd->add_option("pid", opts.pid_text, "进程 PID")->required();
    pid_cmd->callback([&]() {
        opts.mode = QueryMode::Pid;
        opts.command = "pid";
    });

    auto* socket_cmd = app.add_subcommand("socket", "查询指定进程的 TCP/UDP 端点与 TCP 状态");
    socket_cmd->group("按进程查资源");
    socket_cmd->footer(std::string(kSocketHelp));
    socket_cmd->add_option("pid", opts.pid_text, "进程 PID")->required();
    socket_cmd->callback([&]() {
        opts.mode = QueryMode::Socket;
        opts.command = "socket";
    });

    auto* files_cmd = app.add_subcommand("files", "查询指定进程当前打开的文件和目录");
    files_cmd->group("按进程查资源");
    files_cmd->footer(std::string(kFilesHelp));
    files_cmd->add_option("pid", opts.pid_text, "进程 PID")->required();
    files_cmd->callback([&]() {
        opts.mode = QueryMode::Files;
        opts.command = "files";
    });

    auto* maps_cmd = app.add_subcommand("maps", "查询指定进程的文件映射、虚拟地址区间和区域字节数");
    maps_cmd->group("按进程查资源");
    maps_cmd->footer(std::string(kMapsHelp));
    maps_cmd->add_option("pid", opts.pid_text, "进程 PID")->required();
    maps_cmd->callback([&]() {
        opts.mode = QueryMode::Maps;
        opts.command = "maps";
    });

    auto* service_cmd = app.add_subcommand("service", "查询指定服务对应的进程");
    service_cmd->group("按资源查持有者");
    service_cmd->footer(std::string(kServiceHelp));
    service_cmd->add_option("name", opts.service_text, "服务名")->required();
    service_cmd->callback([&]() {
        opts.mode = QueryMode::Service;
        opts.command = "service";
    });

    xutils::localize_subcommand_help(app);
    try {
        std::vector<char*> argv_ptr;
        argv_ptr.reserve(parse_args.size());
        for (auto& s : parse_args) {
            argv_ptr.push_back(s.data());
        }
        app.parse(static_cast<int>(argv_ptr.size()), argv_ptr.data());
    } catch (const CLI::CallForHelp&) {
        std::cout << app.help();
        return core::kExitOk;
    } catch (const CLI::CallForAllHelp&) {
        std::cout << app.help();
        return core::kExitOk;
    } catch (const CLI::CallForVersion&) {
        std::cout << "ownx " << ownx::kToolVersion << '\n';
        return core::kExitOk;
    } catch (const CLI::ParseError& e) {
        const char* cmd = opts.command.c_str();
        if (opts.json) {
            output::write_error_envelope(std::cout, cmd, "usage_error", e.what());
        } else {
            std::cerr << "ownx: 参数错误（" << xutils::argument_error(app, e) << "）。请用 ownx --help 查看用法。\n";
        }
        return core::kExitUsage;
    }

    // count 区分没有根参数与显式空字符串；二者不能都用 empty() 判断。
    if (opts.mode == QueryMode::Maps && app.get_option("port")->count() != 0) {
        if (opts.json) {
            output::write_error_envelope(std::cout, "maps", "usage_error", "maps 不接受额外位置参数");
        } else {
            std::cerr << "ownx: maps 不接受额外位置参数\n";
        }
        return core::kExitUsage;
    }

    auto report = exec_query(opts);
    if (report.exit_code == core::kExitUsage && opts.json) {
        output::write_error_envelope(std::cout, report.command, "usage_error",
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
        std::cerr << "ownx: 无法写入标准输出\n";
    }
    std::cerr.flush();
    const bool diagnostic_failed = !std::cerr;
    const bool stderr_failed = std::fflush(stderr) == EOF || std::ferror(stderr) != 0 || diagnostic_failed;
    // 既有业务错误保留；成功才由输出失败改为一般失败。不再向 stdout 补发 JSON。
    return result == core::kExitOk && (stdout_failed || stderr_failed) ? core::kExitNo : result;
}

}  // namespace ownx::cli
