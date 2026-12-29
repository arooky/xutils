#include "run.hpp"
#include "../../../../libs/cli11_zh.hpp"
#include "../../../../libs/scoped_console_utf8.hpp"

#include "execute.hpp"
#include "default_command.hpp"
#include "help.hpp"
#include "options.hpp"

#include "core/exit_codes.hpp"
#include "docs/completion.hpp"
#include "docs/man_page.hpp"
#include "output/envelope.hpp"
#include "version.hpp"

#include <CLI/CLI.hpp>

#include <cstdio>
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
#include <windows.h>
#include <fcntl.h>
#include <io.h>
#endif

namespace encx::cli {
namespace {

output::RenderOptions render_opts(const GlobalOptions& opts) {
    output::RenderOptions r;
    r.json = opts.json;
    r.quiet = opts.quiet;
    r.no_color = opts.no_color;
    r.verbose = opts.quiet ? 0 : opts.verbose;
    return r;
}

bool is_root_flag(const std::string& arg) {
    if (arg == "--json" || arg == "--quiet" || arg == "-q" || arg == "--verbose" || arg == "-v" ||
        arg == "--no-color" || arg == "--help" || arg == "-h" || arg == "--version" || arg == "-V") {
        return true;
    }
    if (arg.size() >= 2 && arg[0] == '-' && arg[1] == 'v') {
        return arg.find_first_not_of('v', 1) == std::string::npos;
    }
    return false;
}

// 只看第一个位置参数。inspect 后面的路径 man / completion 不是工件命令。
std::string first_command_token(const std::vector<std::string>& argv) {
    for (std::size_t i = 1; i < argv.size(); ++i) {
        const std::string& arg = argv[i];
        if (arg == "--") {
            return {};
        }
        if (is_root_flag(arg)) {
            continue;
        }
        if (!arg.empty() && arg[0] == '-') {
            return {};
        }
        return arg;
    }
    return {};
}

bool is_artifact_name(const std::string& name) {
    return name == "completion" || name == "man";
}

// 只给工件成功输出切到二进制模式，避免 Windows 把 LF 写成 CRLF。其它输出不经过这里。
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

}  // namespace

static int run_impl(int argc, char** argv) {

    GlobalOptions opts;
    int exit_code = core::kExitOk;
    std::string command;

#ifdef _WIN32
    (void)argc;
    (void)argv;
    std::vector<std::string> argv_u8 = utf8_command_line();
    if (argv_u8.empty()) {
        std::cerr << "encx: 无法读取命令行\n";
        return core::kExitUsage;
    }
#else
    std::vector<std::string> argv_u8;
    argv_u8.reserve(static_cast<std::size_t>(argc));
    for (int i = 0; i < argc; ++i) {
        argv_u8.emplace_back(argv[i] != nullptr ? argv[i] : "");
    }
#endif
    if (default_inspect_requested(argv_u8)) {
        argv_u8.insert(argv_u8.begin() + 1, "inspect");
    }
    for (std::size_t i = 1; i < argv_u8.size(); ++i) {
        if (argv_u8[i] == "--") {
            break;
        }
        if (argv_u8[i] == "--json") {
            opts.json = true;
        }
    }

    CLI::App app{std::string(kHelpDescription)};
    app.name("encx");
    xutils::use_chinese_help(app);
    app.usage("用法：encx [选项] 文件或目录...\n  encx <命令> [选项] [参数...]");
    app.require_subcommand(1);
    app.fallthrough();
    app.allow_windows_style_options(false);
    app.set_help_flag("-h,--help", "显示帮助");
    app.set_version_flag("-V,--version", std::string("encx ") + encx::kToolVersion, "显示版本");
    app.add_flag("--json", opts.json, "输出 JSON");
    app.add_flag("-q,--quiet", opts.quiet, "只输出结果本身");
    app.add_flag("--no-color", opts.no_color, "禁用颜色");
    app.add_flag("-v,--verbose", opts.verbose, "详细模式（可叠加 -vv）");
    std::vector<std::string> exclude;

    std::string files0;
    auto add_list = [&](CLI::App* cmd) {
        return cmd->add_option("--files0-from", files0,
                               "只读 UTF-8 清单，- 从标准输入读取。每项以 NUL 结束，"
                               "不含 NUL 最多 96 KiB，整单含 NUL 最多 16 MiB、100000 项")
            ->type_name("文件|-")->multi_option_policy(CLI::MultiOptionPolicy::Throw);
    };
    std::vector<std::string> inspect_paths;
    std::string expect_encoding;
    std::string expect_newline;
    bool inspect_controls = false;
    auto* inspect = app.add_subcommand("inspect", "报告编码、BOM 与换行");
    inspect->usage("用法：encx [选项] 文件或目录...\n  encx inspect [选项] 文件或目录...");
    inspect->add_option("paths", inspect_paths, "文件或目录路径");
    auto* inspect_list = add_list(inspect);
    auto* expect_enc_opt = inspect->add_option("--expect-encoding", expect_encoding, "期望编码（检查）");
    auto* expect_nl_opt = inspect->add_option("--expect-newline", expect_newline, "期望换行（检查）");
    inspect->add_flag("--control-characters", inspect_controls, "报告 C0/C1/DEL 控制字符（不含 TAB/LF/CR）");
    inspect->add_option("--exclude", exclude, "排除匹配 glob 的相对路径（可重复）")
        ->allow_extra_args(false)
        ->multi_option_policy(CLI::MultiOptionPolicy::TakeAll);
    inspect->callback([&]() {
        command = "inspect";
        std::optional<std::string> enc;
        std::optional<std::string> nl;
        if (expect_enc_opt->count() > 0) {
            enc = expect_encoding;
        }
        if (expect_nl_opt->count() > 0) {
            nl = expect_newline;
        }
        if (inspect_list->count()) opts.files0_from = files0;
        auto report = exec_inspect(opts, inspect_paths, enc, nl, inspect_controls, exclude);
        output::write_report(std::cout, std::cerr, report, render_opts(opts));
        exit_code = report.exit_code;
    });

    std::vector<std::string> find_paths;
    std::string find_not = "utf-8";
    auto* find = app.add_subcommand("find", "列出编码不等于 --not 的文件（缺省 utf-8）");
    find->usage("用法：encx find [选项] 文件或目录...");
    auto* find_list = add_list(find);
    find->add_option("paths", find_paths, "文件或目录路径");
    find->add_option("--not", find_not, "反选编码（白名单 canonical 或别名，缺省 utf-8）");
    find->add_option("--exclude", exclude, "排除匹配 glob 的相对路径（可重复）")
        ->allow_extra_args(false)
        ->multi_option_policy(CLI::MultiOptionPolicy::TakeAll);
    find->callback([&]() {
        command = "find";
        if (find_list->count()) opts.files0_from = files0;
        auto report = exec_find(opts, find_paths, find_not, exclude);
        output::write_report(std::cout, std::cerr, report, render_opts(opts));
        exit_code = report.exit_code;
    });

    std::vector<std::string> convert_paths;
    std::string convert_from = "auto";
    std::string convert_to;
    bool convert_dry = false;
    bool convert_backup = false;
    auto* convert = app.add_subcommand("convert", "转换文本编码");
    convert->usage("用法：encx convert [选项] 文件... --to 编码");
    convert->add_option("paths", convert_paths, "文件或目录路径");
    convert->add_option("--from", convert_from, "源编码，默认自动检测");
    convert->add_option("--to", convert_to, "目标编码")->required();
    convert->add_flag("--dry-run", convert_dry, "只报告，不写盘");
    convert->add_flag("--backup", convert_backup, "写回前新建同目录 .bak，不覆盖已有备份");
    convert->add_option("--exclude", exclude, "排除匹配 glob 的相对路径（可重复）")
        ->allow_extra_args(false)
        ->multi_option_policy(CLI::MultiOptionPolicy::TakeAll);
    convert->callback([&]() {
        command = "convert";
        auto report = exec_convert(opts, convert_paths, convert_from, convert_to, convert_dry, convert_backup, exclude);
        output::write_report(std::cout, std::cerr, report, render_opts(opts));
        exit_code = report.exit_code;
    });

    std::vector<std::string> newline_paths;
    std::string newline_from = "auto";
    std::string newline_to;
    bool newline_dry = false;
    bool newline_backup = false;
    auto* newline = app.add_subcommand("newline", "统一文本换行");
    newline->usage("用法：encx newline [选项] 文件... --to lf|crlf|cr");
    newline->add_option("paths", newline_paths, "文件或目录路径");
    newline->add_option("--from", newline_from, "源编码（默认 auto）");
    newline->add_option("--to", newline_to, "目标换行 lf|crlf|cr")->required();
    newline->add_flag("--dry-run", newline_dry, "只报告，不写盘");
    newline->add_flag("--backup", newline_backup, "写回前新建同目录 .bak，不覆盖已有备份");
    newline->add_option("--exclude", exclude, "排除匹配 glob 的相对路径（可重复）")
        ->allow_extra_args(false)
        ->multi_option_policy(CLI::MultiOptionPolicy::TakeAll);
    newline->callback([&]() {
        command = "newline";
        auto report = exec_newline(opts, newline_paths, newline_from, newline_to, newline_dry, newline_backup, exclude);
        output::write_report(std::cout, std::cerr, report, render_opts(opts));
        exit_code = report.exit_code;
    });

    std::string completion_shell;
    auto* completion = app.add_subcommand("completion", "输出 bash、zsh 或 pwsh 补全脚本");
    completion->usage("用法：encx completion bash|zsh|pwsh");
    completion->add_option("shell", completion_shell, "bash、zsh 或 pwsh")
        ->required()
        ->check(CLI::IsMember({"bash", "zsh", "pwsh"}));
    completion->callback([&]() {
        command = "completion";
        if (opts.json) {
            std::cerr << "encx: 工件命令不接受 --json\n";
            exit_code = core::kExitUsage;
            return;
        }
        const std::string script = docs::completion_script(completion_shell);
        if (script.empty()) {
            std::cerr << "encx: 补全脚本只接受 bash、zsh 或 pwsh\n";
            exit_code = core::kExitUsage;
            return;
        }
        write_artifact_stdout(script);
        exit_code = core::kExitOk;
    });

    auto* man_cmd = app.add_subcommand("man", "查看完整手册");
    man_cmd->usage("用法：encx man");
    man_cmd->callback([&]() {
        command = "man";
        if (opts.json) {
            std::cerr << "encx: 工件命令不接受 --json\n";
            exit_code = core::kExitUsage;
            return;
        }
        write_artifact_stdout(docs::man_page());
        exit_code = core::kExitOk;
    });

    xutils::localize_subcommand_help(app);
    try {
        std::vector<char*> argv_ptr;
        argv_ptr.reserve(argv_u8.size());
        for (auto& s : argv_u8) {
            argv_ptr.push_back(s.data());
        }
        app.parse(static_cast<int>(argv_ptr.size()), argv_ptr.data());
    } catch (const CLI::CallForHelp&) {
        const auto selected = app.get_subcommands();
        const std::string help_command = selected.size() == 1 ? selected.front()->get_name() : "encx";
        std::cout << app.help() << help_examples(help_command);
        return core::kExitOk;
    } catch (const CLI::CallForAllHelp&) {
        const auto selected = app.get_subcommands();
        const std::string help_command = selected.size() == 1 ? selected.front()->get_name() : "encx";
        std::cout << app.help() << help_examples(help_command);
        return core::kExitOk;
    } catch (const CLI::CallForVersion&) {
        std::cout << "encx " << encx::kToolVersion << '\n';
        return core::kExitOk;
    } catch (const CLI::ParseError& e) {
        // 以 CLI11 已经选定的子命令为准；还没选定才看第一个位置参数。
        const bool selected_artifact = completion->parsed() || man_cmd->parsed();
        const bool selected_data =
            inspect->parsed() || find->parsed() || convert->parsed() || newline->parsed();
        const bool artifact =
            selected_artifact || (!selected_data && is_artifact_name(first_command_token(argv_u8)));
        if (artifact) {
            std::cerr << "encx: 生成参数有误。请用 encx --help 查看操作与选项。\n"
                      << xutils::argument_error(app, e) << '\n';
            return core::kExitUsage;
        }
        if (opts.json) {
            output::write_error_envelope(std::cout, command.empty() ? "encx" : command, "usage_error", e.what());
        } else {
            std::cerr << "encx: 参数有误。只读检查请用 encx <文件>，其他用法见 encx --help。\n"
                      << xutils::argument_error(app, e) << '\n';
        }
        return core::kExitUsage;
    }

    return exit_code;
}

// 覆盖帮助、版本、业务结果、原始转换字节和 C stdio 工件输出。
int run(int argc, char** argv) {
    const xutils::ScopedConsoleUtf8 console;
    const int result = run_impl(argc, argv);
    std::cout.flush();
    const bool stdout_failed = !std::cout || std::fflush(stdout) == EOF || std::ferror(stdout) != 0;
    if (stdout_failed) {
        std::cerr << "encx: 无法写入标准输出\n";
    }
    std::cerr.flush();
    const bool stderr_failed = !std::cerr || std::fflush(stderr) == EOF || std::ferror(stderr) != 0;
    return stdout_failed || stderr_failed ? core::kExitNo : result;
}

}  // namespace encx::cli
