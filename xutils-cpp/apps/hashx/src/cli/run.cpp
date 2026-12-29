#include "run.hpp"
#include "../../../../libs/cli11_zh.hpp"
#include "../../../../libs/scoped_console_utf8.hpp"

#include "execute.hpp"
#include "help.hpp"
#include "options.hpp"

#include "core/exit_codes.hpp"
#include "output/envelope.hpp"
#include "version.hpp"
#include "docs/artifacts.hpp"
#include "output/progress.hpp"
#include "output/staged_stream.hpp"

#include <cstdio>
#include <filesystem>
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
        name == "diff" || name == "completion" || name == "man") {
        return name;
    }
    return "hashx";
}

// 这里只选择动作，不解析或重写选项；真正的参数校验仍由同一棵 CLI11 命令树完成。
// 必须跳过有值选项，避免把算法或清单文件名误认成动作。
bool default_hash_requested(const std::vector<std::string>& args) {
    for (std::size_t i = 1; i < args.size(); ++i) {
        const auto& word = args[i];
        if (word == "--") return true;
        if (word == "--files-from" || word == "--files0-from" ||
            word.starts_with("--files-from=") || word.starts_with("--files0-from=")) return true;
        if (word == "-a" || word == "--algorithm") { ++i; continue; }
        if (word.starts_with("--algorithm=") || (word.starts_with("-a") && word.size() > 2)) continue;
        if (word != "-" && word.starts_with('-')) continue;
        return word != "hash" && word != "compare" && word != "manifest" && word != "verify" &&
               word != "duplicates" && word != "diff" && word != "completion" && word != "man";
    }
    return false;
}

std::string usage_message(std::string message) {
    for (const auto& [from, to] : std::vector<std::pair<std::string, std::string>>{
             {"The following arguments were not expected: ", "无法识别这些参数："},
             {"The following argument was not expected: ", "无法识别参数："},
             {"A subcommand is required", "需要文件路径或操作名"},
             {" is required", " 是必需参数"}, {" excludes ", " 不能与此选项同时使用："},
             {" requires ", " 还需要："}, {" not in ", " 不在允许值中："},
             {"At Most 1 required but received ", "最多允许一个值，实际收到："}}) {
        std::size_t position = 0;
        while ((position = message.find(from, position)) != std::string::npos) {
            message.replace(position, from.size(), to); position += to.size();
        }
    }
    return message + "。运行 hashx --help 查看用法，或 hashx <操作> --help 查看该操作。";
}

}  // namespace

int run(int argc, char** argv) {
    const xutils::ScopedConsoleUtf8 console;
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
    const int result = run_arguments(std::move(argv_u8), std::cout, std::cerr,
                                     output::stderr_is_tty(), output::stderr_columns());
    // 控制台仍使用 UTF-8 时完成最后一次写出。
    std::cout.flush();
    std::cerr.flush();
    return result;
}

int run_arguments_impl(std::vector<std::string> argv_u8, std::ostream& out, std::ostream& err,
                  bool tty, std::size_t columns, output::ProgressDisplay::Now now,
                  const std::function<void(const CLI::App&)>& inspect, std::string& resource_command) {
    if (default_hash_requested(argv_u8)) argv_u8.insert(argv_u8.begin() + 1, "hash");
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
    xutils::use_chinese_help(app);
    app.usage("用法：hashx [选项] <文件>...\n  hashx <操作> [选项] <对象>...");
    // 示例与退出码表不走 CLI11 footer：其按列宽折行会拆开 §2.7 整行示例。
    app.require_subcommand(1);
    app.fallthrough();
    app.allow_windows_style_options(false);
    app.set_help_flag("-h,--help", "帮助");
    app.set_version_flag("-V,--version", std::string("hashx ") + hashx::kToolVersion, "显示版本");
    app.add_flag("--json", opts.json, "输出 JSON，便于脚本处理");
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
    hash->usage("用法：hashx [选项] <文件>...\n  hashx hash [选项] <文件>...");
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
    hash->add_flag("--progress", opts.progress, "在终端显示读取进度；quiet 时隐藏");
    hash->callback([&]() {
        resource_command = "hash";
        start_progress();
        output::HashReport report;
        if (files0_from_opt->count() > 0) {
            report = exec_hash_files0_from(opts, hash_files0_from);
        } else if (files_from_opt->count() > 0) {
            report = exec_hash_files_from(opts, hash_files_from);
        } else if (hash_paths.empty()) {
            report.exit_code = core::kExitUsage;
            report.suppress_result = true;
            report.error = output::ErrorInfo{"usage_error", "请提供文件路径，或用 --files-from/--files0-from 指定路径清单；用 - 读取标准输入内容"};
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
    compare->usage("用法：hashx compare [选项] <文件1> <文件2>");
    compare->add_option("path-a", compare_left, "左侧文件")->required();
    compare->add_option("path-b", compare_right, "右侧文件")->required();
    compare->add_flag("--fast", compare_fast, "大小不同时直接判为不同");
    compare->add_flag("--progress", opts.progress, "在终端显示读取进度；quiet 时隐藏");
    compare->callback([&]() {
        resource_command = "compare";
        start_progress();
        auto report = exec_compare(opts, compare_left, compare_right, compare_fast);
        progress.clear();
        output::write_compare(out, err, report, render_opts(opts));
        exit_code = report.exit_code;
    });

    std::string manifest_root;
    bool manifest_follow = false;
    bool directories = false;
    std::vector<std::string> manifest_exclude;
    auto* manifest = app.add_subcommand("manifest", "为目录（或单文件）生成清单");
    manifest->usage("用法：hashx manifest [选项] <路径>");
    manifest->add_option("root", manifest_root, "根路径")->required();
    manifest->add_flag("--directories", directories, "记录所有子目录，含空目录；配合 --json 生成 v2 清单");
    manifest->add_flag("-L,--follow", manifest_follow, "跟随目录符号链接与 Windows junction");
    manifest->add_option("--exclude", manifest_exclude, "排除匹配 glob 的相对路径（可重复）")
        ->allow_extra_args(false)
        ->multi_option_policy(CLI::MultiOptionPolicy::TakeAll);
    manifest->add_flag("--progress", opts.progress, "在终端显示读取进度；quiet 时隐藏");
    manifest->callback([&]() {
        resource_command = "manifest";
        start_progress();
        auto report = exec_manifest(opts, manifest_root, manifest_follow, manifest_exclude, directories);
        progress.clear();
        output::write_manifest(out, err, report, render_opts(opts));
        exit_code = report.exit_code;
    });

    std::string verify_file;
    std::string verify_root;
    bool verify_strict = false;
    std::vector<std::string> verify_exclude;
    auto* verify = app.add_subcommand("verify", "按清单核对当前文件");
    verify->usage("用法：hashx verify [选项] <清单文件或->");
    verify->add_option("manifest-file", verify_file, "清单文件；精确的 - 表示从标准输入读取")->required();
    auto* root_opt = verify->add_option("--root", verify_root, "从指定目录查找相对路径，覆盖清单内 root");
    verify->add_flag("--strict", verify_strict, "未收录的普通文件也失败，v2 同时检查未收录目录");
    verify->add_option("--exclude", verify_exclude, "与 --strict 同用，过滤多余项扫描（可重复）")
        ->allow_extra_args(false)
        ->multi_option_policy(CLI::MultiOptionPolicy::TakeAll);
    verify->add_flag("--progress", opts.progress, "在终端显示读取进度；quiet 时隐藏");
    verify->callback([&]() {
        resource_command = "verify";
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
    duplicates->usage("用法：hashx duplicates [选项] <目录>");
    duplicates->add_option("root", duplicates_root, "根路径")->required();
    duplicates->add_flag("--quick", duplicates_quick, "先按文件大小分组，跳过大小不同的文件");
    duplicates->add_option("--exclude", duplicates_exclude, "排除匹配 glob 的相对路径（可重复）")
        ->allow_extra_args(false)
        ->multi_option_policy(CLI::MultiOptionPolicy::TakeAll);
    duplicates->add_flag("--progress", opts.progress, "在终端显示读取进度；quiet 时隐藏");
    duplicates->callback([&]() {
        resource_command = "duplicates";
        start_progress();
        auto report = exec_duplicates(opts, duplicates_root, duplicates_quick, duplicates_exclude);
        progress.clear();
        output::write_duplicates(out, err, report, render_opts(opts));
        exit_code = report.exit_code;
    });

    std::string diff_left;
    std::string diff_right;
    std::vector<std::string> diff_exclude;
    bool manifests = false, renames = false;
    auto* diff = app.add_subcommand("diff", "比较两棵目录树，或离线比较两份 JSON 清单");
    diff->usage("用法：hashx diff [选项] <左目录> <右目录> 或 hashx diff --manifests [--renames] <旧清单> <新清单>");
    diff->add_option("root-a", diff_left, "左侧根路径")->required();
    diff->add_option("root-b", diff_right, "右侧根路径")->required();
    diff->add_option("--exclude", diff_exclude, "两侧按同一组 glob 排除（可重复）")
        ->allow_extra_args(false)
        ->multi_option_policy(CLI::MultiOptionPolicy::TakeAll);
    auto* offline = diff->add_flag("--manifests", manifests, "离线比较同版本、同算法的两份 JSON 清单");
    diff->add_flag("--renames", renames, "按摘要和大小列出改名候选，需 --manifests")->needs(offline);
    diff->add_flag("--progress", opts.progress, "在终端显示读取进度；quiet 时隐藏")->excludes(offline);
    diff->get_option("--exclude")->excludes(offline);
    diff->callback([&]() {
        resource_command = "diff";
        start_progress();
        auto report = manifests ? exec_manifest_diff(opts, diff_left, diff_right, renames)
                                : exec_diff(opts, diff_left, diff_right, diff_exclude);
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
    auto* completion = app.add_subcommand("completion", "生成 shell 补全脚本");
    completion->usage("用法：hashx completion <bash|zsh|pwsh>");
    completion->add_option("shell", shell, "bash | zsh | pwsh")
        ->required()->check(CLI::IsMember({"bash", "zsh", "pwsh"}));
    completion->callback([&] { resource_command = "completion"; write_artifact(docs::completion_script(shell)); });
    auto* man = app.add_subcommand("man", "查看完整手册");
    man->usage("用法：hashx man");
    man->callback([&] { resource_command = "man"; write_artifact(docs::man_page()); });

    if (inspect) {
        inspect(app);
    }
    xutils::localize_subcommand_help(app);
    try {
        std::vector<char*> argv_ptr;
        argv_ptr.reserve(argv_u8.size());
        for (auto& s : argv_u8) {
            argv_ptr.push_back(s.data());
        }
        app.parse(static_cast<int>(argv_ptr.size()), argv_ptr.data());
    } catch (const CLI::CallForHelp&) {
        const auto command = recognized_command(app);
        out << app.help();
        if (command != "hashx" && command != "completion" && command != "man")
            out << "\n通用选项：--json 输出 JSON；-q 仅结果；-v 详细诊断；--no-color 禁用颜色。\n"
                   "算法：-a/--algorithm md5|sha1|sha256|sha512|blake3（默认 sha256）。\n";
        out << help_examples(command);
        return core::kExitOk;
    } catch (const CLI::CallForAllHelp&) {
        const auto command = recognized_command(app);
        out << app.help();
        if (command != "hashx" && command != "completion" && command != "man")
            out << "\n通用选项：--json 输出 JSON；-q 仅结果；-v 详细诊断；--no-color 禁用颜色。\n"
                   "算法：-a/--algorithm md5|sha1|sha256|sha512|blake3（默认 sha256）。\n";
        out << help_examples(command);
        return core::kExitOk;
    } catch (const CLI::CallForVersion&) {
        out << "hashx " << hashx::kToolVersion << '\n';
        return core::kExitOk;
    } catch (const CLI::ParseError& e) {
        progress.clear();
        if (opts.json && !completion->parsed() && !man->parsed()) {
            output::write_error_envelope(out, recognized_command(app), "usage_error", usage_message(e.what()));
        } else {
            err << "hashx: " << usage_message(xutils::argument_error(app, e)) << '\n';
        }
        return core::kExitUsage;
    }

    return exit_code;
}

int run_arguments(std::vector<std::string> args, std::ostream& out, std::ostream& err,
                  bool tty, std::size_t columns, output::ProgressDisplay::Now now,
                  const std::function<void(const CLI::App&)>& inspect) {
    bool json = false;
    for (std::size_t i = 1; i < args.size() && args[i] != "--"; ++i) if (args[i] == "--json") json = true;
    std::string command = "hashx";
    try {
        output::StagedBuffer buffer;
        std::ostream staged(&buffer);
        staged.exceptions(std::ios::badbit | std::ios::failbit);
        const auto result = run_arguments_impl(std::move(args), staged, err, tty, columns, std::move(now), inspect, command);
        staged.flush();
#ifdef _WIN32
        if (&out == &std::cout && (command == "completion" || command == "man")) _setmode(_fileno(stdout), _O_BINARY);
#endif
        buffer.copy_to(out);
        return result;
    } catch (const core::WorkspaceError& error) {
        if (json) output::write_error_envelope(out, command, "io_error", error.what());
        else err << "hashx: " << error.what() << "；请检查临时目录可写且磁盘空间充足。\n";
    } catch (const std::filesystem::filesystem_error& error) {
        if (json) output::write_error_envelope(out, command, "io_error", std::string("无法准备临时工作区：") + error.what());
        else err << "hashx: 无法准备临时工作区；请检查临时目录。\n";
    } catch (const std::bad_alloc&) {
        if (json) output::write_error_envelope(out, command, "io_error", "内存不足，无法完成本次查询");
        else err << "hashx: 内存不足，无法完成本次查询。\n";
    }
    return core::kExitNo;
}

}  // namespace hashx::cli
