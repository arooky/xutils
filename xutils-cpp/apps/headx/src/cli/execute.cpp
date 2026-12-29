#include "execute.hpp"

#include "core/exit_codes.hpp"
#include "core/sniff.hpp"

#include "core/file_input.hpp"
#include "core/fsx.hpp"
#include "core/path_list.hpp"

#include <array>
#include <cerrno>
#include <cstdio>
#include <iostream>

#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#else
#include <unistd.h>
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
        if (input->size.value_or(0) > core::PathList::max_bytes) {
            const auto error = core::PathList::too_large;
            return fail(core::kExitInvalid, error.code, error.message);
        }
    }
#ifdef _WIN32
    else if (_setmode(_fileno(stdin), _O_BINARY) == -1) {
        return fail(core::kExitNo, "io_error", "无法以二进制模式读取标准输入");
    }
#endif
    auto io_error = [&] { return fail(core::kExitNo, "io_error", "无法读取路径清单：" + source); };
    core::PathList list;
    std::array<char, 64 * 1024> block;
    for (;;) {
        std::size_t count;
        if (input) {
            auto& stream = input->stream();
            stream.read(block.data(), static_cast<std::streamsize>(block.size()));
            if (stream.bad() || (stream.fail() && !stream.eof())) return io_error();
            count = static_cast<std::size_t>(stream.gcount());
            if (stream.eof() && list.size_bytes() + count < input->size.value_or(0)) return io_error();
        } else {
            // 管道一次只取已到达的字节，超限即可退出，不等待填满下一个块。
#ifdef _WIN32
            const auto n = _read(_fileno(stdin), block.data(), static_cast<unsigned>(block.size()));
#else
            const auto n = ::read(STDIN_FILENO, block.data(), block.size());
#endif
            if (n < 0 && errno == EINTR) continue;
            if (n < 0) return io_error();
            count = static_cast<std::size_t>(n);
        }
        if (count == 0) break;
        if (const auto error = list.append({block.data(), count})) {
            return fail(core::kExitInvalid, error->code, error->message);
        }
    }
    if (const auto error = list.finish()) {
        return fail(core::kExitInvalid, error->code, error->message);
    }
    paths = std::move(list.paths);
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
    flags.preview = opts.preview;
    flags.hex_bytes = opts.hex_bytes;

    const auto& paths = opts.files0_from ? listed : arguments;
    report.files.reserve(paths.size());
    for (std::size_t i = 0; i < paths.size(); ++i) {
        const auto& p = paths[i];
        output::FileReport one;
        if (!opts.files0_from && p == "-") {
            one = inspect_stdin(flags);
        } else {
            one = core::inspect_path_file(p, flags);
        }
        if (opts.files0_from) std::string{}.swap(listed[i]);  // 报告已拥有路径。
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
