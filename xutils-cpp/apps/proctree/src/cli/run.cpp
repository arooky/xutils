#include "run.hpp"
#include "../../../../libs/cli11_zh.hpp"
#include "../../../../libs/scoped_console_utf8.hpp"

#include "execute.hpp"
#include "help.hpp"
#include "completion.hpp"
#include "manual.hpp"
#include "options.hpp"
#include "watch.hpp"

#include "core/dot.hpp"
#include "core/duration.hpp"
#include "core/exit_codes.hpp"
#include "core/show.hpp"
#include "output/envelope.hpp"
#include "version.hpp"

#include <CLI/CLI.hpp>

#include <atomic>
#include <cstdio>
#include <iostream>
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
#include <windows.h>
#include <fcntl.h>
#include <io.h>
#endif

#ifndef _WIN32
#include <csignal>
#endif

namespace proctree::cli {
namespace {

std::atomic<bool> g_stop{false};

#ifdef _WIN32
BOOL WINAPI console_ctrl(DWORD type) {
    if (type == CTRL_C_EVENT || type == CTRL_BREAK_EVENT || type == CTRL_CLOSE_EVENT) {
        g_stop.store(true);
        return TRUE;
    }
    return FALSE;
}
#else
void on_signal(int) {
    g_stop.store(true);
}
#endif

void install_stop_handler() {
#ifdef _WIN32
    SetConsoleCtrlHandler(console_ctrl, TRUE);
#else
    struct sigaction sa {};
    sa.sa_handler = on_signal;
    sigemptyset(&sa.sa_mask);
    sa.sa_flags = 0;
    sigaction(SIGINT, &sa, nullptr);
    sigaction(SIGTERM, &sa, nullptr);
#endif
}


output::RenderOptions render_opts(const GlobalOptions& opts) {
    output::RenderOptions r;
    r.json = opts.json;
    r.quiet = opts.quiet;
    r.no_color = opts.no_color;
    r.verbose = opts.quiet ? 0 : opts.verbose;
    r.show = opts.show;
    r.format = opts.format;
    r.jsonl = opts.json && opts.watch;
    return r;
}

void fail_usage(bool json, bool compact, std::string_view message) {
    if (json) {
        output::write_error_envelope(std::cout, "usage_error", message, compact);
    } else {
        std::cerr << "proctree: " << message << '\n';
    }
}

void fail_invalid(bool json, bool compact, std::string_view message) {
    if (json) {
        output::write_error_envelope(std::cout, "invalid_input", message, compact);
    } else {
        std::cerr << "proctree: " << message << '\n';
    }
}

bool takes_value(std::string_view option) {
    return option == "--pid" || option == "--name" || option == "--depth" ||
           option == "--show" || option == "--format" || option == "--interval" ||
           option == "--timeout";
}

std::optional<int> artifact_command(const std::vector<std::string>& args) {
    bool found = false;
    for (std::size_t i = 1; i < args.size(); ++i) {
        if (args[i] == "--") break;
        if (takes_value(args[i])) { ++i; continue; }
        if (args[i] == "--man" || args[i] == "--completion" ||
            args[i].starts_with("--completion=") || args[i].starts_with("--man=")) {
            found = true;
            break;
        }
    }
    if (!found) return std::nullopt;
    std::string text;
    if (args.size() == 2 && args[1] == "--man") {
        text = manual();
    } else if (args.size() == 3 && args[1] == "--completion") {
        text = completion(args[2]);
    } else if (args.size() == 2 && args[1].starts_with("--completion=")) {
        text = completion(std::string_view(args[1]).substr(13));
    }
    if (text.empty()) {
        std::cerr << "proctree: 请独立使用 --man 或 --completion bash|zsh|pwsh\n";
        return core::kExitUsage;
    }
#ifdef _WIN32
    std::cout.flush();
    if (_setmode(_fileno(stdout), _O_BINARY) == -1) {
        std::cerr << "proctree: 无法设置脚本输出模式\n";
        return core::kExitNo;
    }
#endif
    std::cout.write(text.data(), static_cast<std::streamsize>(text.size()));
    return core::kExitOk;
}

}  // namespace

static int run_impl(int argc, char** argv) {

    GlobalOptions opts;

#ifdef _WIN32
    (void)argc;
    (void)argv;
    std::vector<std::string> argv_u8 = utf8_command_line();
    if (argv_u8.empty()) {
        std::cerr << "proctree: 无法读取命令行\n";
        return core::kExitUsage;
    }
#else
    std::vector<std::string> argv_u8;
    argv_u8.reserve(static_cast<std::size_t>(argc));
    for (int i = 0; i < argc; ++i) {
        argv_u8.emplace_back(argv[i] != nullptr ? argv[i] : "");
    }
#endif
    if (const auto artifact = artifact_command(argv_u8)) return *artifact;
    for (std::size_t i = 1; i < argv_u8.size(); ++i) {
        if (argv_u8[i] == "--") {
            break;
        }
        if (argv_u8[i] == "--json") {
            opts.json = true;
        }
    }

    CLI::App app{std::string(kHelpDescription)};
    app.name("proctree");
    xutils::use_chinese_help(app);
    app.usage("用法：proctree [选项]");
    app.allow_windows_style_options(false);
    app.set_help_flag("-h,--help", "用法与常见任务");
    app.set_version_flag("-V,--version", std::string("proctree ") + proctree::kToolVersion, "显示版本");
    app.add_flag("--json", opts.json, "默认只列进程关系，监控时每个快照一行");
    app.add_flag("--minimal", opts.minimal, "显式选择默认的精简 JSON")->disable_flag_override();
    app.add_flag("--full", opts.full, "仅与 --json 同用，采集全部详情并附图，Linux 包括可读命令行")->disable_flag_override();
    app.add_flag("--diagnostics", opts.diagnostics, "说明各节点的详情字段状态，文本写入标准错误");
    app.add_flag("-q,--quiet", opts.quiet, "文本输出仅列 PID，每行一个");
    app.add_flag("--no-color", opts.no_color, "禁用颜色");
    app.add_flag("-v,--verbose", opts.verbose, "附加进程路径；-vv 另输出诊断");

    std::uint32_t pid = 0;
    std::string name;
    int depth = 0;
    auto* pid_opt = app.add_option("--pid", pid, "以该进程为根展示子树");
    auto* name_opt = app.add_option("--name", name, "按进程名匹配（每个命中各成一棵）");
    auto* depth_opt = app.add_option("--depth", depth, "从展示根起的最大层数（0 只打印根）");
    app.add_flag("--ancestors", opts.ancestors, "从目标沿父进程走到森林根（须配 --pid 或 --name）");
    std::string show_spec;
    auto* show_opt = app.add_option("--show", show_spec, "附加字段：path,memory,user（逗号分隔）");
    std::string format_spec;
    auto* format_opt = app.add_option("--format", format_spec, "输出格式：dot 为 Graphviz；缺省为树");
    auto* watch_opt = app.add_flag("--watch", opts.watch, "定时刷新进程树快照");
    auto* once_opt = app.add_flag("--once", opts.once, "采集一次后退出（与 --watch 同用）");
    std::string interval_s = "1s";
    auto* interval_opt = app.add_option("--interval", interval_s, "刷新间隔（缺省 1s）");
    std::string timeout_s;
    auto* timeout_opt = app.add_option("--timeout", timeout_s, "一次采集的等待上限（与 --watch --once 同用）");
    bool man_help = false;
    std::string completion_help;
    app.add_flag("--man", man_help, "输出完整 roff 手册（独立使用）");
    app.add_option("--completion", completion_help, "生成 bash|zsh|pwsh 补全脚本（独立使用）");
    for (const char* option : {"--pid", "--name", "--ancestors", "--depth", "--show", "--format"}) {
        app.get_option(option)->group("查询");
    }
    for (const char* option : {"--watch", "--once", "--interval", "--timeout"}) {
        app.get_option(option)->group("监控");
    }
    pid_opt->excludes(name_opt);
    name_opt->excludes(pid_opt);
    depth_opt->check(CLI::NonNegativeNumber);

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
        std::cout << "proctree " << proctree::kToolVersion << '\n';
        return core::kExitOk;
    } catch (const CLI::ParseError& e) {
        if (opts.json) {
            output::write_error_envelope(std::cout, "usage_error", e.what());
        } else {
            std::cerr << "proctree: 参数错误（" << xutils::argument_error(app, e) << "）。请用 proctree --help 查看用法。\n";
        }
        return core::kExitUsage;
    }

    if (pid_opt->count() > 0) {
        opts.pid = pid;
    }
    if (name_opt->count() > 0) {
        opts.name = name;
    }
    if (depth_opt->count() > 0) {
        opts.depth = depth;
    }
    if (show_opt->count() > 0) {
        const auto parsed = core::parse_show(show_spec);
        if (!parsed.ok) {
            if (opts.json) {
                output::write_error_envelope(std::cout, "usage_error", parsed.error);
            } else {
                std::cerr << "proctree: " << parsed.error << '\n';
            }
            return core::kExitUsage;
        }
        opts.show = parsed.columns;
    }
    if (format_opt->count() > 0) {
        const auto parsed = core::parse_format(format_spec);
        if (!parsed.ok) {
            if (opts.json) {
                output::write_error_envelope(std::cout, "usage_error", parsed.error);
            } else {
                std::cerr << "proctree: " << parsed.error << '\n';
            }
            return core::kExitUsage;
        }
        opts.format = parsed.format;
    }

    const bool compact_json = opts.json && opts.watch;
    if (opts.full && (!opts.json || opts.minimal)) {
        fail_usage(opts.json, compact_json, "--full 需要 --json 且不能与 --minimal 同用");
        return core::kExitUsage;
    }
    if (opts.minimal && !opts.json) {
        fail_usage(false, false, "--minimal 必须与 --json 一起使用");
        return core::kExitUsage;
    }
    if (once_opt->count() > 0 && watch_opt->count() == 0) {
        fail_usage(opts.json, compact_json, "--once 必须与 --watch 一起使用");
        return core::kExitUsage;
    }
    if (interval_opt->count() > 0 && watch_opt->count() == 0) {
        fail_usage(opts.json, compact_json, "--interval 必须与 --watch 一起使用");
        return core::kExitUsage;
    }
    if (timeout_opt->count() > 0 && once_opt->count() == 0) {
        fail_usage(opts.json, compact_json, "--timeout 只能与 --once 联用");
        return core::kExitUsage;
    }

    const auto render = render_opts(opts);
    if (opts.watch) {
        opts.interval_text = interval_s;
        const auto parsed_interval = core::parse_duration(interval_s);
        if (!parsed_interval.value) {
            fail_invalid(opts.json, compact_json, parsed_interval.error);
            return core::kExitInvalid;
        }
        if (parsed_interval.value->count() <= 0) {
            fail_invalid(opts.json, compact_json, "--interval 必须大于 0");
            return core::kExitInvalid;
        }
        opts.interval = *parsed_interval.value;

        if (timeout_opt->count() > 0) {
            const auto parsed_timeout = core::parse_duration(timeout_s);
            if (!parsed_timeout.value) {
                fail_invalid(opts.json, compact_json, parsed_timeout.error);
                return core::kExitInvalid;
            }
            opts.timeout = *parsed_timeout.value;
        }

        WatchDeps deps;
        if (!opts.once) {
            install_stop_handler();
            deps.stopped = [] { return g_stop.load(); };
        }
        return run_watch(opts, render, std::cout, std::cerr, std::move(deps));
    }

    auto report = exec_query(opts);
    if (report.exit_code == core::kExitUsage && opts.json) {
        output::write_error_envelope(std::cout, "usage_error",
                                     report.error ? report.error->message : "用法错误");
        return report.exit_code;
    }
    output::write_query(std::cout, std::cerr, report, render);
    return report.exit_code;
}

int run(int argc, char** argv) {
    const xutils::ScopedConsoleUtf8 console;
    const int result = run_impl(argc, argv);
    std::cout.flush();
    const bool stdout_failed = !std::cout || std::fflush(stdout) == EOF || std::ferror(stdout) != 0;
    if (stdout_failed) {
        std::cerr << "proctree: 无法写入标准输出\n";
    }
    std::cerr.flush();
    const bool stderr_failed = !std::cerr || std::fflush(stderr) == EOF || std::ferror(stderr) != 0;
    return stdout_failed || stderr_failed ? core::kExitNo : result;
}

}  // namespace proctree::cli
