#include "run.hpp"

#include "execute.hpp"
#include "help.hpp"
#include "options.hpp"

#include "core/exit_codes.hpp"
#include "output/envelope.hpp"
#include "version.hpp"
#include "docs/artifacts.hpp"
#include "output/progress.hpp"

#include <cstdio>
#include <utility>
#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

#include <CLI/CLI.hpp>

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

namespace hashx::cli {
namespace {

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

// 用法错误在子命令回调之前抛出，回调里给 command 赋值不会执行。
// 只认 CLI11 已经写入 parsed_subcommands_ 的唯一子命令。
// 没有、多于一个，或名字不是六个子命令之一时，用工具名 hashx。
// 不扫描 argv：选项值和路径即使与子命令同名，也不是 command。
std::string recognized_command(const CLI::App& app) {
    const std::vector<CLI::App*> parsed = app.get_subcommands();
    if (parsed.size() != 1 || parsed[0] == nullptr) {
        return "hashx";
    }
    const std::string& name = parsed[0]->get_name();
    if (name == "hash" || name == "compare" || name == "manifest" || name == "verify" || name == "duplicates" ||
        name == "diff") {
        return name;
    }
    return "hashx";
}

}  // namespace

int run(int argc, char** argv) {
    configure_stdio_utf8();
#ifdef _WIN32
    (void)argc;
    (void)argv;
    std::vector<std::string> argv_u8 = utf8_command_line();
    if (argv_u8.empty()) {
        std::cerr << "hashx: 无法读取命令行\n";
        return core::kExitUsage;
    }
#else
    std::vector<std::string> argv_u8;
    argv_u8.reserve(static_cast<size_t>(argc));
    for (int i = 0; i < argc; ++i) {
        argv_u8.emplace_back(argv[i] != nullptr ? argv[i] : "");
    }
#endif
    return run_arguments(std::move(argv_u8), std::cout, std::cerr,
                         output::stderr_is_tty(), output::stderr_columns());
}

int run_arguments(std::vector<std::string> argv_u8, std::ostream& out, std::ostream& err,
                  bool tty, std::size_t columns, output::ProgressDisplay::Now now,
                  const std::function<void(const CLI::App&)>& inspect) {
    GlobalOptions opts;
    opts.diagnostics = &err;
    int exit_code = core::kExitOk;
    output::ProgressDisplay progress(err, tty, columns, std::move(now));
    auto start_progress = [&]() {
        progress.enable(opts.progress, opts.quiet);
        if (opts.progress && tty && !opts.quiet) {
            opts.progress_callback = [&](const core::ProgressEvent& event) { progress.update(event); };
            opts.clear_progress = [&] { progress.clear(); };
        }
    };
    for (size_t i = 1; i < argv_u8.size(); ++i) {
        if (argv_u8[i] == "--") {
            break;
        }
        if (argv_u8[i] == "--json") {
            opts.json = true;
        }
    }

    CLI::App app{std::string(kHelpDescription)};
    app.name("hashx");
    // 示例与退出码表不走 CLI11 footer：其按列宽折行会拆开 §2.7 整行示例。
    app.require_subcommand(1);
    app.fallthrough();
    app.allow_windows_style_options(false);
    app.set_help_flag("-h,--help", "帮助");
    app.set_version_flag("-V,--version", std::string("hashx ") + hashx::kToolVersion);
    app.add_flag("--json", opts.json, "机器轨 JSON 输出");
    app.add_flag("-q,--quiet", opts.quiet, "只输出结果本身");
    app.add_flag("--no-color", opts.no_color, "禁用颜色");
    app.add_flag("-v,--verbose", opts.verbose, "详细模式（可叠加 -vv）");
    app.add_option("-a,--algorithm", opts.algorithm, "哈希算法")
        ->check(CLI::IsMember({"md5", "sha1", "sha256", "sha512", "blake3"}, CLI::ignore_case))
        ->capture_default_str()
        ->each([&](const std::string&) { opts.algorithm_explicit = true; });

    std::vector<std::string> hash_paths;
    std::string hash_files_from;
    std::string hash_files0_from;
    auto* hash = app.add_subcommand("hash", "计算文件内容哈希");
    auto* hash_paths_opt = hash->add_option("paths", hash_paths, "文件路径；精确的 - 表示哈希标准输入内容");
    auto* files_from_opt =
        hash->add_option("--files-from", hash_files_from, "从清单文件逐行读取路径；精确的 - 表示从标准输入读清单")
            ->multi_option_policy(CLI::MultiOptionPolicy::Throw);
    auto* files0_from_opt =
        hash->add_option("--files0-from", hash_files0_from,
                         "从清单文件按 NUL 分隔读取路径；精确的 - 表示从标准输入读清单")
            ->multi_option_policy(CLI::MultiOptionPolicy::Throw);
    hash_paths_opt->excludes(files_from_opt);
    hash_paths_opt->excludes(files0_from_opt);
    files_from_opt->excludes(files0_from_opt);
    hash->add_flag("--progress", opts.progress, "TTY stderr 单行进度（至多 10Hz，quiet 禁用）");
    hash->callback([&]() {
        start_progress();
        output::HashReport report;
        if (files0_from_opt->count() > 0) {
            report = exec_hash_files0_from(opts, hash_files0_from);
        } else if (files_from_opt->count() > 0) {
            report = exec_hash_files_from(opts, hash_files_from);
        } else if (hash_paths.empty()) {
            report.exit_code = core::kExitUsage;
            report.suppress_result = true;
            report.error = output::ErrorInfo{"usage_error", "hash 需要路径参数、--files-from 或 --files0-from"};
        } else {
            report = exec_hash(opts, hash_paths);
        }
        progress.clear();
        output::write_hash(out, err, report, render_opts(opts));
        exit_code = report.exit_code;
    });

    std::string compare_left;
    std::string compare_right;
    bool compare_fast = false;
    auto* compare = app.add_subcommand("compare", "按内容比较两个文件");
    compare->add_option("path-a", compare_left, "左侧文件")->required();
    compare->add_option("path-b", compare_right, "右侧文件")->required();
    compare->add_flag("--fast", compare_fast, "size 不同则不再哈希");
    compare->add_flag("--progress", opts.progress, "TTY stderr 单行进度（至多 10Hz，quiet 禁用）");
    compare->callback([&]() {
        start_progress();
        auto report = exec_compare(opts, compare_left, compare_right, compare_fast);
        progress.clear();
        output::write_compare(out, err, report, render_opts(opts));
        exit_code = report.exit_code;
    });

    std::string manifest_root;
    bool manifest_follow = false;
    std::vector<std::string> manifest_exclude;
    auto* manifest = app.add_subcommand("manifest", "为目录（或单文件）生成清单");
    manifest->add_option("root", manifest_root, "根路径")->required();
    manifest->add_flag("-L,--follow", manifest_follow, "跟随目录符号链接与 Windows junction");
    manifest->add_option("--exclude", manifest_exclude, "排除匹配 glob 的相对路径（可重复）")
        ->allow_extra_args(false)
        ->multi_option_policy(CLI::MultiOptionPolicy::TakeAll);
    manifest->add_flag("--progress", opts.progress, "TTY stderr 单行进度（至多 10Hz，quiet 禁用）");
    manifest->callback([&]() {
        start_progress();
        auto report = exec_manifest(opts, manifest_root, manifest_follow, manifest_exclude);
        progress.clear();
        output::write_manifest(out, err, report, render_opts(opts));
        exit_code = report.exit_code;
    });

    std::string verify_file;
    std::string verify_root;
    bool verify_strict = false;
    std::vector<std::string> verify_exclude;
    auto* verify = app.add_subcommand("verify", "按清单核对当前文件");
    verify->add_option("manifest-file", verify_file, "清单文件；精确的 - 表示从标准输入读取")->required();
    auto* root_opt = verify->add_option("--root", verify_root, "覆盖清单内 root");
    verify->add_flag("--strict", verify_strict, "根下清单未收录的普通文件也失败");
    verify->add_option("--exclude", verify_exclude, "与 --strict 同用，过滤多余文件扫描（可重复）")
        ->allow_extra_args(false)
        ->multi_option_policy(CLI::MultiOptionPolicy::TakeAll);
    verify->add_flag("--progress", opts.progress, "TTY stderr 单行进度（至多 10Hz，quiet 禁用）");
    verify->callback([&]() {
        start_progress();
        auto report =
            exec_verify(opts, verify_file, verify_root, root_opt->count() > 0, verify_strict, verify_exclude);
        progress.clear();
        output::write_verify(out, err, report, render_opts(opts));
        exit_code = report.exit_code;
    });

    std::string duplicates_root;
    bool duplicates_quick = false;
    std::vector<std::string> duplicates_exclude;
    auto* duplicates = app.add_subcommand("duplicates", "按内容哈希聚合重复普通文件");
    duplicates->add_option("root", duplicates_root, "根路径")->required();
    duplicates->add_flag("--quick", duplicates_quick, "先按 size 分桶，同 size 才哈希");
    duplicates->add_option("--exclude", duplicates_exclude, "排除匹配 glob 的相对路径（可重复）")
        ->allow_extra_args(false)
        ->multi_option_policy(CLI::MultiOptionPolicy::TakeAll);
    duplicates->add_flag("--progress", opts.progress, "TTY stderr 单行进度（至多 10Hz，quiet 禁用）");
    duplicates->callback([&]() {
        start_progress();
        auto report = exec_duplicates(opts, duplicates_root, duplicates_quick, duplicates_exclude);
        progress.clear();
        output::write_duplicates(out, err, report, render_opts(opts));
        exit_code = report.exit_code;
    });

    std::string diff_left;
    std::string diff_right;
    std::vector<std::string> diff_exclude;
    auto* diff = app.add_subcommand("diff", "按相对路径与内容哈希比较两棵目录树");
    diff->add_option("root-a", diff_left, "左侧根路径")->required();
    diff->add_option("root-b", diff_right, "右侧根路径")->required();
    diff->add_option("--exclude", diff_exclude, "两侧按同一组 glob 排除（可重复）")
        ->allow_extra_args(false)
        ->multi_option_policy(CLI::MultiOptionPolicy::TakeAll);
    diff->add_flag("--progress", opts.progress, "TTY stderr 单行进度（至多 10Hz，quiet 禁用）");
    diff->callback([&]() {
        start_progress();
        auto report = exec_diff(opts, diff_left, diff_right, diff_exclude);
        progress.clear();
        output::write_diff(out, err, report, render_opts(opts));
        exit_code = report.exit_code;
    });

    auto write_artifact = [&](const std::string& text) {
        if (opts.json || opts.algorithm_explicit) {
            throw CLI::ValidationError("completion/man", "不支持 --json 或 --algorithm");
        }
#ifdef _WIN32
        if (&out == &std::cout) {
            _setmode(_fileno(stdout), _O_BINARY);
        }
#endif
        out << text;
    };
    std::string shell;
    auto* completion = app.add_subcommand("completion", "输出内嵌 shell 补全脚本（LF）");
    completion->add_option("shell", shell, "bash | zsh | pwsh")
        ->required()->check(CLI::IsMember({"bash", "zsh", "pwsh"}));
    completion->callback([&] { write_artifact(docs::completion_script(shell)); });
    auto* man = app.add_subcommand("man", "输出内嵌 roff 手册页（LF）");
    man->callback([&] { write_artifact(docs::man_page()); });

    if (inspect) {
        inspect(app);
    }
    try {
        std::vector<char*> argv_ptr;
        argv_ptr.reserve(argv_u8.size());
        for (auto& s : argv_u8) {
            argv_ptr.push_back(s.data());
        }
        app.parse(static_cast<int>(argv_ptr.size()), argv_ptr.data());
    } catch (const CLI::CallForHelp&) {
        out << app.help() << kHelpFooter;
        return core::kExitOk;
    } catch (const CLI::CallForAllHelp&) {
        out << app.help() << kHelpFooter;
        return core::kExitOk;
    } catch (const CLI::CallForVersion&) {
        out << "hashx " << hashx::kToolVersion << '\n';
        return core::kExitOk;
    } catch (const CLI::ParseError& e) {
        progress.clear();
        if (opts.json && !completion->parsed() && !man->parsed()) {
            output::write_error_envelope(out, recognized_command(app), "usage_error", e.what());
        } else {
            err << "hashx: " << e.what() << '\n';
        }
        return core::kExitUsage;
    }

    return exit_code;
}

}  // namespace hashx::cli
