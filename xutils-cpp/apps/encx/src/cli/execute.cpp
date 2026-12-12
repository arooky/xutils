#include "execute.hpp"

#include "core/encoding.hpp"
#include "core/exit_codes.hpp"
#include "core/fsx.hpp"
#include "core/glob.hpp"

#include <algorithm>
#include <cstdio>
#include <iostream>
#include <string>
#include <string_view>
#include <vector>

#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

namespace encx::cli {
namespace {

using encx::core::Encoding;
using encx::core::Newline;

void bump(output::Report& report, int code) {
    report.exit_code = std::max(report.exit_code, code);
}

void set_top_error_if_needed(output::Report& report) {
    if (report.exit_code == 0) {
        return;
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
        report.error = output::ErrorInfo{"partial_failure", "部分路径未能处理"};
    } else if (last_fail && last_fail->error) {
        report.error = last_fail->error;
    }
}

bool apply_exclude(output::Report& report, const std::vector<std::string>& exclude) {
    for (const auto& p : exclude) {
        const auto msg = core::validate_exclude_pattern(p);
        if (!msg.empty()) {
            report.exit_code = core::kExitInvalid;
            report.error = output::ErrorInfo{"invalid_exclude", msg};
            return false;
        }
    }
    if (!exclude.empty()) {
        report.exclude = exclude;
    }
    return true;
}

output::FileReport fail_file(std::string path, std::string code, std::string message, int exit_code) {
    output::FileReport f;
    f.path = std::move(path);
    f.ok = false;
    f.error = output::ErrorInfo{std::move(code), std::move(message)};
    f.exit_code = exit_code;
    return f;
}

output::FileReport fail_read(const core::ListedFile& item, const core::ReadResult& read) {
    std::string code = read.error_code;
    int exit_code = read.exit_code;
    // 目录遍历得到的文件是深层：打开拒绝记部分失败，不升成顶层退出码 5。
    if (item.from_directory && code == "permission_denied") {
        code = "partial_failure";
        exit_code = core::kExitNo;
    }
    return fail_file(item.display, std::move(code), read.error_message, exit_code);
}

void append_walk_failures(output::Report& report, const core::ListResult& listed) {
    for (const auto& fail : listed.failures) {
        auto f = fail_file(fail.display, fail.code, fail.message, fail.exit_code);
        bump(report, f.exit_code);
        report.files.push_back(std::move(f));
    }
}

output::FileReport inspect_bytes(std::string path, const std::vector<std::byte>& bytes,
                                const std::optional<std::string>& expect_encoding,
                                const std::optional<std::string>& expect_newline, bool control_characters) {
    output::FileReport f;
    f.path = std::move(path);
    f.size = bytes.size();
    const auto d = core::detect(bytes);
    f.binary = d.binary;
    f.valid_utf8 = d.valid_utf8;
    f.newline = core::newline_name(d.newline);
    if (!d.bom_hex.empty()) {
        f.bom = d.bom_hex;
    }
    if (core::is_text_encoding(d.encoding)) {
        f.encoding = core::encoding_name(d.encoding);
    } else if (d.encoding == Encoding::Binary) {
        f.encoding = std::nullopt;
        f.binary = true;
    } else {
        f.encoding = std::nullopt;
    }

    if (control_characters) {
        f.report_controls = true;
        f.control_character_count = core::count_control_characters(bytes, d.encoding);
        f.has_control_characters = f.control_character_count > 0;
    }

    if (expect_encoding) {
        auto want = core::parse_encoding(*expect_encoding);
        if (!want) {
            f.ok = false;
            f.error = output::ErrorInfo{"usage_error", "非法编码名：" + *expect_encoding};
            f.exit_code = core::kExitUsage;
            return f;
        }
        const std::string actual = f.encoding.value_or("");
        if (actual != core::encoding_name(*want)) {
            f.ok = false;
            f.error = output::ErrorInfo{"expect_mismatch", "编码不匹配：" + f.path};
            f.exit_code = core::kExitNo;
            return f;
        }
    }
    if (expect_newline) {
        auto want = core::parse_newline(*expect_newline);
        if (!want) {
            f.ok = false;
            f.error = output::ErrorInfo{"usage_error", "非法换行名：" + *expect_newline};
            f.exit_code = core::kExitUsage;
            return f;
        }
        if (f.newline != core::newline_name(*want)) {
            f.ok = false;
            f.error = output::ErrorInfo{"expect_mismatch", "换行不匹配：" + f.path};
            f.exit_code = core::kExitNo;
            return f;
        }
    }
    return f;
}

bool resolve_from(const core::DetectResult& d, const std::optional<Encoding>& from_explicit, Encoding& out,
                  output::FileReport& f, bool from_directory) {
    if (from_explicit) {
        out = *from_explicit;
        return true;
    }
    if (!core::is_text_encoding(d.encoding)) {
        const bool binary = d.encoding == Encoding::Binary || d.binary;
        f.ok = false;
        if (from_directory) {
            f.error = output::ErrorInfo{"partial_failure",
                                        std::string(binary ? "跳过二进制文件：" : "跳过无法识别编码：") + f.path};
            f.exit_code = core::kExitNo;
        } else {
            f.error = output::ErrorInfo{binary ? "binary_file" : "unsupported_encoding",
                                        std::string(binary ? "是二进制文件：" : "无法识别编码：") + f.path};
            f.exit_code = core::kExitInvalid;
        }
        return false;
    }
    out = d.encoding;
    return true;
}

enum class DashMode { Files, Stdin, Mix };

DashMode classify_dash(const std::vector<std::string>& paths) {
    int dash = 0;
    int real = 0;
    for (const auto& p : paths) {
        if (p == "-") {
            ++dash;
        } else {
            ++real;
        }
    }
    if (dash == 0) {
        return DashMode::Files;
    }
    if (dash == 1 && real == 0) {
        return DashMode::Stdin;
    }
    return DashMode::Mix;
}

bool reject_dash_mix(output::Report& report, DashMode mode) {
    if (mode != DashMode::Mix) {
        return false;
    }
    report.exit_code = core::kExitUsage;
    report.error = output::ErrorInfo{"usage_error", "单独一个 - 表示 stdin，不能与其它路径同时使用"};
    return true;
}

bool reject_stdin_backup(output::Report& report, DashMode mode, bool backup) {
    if (!backup || mode != DashMode::Stdin) {
        return false;
    }
    report.exit_code = core::kExitUsage;
    report.error = output::ErrorInfo{"usage_error", "stdin 过滤器不支持 --backup"};
    return true;
}

// 清单完整验证后才把路径交给只读命令。绝不把记录重新送入 CLI11。
bool read_paths(output::Report& report, const std::string& source, const std::vector<std::string>& arguments,
                std::vector<std::string>& paths) {
    auto fail = [&](int code, std::string kind, std::string message) {
        report.exit_code = code;
        report.error = output::ErrorInfo{std::move(kind), std::move(message)};
        return false;
    };
    if (!arguments.empty() || source.empty()) {
        return fail(core::kExitUsage, "usage_error", "--files0-from 需要清单来源，不能与位置路径混用");
    }
    auto read = source == "-" ? core::read_stdin_bytes() : core::read_all_bytes(source, true);
    if (!read.ok) return fail(read.exit_code, read.error_code, read.error_message);
    if (source == "-" && (std::cin.bad() || std::ferror(stdin))) {
        return fail(core::kExitNo, "io_error", "无法从标准输入读取路径清单");
    }
    if (read.bytes.empty()) return true;
    if (!core::is_valid_utf8(read.bytes)) {
        return fail(core::kExitInvalid, "invalid_encoding", "路径清单不是有效的 UTF-8");
    }
    std::string_view bytes(reinterpret_cast<const char*>(read.bytes.data()), read.bytes.size());
    while (!bytes.empty()) {
        const auto end = bytes.find('\0');
        if (end == 0 || end == std::string_view::npos) {
            return fail(core::kExitInvalid, "invalid_path", "路径清单含空项或缺少末尾 NUL");
        }
        paths.emplace_back(bytes.substr(0, end));
        bytes.remove_prefix(end + 1);
    }
    return true;
}

struct Converted {
    output::FileReport file;
    std::vector<std::byte> encoded;
    bool have_encoded = false;
};

Converted convert_buffer(std::string display, const std::vector<std::byte>& bytes,
                         const std::optional<Encoding>& from_enc, Encoding to_enc, bool from_directory) {
    Converted c;
    output::FileReport& f = c.file;
    f.path = std::move(display);
    f.encoding_to = core::encoding_name(to_enc);
    const auto d = core::detect(bytes);
    Encoding src{};
    if (!resolve_from(d, from_enc, src, f, from_directory)) {
        return c;
    }
    f.encoding_from = core::encoding_name(src);
    auto decoded = core::decode_to_utf8(bytes, src);
    if (!decoded.ok) {
        f.ok = false;
        f.error = output::ErrorInfo{"decode_error", decoded.error + "：" + f.path};
        f.exit_code = core::kExitInvalid;
        return c;
    }
    auto encoded = core::encode_from_utf8(decoded.utf8, to_enc);
    if (!encoded) {
        f.ok = false;
        f.error = output::ErrorInfo{"decode_error", "无法编码为目标编码：" + f.path};
        f.exit_code = core::kExitInvalid;
        return c;
    }
    f.changed = *encoded != bytes;
    c.encoded = std::move(*encoded);
    c.have_encoded = true;
    return c;
}

Converted newline_buffer(std::string display, const std::vector<std::byte>& bytes,
                         const std::optional<Encoding>& from_enc, Newline to_nl, bool from_directory) {
    Converted c;
    output::FileReport& f = c.file;
    f.path = std::move(display);
    f.newline_to = core::newline_name(to_nl);
    const auto d = core::detect(bytes);
    Encoding src{};
    if (!resolve_from(d, from_enc, src, f, from_directory)) {
        return c;
    }
    f.encoding = core::encoding_name(src);
    auto decoded = core::decode_to_utf8(bytes, src);
    if (!decoded.ok) {
        f.ok = false;
        f.error = output::ErrorInfo{"decode_error", decoded.error + "：" + f.path};
        f.exit_code = core::kExitInvalid;
        return c;
    }
    const auto from_nl = core::detect_newline(decoded.utf8);
    f.newline_from = core::newline_name(from_nl);
    const auto rewritten = core::rewrite_newlines(decoded.utf8, to_nl);
    auto encoded = core::encode_from_utf8(rewritten, src);
    if (!encoded) {
        f.ok = false;
        f.error = output::ErrorInfo{"decode_error", "无法按原编码写回：" + f.path};
        f.exit_code = core::kExitInvalid;
        return c;
    }
    f.changed = *encoded != bytes;
    c.encoded = std::move(*encoded);
    c.have_encoded = true;
    return c;
}

}  // namespace

output::Report exec_inspect(const GlobalOptions& opts, const std::vector<std::string>& arguments,
                            const std::optional<std::string>& expect_encoding,
                            const std::optional<std::string>& expect_newline, bool control_characters,
                            const std::vector<std::string>& exclude) {
    output::Report report;
    report.command = "inspect";
    if (!opts.files0_from && arguments.empty()) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "缺少路径参数（stdin 请显式使用 -）"};
        return report;
    }
    if (expect_encoding && !core::parse_encoding(*expect_encoding)) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "非法编码名：" + *expect_encoding};
        return report;
    }
    if (expect_newline && !core::parse_newline(*expect_newline)) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "非法换行名：" + *expect_newline};
        return report;
    }
    if (reject_dash_mix(report, classify_dash(arguments)) || !apply_exclude(report, exclude)) return report;
    std::vector<std::string> listed_paths;
    if (opts.files0_from && !read_paths(report, *opts.files0_from, arguments, listed_paths)) return report;
    const auto& paths = opts.files0_from ? listed_paths : arguments;
    for (const auto& p : paths) {
        if (!opts.files0_from && p == "-") {
            auto read = core::read_stdin_bytes();
            auto f = inspect_bytes("-", read.bytes, expect_encoding, expect_newline, control_characters);
            bump(report, f.exit_code);
            report.files.push_back(std::move(f));
            continue;
        }
        auto listed = core::list_targets(p, exclude);
        if (listed.failed_top) {
            auto f = fail_file(p, listed.top_code, listed.top_message, listed.top_exit);
            bump(report, f.exit_code);
            report.files.push_back(std::move(f));
            continue;
        }
        for (const auto& msg : listed.skip_messages) {
            std::cerr << "encx: " << msg << '\n';
            bump(report, listed.walk_exit);
        }
        if (listed.files.empty() && listed.walk_exit != core::kExitOk) {
            bump(report, listed.walk_exit);
        }
        for (const auto& item : listed.files) {
            auto read = core::read_all_bytes(item.open_utf8);
            if (!read.ok) {
                auto f = fail_read(item, read);
                bump(report, f.exit_code);
                report.files.push_back(std::move(f));
                continue;
            }
            auto f = inspect_bytes(item.display, read.bytes, expect_encoding, expect_newline, control_characters);
            bump(report, f.exit_code);
            report.files.push_back(std::move(f));
        }
        append_walk_failures(report, listed);
    }
    set_top_error_if_needed(report);
    return report;
}

output::Report exec_convert(const GlobalOptions& opts, const std::vector<std::string>& paths, std::string from,
                            std::string to, bool dry_run, bool backup, const std::vector<std::string>& exclude) {
    output::Report report;
    report.command = "convert";
    report.dry_run = dry_run;
    if (paths.empty()) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "缺少路径参数"};
        return report;
    }
    std::optional<Encoding> from_enc;
    if (from != "auto") {
        from_enc = core::parse_convert_encoding(from);
        if (!from_enc) {
            report.exit_code = core::kExitUsage;
            report.error = output::ErrorInfo{"usage_error", "非法编码名：" + from};
            return report;
        }
    }
    const auto to_enc = core::parse_convert_encoding(to);
    if (!to_enc) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "非法编码名：" + to};
        return report;
    }

    const auto dash = classify_dash(paths);
    if (reject_dash_mix(report, dash)) {
        return report;
    }
    if (reject_stdin_backup(report, dash, backup)) {
        return report;
    }
    if (!apply_exclude(report, exclude)) {
        return report;
    }

    auto apply_one = [&](Converted&& c, bool write_file, std::string_view open_utf8,
                         const std::vector<std::byte>& original) {
        if (c.file.ok && c.have_encoded && c.file.changed && !dry_run && write_file) {
            std::string err;
            if (backup && !core::write_backup(open_utf8, original, err)) {
                c.file.ok = false;
                c.file.changed = false;
                c.file.error = output::ErrorInfo{"io_error", err};
                c.file.exit_code = core::kExitNo;
            } else if (!core::atomic_write(open_utf8, c.encoded, err)) {
                c.file.ok = false;
                c.file.changed = false;
                c.file.error = output::ErrorInfo{"io_error", err};
                c.file.exit_code = core::kExitNo;
            }
        }
        bump(report, c.file.exit_code);
        report.files.push_back(std::move(c.file));
    };

    if (dash == DashMode::Stdin) {
        auto read = core::read_stdin_bytes();
        auto c = convert_buffer("-", read.bytes, from_enc, *to_enc, false);
        if (c.file.ok && c.have_encoded && !dry_run && !opts.json) {
            report.emit_filter_stdout = true;
            report.filter_stdout = std::move(c.encoded);
        }
        bump(report, c.file.exit_code);
        report.files.push_back(std::move(c.file));
        set_top_error_if_needed(report);
        return report;
    }

    for (const auto& p : paths) {
        auto listed = core::list_targets(p, exclude);
        if (listed.failed_top) {
            auto f = fail_file(p, listed.top_code, listed.top_message, listed.top_exit);
            bump(report, f.exit_code);
            report.files.push_back(std::move(f));
            continue;
        }
        for (const auto& msg : listed.skip_messages) {
            std::cerr << "encx: " << msg << '\n';
            bump(report, listed.walk_exit);
        }
        for (const auto& item : listed.files) {
            auto read = core::read_all_bytes(item.open_utf8);
            if (!read.ok) {
                auto f = fail_read(item, read);
                bump(report, f.exit_code);
                report.files.push_back(std::move(f));
                continue;
            }
            apply_one(convert_buffer(item.display, read.bytes, from_enc, *to_enc, item.from_directory), true,
                      item.open_utf8, read.bytes);
        }
        append_walk_failures(report, listed);
    }
    set_top_error_if_needed(report);
    return report;
}

output::Report exec_newline(const GlobalOptions& opts, const std::vector<std::string>& paths, std::string from,
                            std::string to, bool dry_run, bool backup, const std::vector<std::string>& exclude) {
    output::Report report;
    report.command = "newline";
    report.dry_run = dry_run;
    if (paths.empty()) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "缺少路径参数"};
        return report;
    }
    std::optional<Encoding> from_enc;
    if (from != "auto") {
        from_enc = core::parse_encoding(from);
        if (!from_enc) {
            report.exit_code = core::kExitUsage;
            report.error = output::ErrorInfo{"usage_error", "非法编码名：" + from};
            return report;
        }
    }
    const auto to_nl = core::parse_newline(to);
    if (!to_nl || *to_nl == Newline::Mixed || *to_nl == Newline::None) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "非法换行名：" + to};
        return report;
    }

    const auto dash = classify_dash(paths);
    if (reject_dash_mix(report, dash)) {
        return report;
    }
    if (reject_stdin_backup(report, dash, backup)) {
        return report;
    }
    if (!apply_exclude(report, exclude)) {
        return report;
    }

    auto apply_one = [&](Converted&& c, bool write_file, std::string_view open_utf8,
                         const std::vector<std::byte>& original) {
        if (c.file.ok && c.have_encoded && c.file.changed && !dry_run && write_file) {
            std::string err;
            if (backup && !core::write_backup(open_utf8, original, err)) {
                c.file.ok = false;
                c.file.changed = false;
                c.file.error = output::ErrorInfo{"io_error", err};
                c.file.exit_code = core::kExitNo;
            } else if (!core::atomic_write(open_utf8, c.encoded, err)) {
                c.file.ok = false;
                c.file.changed = false;
                c.file.error = output::ErrorInfo{"io_error", err};
                c.file.exit_code = core::kExitNo;
            }
        }
        bump(report, c.file.exit_code);
        report.files.push_back(std::move(c.file));
    };

    if (dash == DashMode::Stdin) {
        auto read = core::read_stdin_bytes();
        auto c = newline_buffer("-", read.bytes, from_enc, *to_nl, false);
        if (c.file.ok && c.have_encoded && !dry_run && !opts.json) {
            report.emit_filter_stdout = true;
            report.filter_stdout = std::move(c.encoded);
        }
        bump(report, c.file.exit_code);
        report.files.push_back(std::move(c.file));
        set_top_error_if_needed(report);
        return report;
    }

    for (const auto& p : paths) {
        auto listed = core::list_targets(p, exclude);
        if (listed.failed_top) {
            auto f = fail_file(p, listed.top_code, listed.top_message, listed.top_exit);
            bump(report, f.exit_code);
            report.files.push_back(std::move(f));
            continue;
        }
        for (const auto& msg : listed.skip_messages) {
            std::cerr << "encx: " << msg << '\n';
            bump(report, listed.walk_exit);
        }
        for (const auto& item : listed.files) {
            auto read = core::read_all_bytes(item.open_utf8);
            if (!read.ok) {
                auto f = fail_read(item, read);
                bump(report, f.exit_code);
                report.files.push_back(std::move(f));
                continue;
            }
            apply_one(newline_buffer(item.display, read.bytes, from_enc, *to_nl, item.from_directory), true,
                      item.open_utf8, read.bytes);
        }
        append_walk_failures(report, listed);
    }
    set_top_error_if_needed(report);
    return report;
}

output::Report exec_find(const GlobalOptions& opts, const std::vector<std::string>& arguments,
                         std::string not_encoding, const std::vector<std::string>& exclude) {
    output::Report report;
    report.command = "find";
    const auto parsed = core::parse_encoding(not_encoding);
    if (!parsed) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "find --not 只接受白名单编码"};
        return report;
    }
    // 与 inspect 同一套 canonical。binary / unknown 的 encoding 为空，不等于任何白名单名。
    const std::string want = core::encoding_name(*parsed);
    report.not_encoding = want;

    if (!opts.files0_from && arguments.empty()) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "缺少路径参数"};
        return report;
    }
    if (reject_dash_mix(report, classify_dash(arguments)) || !apply_exclude(report, exclude)) return report;
    std::vector<std::string> listed_paths;
    if (opts.files0_from && !read_paths(report, *opts.files0_from, arguments, listed_paths)) return report;
    const auto& paths = opts.files0_from ? listed_paths : arguments;
    for (const auto& p : paths) {
        if (!opts.files0_from && p == "-") {
            auto read = core::read_stdin_bytes();
            auto f = inspect_bytes("-", read.bytes, std::nullopt, std::nullopt, false);
            const bool hit = !f.encoding || *f.encoding != want;
            if (!hit) {
                continue;
            }
            ++report.match_count;
            bump(report, core::kExitNo);
            report.files.push_back(std::move(f));
            continue;
        }
        auto listed = core::list_targets(p, exclude);
        if (listed.failed_top) {
            auto f = fail_file(p, listed.top_code, listed.top_message, listed.top_exit);
            bump(report, f.exit_code);
            report.files.push_back(std::move(f));
            continue;
        }
        for (const auto& msg : listed.skip_messages) {
            std::cerr << "encx: " << msg << '\n';
            bump(report, listed.walk_exit);
        }
        if (listed.files.empty() && listed.walk_exit != core::kExitOk) {
            bump(report, listed.walk_exit);
        }
        for (const auto& item : listed.files) {
            auto read = core::read_all_bytes(item.open_utf8);
            if (!read.ok) {
                auto f = fail_read(item, read);
                bump(report, f.exit_code);
                report.files.push_back(std::move(f));
                continue;
            }
            auto f = inspect_bytes(item.display, read.bytes, std::nullopt, std::nullopt, false);
            // 命中：inspect 的 canonical 严格不等于 --not（空 encoding 视为不等于）。
            const bool hit = !f.encoding || *f.encoding != want;
            if (!hit) {
                continue;
            }
            ++report.match_count;
            bump(report, core::kExitNo);
            report.files.push_back(std::move(f));
        }
        append_walk_failures(report, listed);
    }
    set_top_error_if_needed(report);
    if (!report.error && report.match_count > 0) {
        report.error = output::ErrorInfo{"not_utf8",
                                         "发现 " + std::to_string(report.match_count) + " 个非 " + want + " 文件"};
    }
    return report;
}

}  // namespace encx::cli
