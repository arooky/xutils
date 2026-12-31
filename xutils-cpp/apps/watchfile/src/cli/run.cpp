#include "run.hpp"
#include "../../../../libs/cli11_zh.hpp"

#include "execute.hpp"
#include "help.hpp"
#include "options.hpp"

#include "core/duration.hpp"
#include "core/snapshot.hpp"
#include "core/exit_codes.hpp"
#include "core/ext.hpp"
#include "core/glob.hpp"
#include "output/envelope.hpp"
#include "version.hpp"

#include <CLI/CLI.hpp>

#include <iostream>
#include <string>
#include <vector>

#include "../../../../libs/scoped_console_utf8.hpp"

namespace watchfile::cli {
namespace {

output::RenderOptions render_opts(const GlobalOptions& opts) {
    output::RenderOptions r;
    r.json = opts.json;
    r.quiet = opts.quiet;
    r.no_color = opts.no_color;
    r.verbose = opts.quiet ? 0 : opts.verbose;
    return r;
}

void fail_usage(bool json, std::string_view message) {
    if (json) {
        output::write_error_envelope(std::cout, "usage_error", message);
    } else {
        output::write_human_error(std::cerr, message);
    }
}

void fail_invalid(bool json, std::string_view message) {
    if (json) {
        output::write_error_envelope(std::cout, "invalid_input", message);
    } else {
        output::write_human_error(std::cerr, message);
    }
}

}  // namespace

int run_impl(int argc, char** argv) {
    GlobalOptions opts;

#ifdef _WIN32
    (void)argc;
    (void)argv;
    std::vector<std::string> argv_u8 = utf8_command_line();
    if (argv_u8.empty()) {
        std::cerr << "watchfile: 无法读取命令行\n";
        return core::kExitUsage;
    }
#else
    std::vector<std::string> argv_u8;
    argv_u8.reserve(static_cast<std::size_t>(argc));
    for (int i = 0; i < argc; ++i) {
        argv_u8.emplace_back(argv[i] != nullptr ? argv[i] : "");
    }
#endif

    std::vector<std::string> left;
    std::vector<std::string> then_args;
    bool have_ddash = false;
    for (std::size_t i = 0; i < argv_u8.size(); ++i) {
        if (i > 0 && argv_u8[i] == "--") {
            have_ddash = true;
            left.assign(argv_u8.begin(), argv_u8.begin() + static_cast<std::ptrdiff_t>(i));
            then_args.assign(argv_u8.begin() + static_cast<std::ptrdiff_t>(i) + 1, argv_u8.end());
            break;
        }
    }
    if (!have_ddash) {
        left = argv_u8;
    }

    bool json_early = false;
    for (std::size_t i = 1; i < left.size(); ++i) {
        if (left[i] == "--json") {
            json_early = true;
            opts.json = true;
        }
    }

    CLI::App app{std::string(kHelpDescription)};
    app.name("watchfile");
    xutils::use_chinese_help(app);
    app.usage("用法：watchfile [选项] 文件或目录 [--then -- 命令及参数...]");
    app.allow_windows_style_options(false);
    app.set_help_flag("-h,--help", "帮助");
    app.set_version_flag("-V,--version", std::string("watchfile ") + watchfile::kToolVersion, "显示版本");
    app.add_flag("--json", opts.json, "输出 JSON，便于脚本读取");
    app.add_flag("-q,--quiet", opts.quiet, "文本只输出原路径，不转义控制字符");
    app.add_flag("--no-color", opts.no_color, "禁用颜色");
    app.add_flag("-v,--verbose", opts.verbose, "详细模式（可叠加 -vv）");
    app.add_flag("--dry-run", opts.dry_run, "不执行 --then 命令");
    app.add_flag("--once", opts.once, "第一批事件后退出");
    app.add_flag("--recursive", opts.recursive, "目录目标监视子树（新建子目录补 watch）");
    // 向量选项默认会继续吞掉后面的非选项参数。每次恰好一个值，重复仍全部保留。
    app.add_option("--exclude", opts.exclude, "排除匹配 glob 的事件（可重复）")
        ->type_size(1)
        ->allow_extra_args(false)
        ->multi_option_policy(CLI::MultiOptionPolicy::TakeAll);
    app.add_option("--ext", opts.ext, "按文件名最后一个扩展名筛选，可重复")
        ->type_size(1)
        ->allow_extra_args(false)
        ->multi_option_policy(CLI::MultiOptionPolicy::TakeAll);
    app.add_flag("--initial", opts.initial, "进入监视循环前立刻执行一次 --then");
    app.add_flag("--hash", opts.hash, "普通文件附带 SHA-256；同哈希事件丢弃");
    app.add_flag("--diff", opts.diff, "普通文本附带有限 unified diff（4096 字节上限）。递归快照共 32 MiB，缺旧快照时省略差异");
    app.add_flag("--then", opts.then_flag, "变化后执行 -- 后的命令，--json 时命令输出转到 stderr，停止后不再启动");

    std::string debounce_s = "300ms";
    std::string timeout_s;
    std::string poll_s;
    auto* debounce_opt = app.add_option("--debounce", debounce_s, "尾部防抖（默认 300ms）");
    auto* timeout_opt = app.add_option("--timeout", timeout_s, "仅与 --once 联用的等待上限");
    auto* poll_opt = app.add_option("--poll", poll_s, "轮询间隔（显式启用轮询后端，至少 50ms）");
    app.add_option("path", opts.path, "要监视的文件或目录")->required();
    (void)debounce_opt;

    try {
        std::vector<char*> argv_ptr;
        argv_ptr.reserve(left.size());
        for (auto& s : left) {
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
        std::cout << "watchfile " << watchfile::kToolVersion << '\n';
        return core::kExitOk;
    } catch (const CLI::ParseError& e) {
        const bool json = json_early || opts.json;
        fail_usage(json, json ? e.what() : xutils::argument_error(app, e));
        if (!json) {
            std::cerr << "请核对监视路径和选项，运行 watchfile --help 查看用法。\n";
        }
        return core::kExitUsage;
    }

    if (timeout_opt->count() > 0 && !opts.once) {
        fail_usage(opts.json, "--timeout 只能与 --once 联用");
        return core::kExitUsage;
    }
    if (opts.then_flag && then_args.empty()) {
        fail_usage(opts.json, "--then 需要 -- 后的命令");
        return core::kExitUsage;
    }
    if (!opts.then_flag && !then_args.empty()) {
        fail_usage(opts.json, "多余的命令参数；需要 --then -- <command>");
        return core::kExitUsage;
    }
    if (opts.initial && !opts.then_flag) {
        fail_usage(opts.json, "--initial 需要 --then");
        return core::kExitUsage;
    }
    opts.then_cmd = std::move(then_args);

    const auto deb = core::parse_duration(debounce_s);
    if (!deb.value) {
        fail_invalid(opts.json, deb.error);
        return core::kExitInvalid;
    }
    opts.debounce = *deb.value;

    if (timeout_opt->count() > 0) {
        const auto to = core::parse_duration(timeout_s);
        if (!to.value) {
            fail_invalid(opts.json, to.error);
            return core::kExitInvalid;
        }
        opts.timeout = *to.value;
    }

    if (poll_opt->count() > 0) {
        const auto parsed = core::parse_duration(poll_s);
        if (!parsed.value) {
            fail_invalid(opts.json, parsed.error);
            return core::kExitInvalid;
        }
        if (*parsed.value < core::kMinPollInterval) {
            fail_invalid(opts.json, "轮询间隔必须大于等于 50ms");
            return core::kExitInvalid;
        }
        opts.poll = *parsed.value;
    }

    if (opts.path.empty()) {
        fail_invalid(opts.json, "路径为空");
        return core::kExitInvalid;
    }

    for (const auto& pat : opts.exclude) {
        const auto err = core::validate_exclude_pattern(pat);
        if (!err.empty()) {
            fail_invalid(opts.json, err);
            return core::kExitInvalid;
        }
    }

    std::vector<std::string> extensions;
    const auto ext_err = core::normalize_extensions(opts.ext, extensions);
    if (!ext_err.empty()) {
        fail_invalid(opts.json, ext_err);
        return core::kExitInvalid;
    }
    opts.ext = std::move(extensions);

    return exec_watch(opts, render_opts(opts));
}

int run(int argc, char** argv) {
    const xutils::ScopedConsoleUtf8 console;
    const int result = run_impl(argc, argv);
    if (output::flush_standard_streams()) {
        return result;
    }
    // stdout 已失败时只尝试 stderr 诊断；不能追加第二个 JSON envelope。
    std::cerr << "watchfile: 无法写入或刷新标准流\n";
    std::cerr.flush();
    return result == core::kExitOk ? core::kExitNo : result;
}

}  // namespace watchfile::cli
