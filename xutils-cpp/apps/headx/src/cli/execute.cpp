#include "execute.hpp"

#include "core/exit_codes.hpp"
#include "core/sniff.hpp"

#include "core/file_input.hpp"
#include "core/fsx.hpp"
#include "core/strict_utf8.hpp"

#include <cstdio>
#include <iostream>

#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

namespace headx::cli {
namespace {

const char* kind_error_code(int exit_code) noexcept {
    switch (exit_code) {
        case core::kExitInvalid:
            return "invalid_input";
        case core::kExitNotFound:
            return "not_found";
        case core::kExitPermission:
            return "permission_denied";
        case core::kExitNo:
            return "io_error";
        default:
            return "io_error";
    }
}

// 先完整验证清单，避免前几项成功、末条截断时输出不完整结果。
bool read_paths(output::InspectReport& report, const std::string& source, std::vector<std::string>& paths) {
    auto fail = [&](int code, std::string kind, std::string message) {
        report.exit_code = code;
        report.error = output::ErrorInfo{std::move(kind), std::move(message)};
        return false;
    };
    std::optional<core::FileInput> input;
    if (source != "-") {
        input.emplace(core::utf8_to_path(source), true);
        if (input->exit_code == core::kExitInvalid) {
            return fail(core::kExitInvalid, "invalid_path", "路径清单必须是普通文件，不能是链接：" + source);
        }
        if (input->exit_code != 0) {
            return fail(input->exit_code, input->error_code, "无法打开路径清单：" + source);
        }
    }
#ifdef _WIN32
    else if (_setmode(_fileno(stdin), _O_BINARY) == -1) {
        return fail(core::kExitNo, "io_error", "无法以二进制模式读取标准输入");
    }
#endif
    auto& stream = input ? input->stream() : std::cin;
    std::string item;
    while (std::getline(stream, item, '\0')) {
        if (!core::strict_utf8(item)) {
            return fail(core::kExitInvalid, "invalid_encoding", "路径清单不是有效的 UTF-8");
        }
        if (item.empty() || stream.eof()) {
            return fail(core::kExitInvalid, "invalid_path", "路径清单含空项或缺少末尾 NUL");
        }
        paths.push_back(std::move(item));
    }
    if (!stream.eof() || stream.bad() || (!input && std::ferror(stdin))) {
        return fail(core::kExitNo, "io_error", "无法读取路径清单：" + source);
    }
    return true;
}

output::FileReport inspect_stdin(core::InspectFlags flags) {
#ifdef _WIN32
    _setmode(_fileno(stdin), _O_BINARY);
#endif
    return core::inspect_stream(std::cin, "-", std::nullopt, std::nullopt, false, flags);
}

}  // namespace

output::InspectReport exec_inspect(const GlobalOptions& opts, const std::vector<std::string>& arguments) {
    output::InspectReport report;
    if (opts.diagnose && !opts.entries) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "--diagnose 必须与 --entries 同时使用"};
        return report;
    }
    if (opts.custom_names && !opts.sections) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "--custom-names 必须与 --sections 同时使用"};
        return report;
    }
    std::vector<std::string> listed;
    if (opts.files0_from) {
        if (!arguments.empty() || opts.files0_from->empty()) {
            report.exit_code = core::kExitUsage;
            report.error = output::ErrorInfo{"usage_error", "--files0-from 需要清单来源，不能与位置路径混用"};
            return report;
        }
        if (!read_paths(report, *opts.files0_from, listed)) return report;
    } else if (arguments.empty()) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "缺少路径参数。请指定文件，如 headx demo.zip，或用 - 读取标准输入"};
        return report;
    }

    core::InspectFlags flags;
    flags.list_zip_entries = opts.entries;
    flags.diagnose_zip = opts.diagnose;
    flags.list_png_chunks = opts.chunks;
    flags.list_pe_deep = opts.pe;
    flags.list_wasm_sections = opts.sections;
    flags.wasm_custom_names = opts.custom_names;
    flags.list_macho_load_commands = opts.load_commands;
    flags.list_macho_links = opts.macho_links;
    flags.list_pe_links = opts.pe_links;
    flags.hex_bytes = opts.hex_bytes;

    const auto& paths = opts.files0_from ? listed : arguments;
    for (const auto& p : paths) {
        output::FileReport one;
        if (!opts.files0_from && p == "-") {
            one = inspect_stdin(flags);
        } else {
            one = core::inspect_path_file(p, flags);
        }
        if (opts.pe && one.ok && (!one.kind || *one.kind != "pe")) {
            const std::string path = one.path;
            output::FileReport fail;
            fail.path = path;
            fail.ok = false;
            fail.exit_code = core::kExitInvalid;
            fail.error = output::ErrorInfo{"invalid_input", "不是 PE 文件，无法使用 --pe：" + path};
            one = std::move(fail);
        }
        if (one.exit_code > report.exit_code) {
            report.exit_code = one.exit_code;
        }
        report.files.push_back(std::move(one));
    }

    if (report.exit_code == 0) {
        return report;
    }

    int ok_n = 0;
    int fail_n = 0;
    const output::FileReport* last_fail = nullptr;
    for (const auto& f : report.files) {
        if (f.ok) {
            ++ok_n;
        } else {
            ++fail_n;
            last_fail = &f;
        }
    }
    if (ok_n > 0 && fail_n > 0) {
        report.error = output::ErrorInfo{"partial_failure", "部分路径未能识别"};
    } else if (last_fail && last_fail->error) {
        report.error = last_fail->error;
    } else {
        report.error = output::ErrorInfo{kind_error_code(report.exit_code), "识别失败"};
    }
    return report;
}

}  // namespace headx::cli
