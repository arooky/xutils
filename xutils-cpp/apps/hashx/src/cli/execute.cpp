#include "execute.hpp"

#include "core/algorithm.hpp"
#include "core/diff.hpp"
#include "core/duplicates.hpp"
#include "core/exit_codes.hpp"
#include "core/files_from.hpp"
#include "core/file_input.hpp"
#include "core/fsx.hpp"
#include "core/glob.hpp"
#include "core/gnu_checksum.hpp"
#include "core/hash_file.hpp"
#include "core/stream_read.hpp"
#include "core/walk.hpp"
#include "output/envelope.hpp"

#include <algorithm>
#include <cctype>
#include <chrono>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <optional>
#include <span>
#include <unordered_set>
#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

namespace hashx::cli {
namespace {

core::Algorithm require_algo(const std::string& name) {
    auto a = core::parse_algorithm(name);
    return a.value_or(core::Algorithm::Sha256);
}

std::string canon_algo(const std::string& name) {
    return core::algorithm_name(require_algo(name));
}

std::optional<std::string> first_bad_exclude(std::span<const std::string> exclude) {
    for (const auto& pattern : exclude) {
        const auto msg = core::validate_exclude_pattern(pattern);
        if (!msg.empty()) {
            return msg;
        }
    }
    return std::nullopt;
}

bool ascii_ieq(std::string_view a, std::string_view b) {
    if (a.size() != b.size()) {
        return false;
    }
    for (size_t i = 0; i < a.size(); ++i) {
        const auto ca = static_cast<unsigned char>(a[i]);
        const auto cb = static_cast<unsigned char>(b[i]);
        if (std::tolower(ca) != std::tolower(cb)) {
            return false;
        }
    }
    return true;
}

output::FileEntry to_entry(const core::FileHash& h) {
    output::FileEntry e;
    e.path = h.path;
    e.size = h.size;
    e.hash = h.hash;
    e.ok = h.ok;
    if (!h.ok) {
        e.error = output::ErrorInfo{h.error_code, h.error_message};
    }
    return e;
}

std::string progress_path(const std::string& path) {
    auto native = core::utf8_to_path(path);
    if (native.is_absolute()) {
        std::error_code ec;
        const auto cwd = std::filesystem::current_path(ec);
        auto relative = ec ? std::filesystem::path{} : native.lexically_relative(cwd);
        native = relative.empty() ? native.filename() : std::move(relative);
    }
    const auto bytes = native.generic_u8string();
    return {reinterpret_cast<const char*>(bytes.data()), bytes.size()};
}

void maybe_verbose_file(const GlobalOptions& opts, const core::FileHash& h,
                        std::chrono::steady_clock::duration elapsed) {
    if (opts.quiet || opts.verbose <= 0 || opts.json) {
        return;
    }
    if (opts.clear_progress) {
        opts.clear_progress();
    }
    auto& err = opts.diagnostics ? *opts.diagnostics : std::cerr;
    const auto ms = std::chrono::duration_cast<std::chrono::milliseconds>(elapsed).count();
    err << "hashx: " << h.path;
    if (h.size) {
        err << " size=" << *h.size;
    }
    err << " " << ms << "ms";
    if (opts.verbose >= 2 && h.size) {
        err << " hashed=" << *h.size << "B";
    }
    err << '\n';
}

}  // namespace

template<class Paths> output::HashReport exec_hash_sequence(const GlobalOptions& opts, const Paths& paths) {
    output::HashReport report;
    report.algorithm = canon_algo(opts.algorithm);
    const auto algo = require_algo(opts.algorithm);
    int max_exit = core::kExitOk;
    std::optional<std::uint64_t> total = 0;
    if (opts.progress_callback) {
        for (const auto& p : paths) {
            core::add_total(total, p == "-" ? std::nullopt
                : core::regular_file_size(core::utf8_to_path(p)));
        }
    }
    core::ProgressTracker progress(opts.progress_callback, paths.size(), total);
    for (const auto& p : paths) {
        const auto t0 = std::chrono::steady_clock::now();
        const auto callback = progress.begin(opts.progress_callback ? progress_path(p) : p);
        core::FileHash hashed = (p == "-") ? core::hash_stdin(algo, callback)
                                           : core::hash_file_path(p, algo, callback);
        progress.finish();
        maybe_verbose_file(opts, hashed, std::chrono::steady_clock::now() - t0);
        max_exit = std::max(max_exit, hashed.exit_code);
        report.files.push_back(to_entry(hashed));
    }
    std::optional<output::ErrorInfo> first_fail;
    std::uint64_t ok_count = 0;
    for (const auto& f : report.files) {
        if (f.ok) {
            ++ok_count;
        } else if (!first_fail && f.error) {
            first_fail = f.error;
        }
    }
    report.exit_code = max_exit;
    if (max_exit == 0) {
        return report;
    }
    if (report.files.size() == 1 && first_fail) {
        report.error = first_fail;
        return report;
    }
    if (ok_count > 0) {
        report.error = output::ErrorInfo{"partial_failure", "部分路径哈希失败"};
    } else if (first_fail) {
        report.error = first_fail;
    } else {
        report.error = output::ErrorInfo{"partial_failure", "哈希失败"};
    }
    return report;
}

output::HashReport exec_hash(const GlobalOptions& opts, const std::vector<std::string>& paths) {
    return exec_hash_sequence(opts, paths);
}

output::HashReport exec_hash_from_list(const GlobalOptions& opts, const core::FilesFromList& list) {
    if (!list.ok) {
        output::HashReport report;
        report.algorithm = canon_algo(opts.algorithm);
        report.exit_code = list.exit_code;
        report.suppress_result = true;
        report.error = output::ErrorInfo{list.error_code, list.error_message};
        return report;
    }
    return exec_hash_sequence(opts, list.paths);
}

output::HashReport exec_hash_files_from(const GlobalOptions& opts, const std::string& source) {
    return exec_hash_from_list(opts, core::load_files_from(source));
}

output::HashReport exec_hash_files0_from(const GlobalOptions& opts, const std::string& source) {
    return exec_hash_from_list(opts, core::load_files0_from(source));
}

output::CompareReport exec_compare(const GlobalOptions& opts, const std::string& left, const std::string& right,
                                   bool fast) {
    output::CompareReport report;
    report.algorithm = canon_algo(opts.algorithm);
    if (left == "-" && right == "-") {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "compare 至多一侧为 -"};
        return report;
    }
    if (left.empty() || right.empty()) {
        report.exit_code = core::kExitInvalid;
        report.error = output::ErrorInfo{"invalid_input", "路径为空"};
        return report;
    }
    const auto algo = require_algo(opts.algorithm);

    auto fail_from = [&](const core::FileHash& h) {
        report.exit_code = h.exit_code;
        report.error = output::ErrorInfo{h.error_code, h.error_message};
        return report;
    };

    std::optional<std::uint64_t> total = 0;
    if (opts.progress_callback) {
        for (const auto& p : {left, right}) {
            core::add_total(total, p == "-" ? std::nullopt
                : core::regular_file_size(core::utf8_to_path(p)));
        }
    }
    core::ProgressTracker progress(opts.progress_callback, 2, total);
    auto hash_side = [&](const std::string& p) {
        const auto callback = progress.begin(opts.progress_callback ? progress_path(p) : p);
        auto hashed = (p == "-") ? core::hash_stdin(algo, callback) : core::hash_file_path(p, algo, callback);
        progress.finish();
        return hashed;
    };

    auto inspect_fail = [&](const std::string& p, const core::PathInfo& info) {
        core::FileHash h;
        h.path = p;
        h.ok = false;
        h.exit_code = info.exit_code;
        h.error_code = core::kind_error_code(info.exit_code);
        if (info.kind == core::PathKind::Empty || info.kind == core::PathKind::NotRegular) {
            h.error_code = "invalid_input";
        }
        h.error_message = info.message;
        return fail_from(h);
    };

    // --fast：两侧均为普通文件且 size 不同则不再哈希
    if (fast && left != "-" && right != "-") {
        const auto li = core::inspect_path(left);
        if (li.kind != core::PathKind::RegularFile) {
            return inspect_fail(left, li);
        }
        const auto ri = core::inspect_path(right);
        if (ri.kind != core::PathKind::RegularFile) {
            return inspect_fail(right, ri);
        }
        const auto ls = core::regular_file_size(li.native);
        const auto rs = core::regular_file_size(ri.native);
        if (ls && rs && *ls != *rs) {
            report.left = output::CompareSide{left, *ls, std::nullopt};
            report.right = output::CompareSide{right, *rs, std::nullopt};
            report.equal = false;
            report.exit_code = core::kExitNo;
            report.error = output::ErrorInfo{"not_equal", "文件内容不一致"};
            return report;
        }
    }

    // fail-fast：任一侧无法得出哈希则不比较
    const auto lh = hash_side(left);
    if (!lh.ok) {
        return fail_from(lh);
    }
    const auto rh = hash_side(right);
    if (!rh.ok) {
        return fail_from(rh);
    }
    report.left = output::CompareSide{lh.path, lh.size.value_or(0), lh.hash};
    report.right = output::CompareSide{rh.path, rh.size.value_or(0), rh.hash};
    const bool eq = *lh.hash == *rh.hash;
    report.equal = eq;
    if (eq) {
        report.exit_code = core::kExitOk;
    } else {
        report.exit_code = core::kExitNo;
        report.error = output::ErrorInfo{"not_equal", "文件内容不一致"};
    }
    return report;
}

output::ManifestReport exec_manifest(const GlobalOptions& opts, const std::string& root, bool follow,
                                     std::span<const std::string> exclude) {
    output::ManifestReport report;
    report.algorithm = canon_algo(opts.algorithm);
    report.root = root;
    if (const auto bad = first_bad_exclude(exclude)) {
        report.exit_code = core::kExitInvalid;
        report.error = output::ErrorInfo{"invalid_exclude", *bad};
        return report;
    }
    const auto walked = core::walk_manifest(root, require_algo(opts.algorithm), follow, exclude, opts.progress_callback);
    report.exit_code = walked.exit_code;
    report.root = walked.root;
    for (const auto& f : walked.files) {
        report.files.push_back(output::ManifestFileJson{f.path, f.size, f.hash});
    }
    for (const auto& e : walked.errors) {
        report.errors.push_back(output::ManifestSkipJson{e.path, e.code, e.message});
    }
    if (walked.exit_code != 0) {
        if (!walked.top_code.empty()) {
            report.error = output::ErrorInfo{walked.top_code, walked.top_message};
        } else {
            report.error = output::ErrorInfo{"partial_failure", "存在被跳过的子项"};
        }
    }
    return report;
}

output::VerifyReport exec_verify(const GlobalOptions& opts, const std::string& manifest_file,
                                 const std::string& root_override, bool has_root_override, bool strict,
                                 std::span<const std::string> exclude) {
    output::VerifyReport report;
    report.manifest = manifest_file;
    if (!exclude.empty() && !strict) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "verify 的 --exclude 只能与 --strict 同用"};
        return report;
    }
    if (const auto bad = first_bad_exclude(exclude)) {
        report.exit_code = core::kExitInvalid;
        report.error = output::ErrorInfo{"invalid_exclude", *bad};
        return report;
    }
    if (manifest_file.empty()) {
        report.exit_code = core::kExitInvalid;
        report.error = output::ErrorInfo{"invalid_input", "路径为空"};
        return report;
    }

    output::ParsedManifest parsed;
    bool from_gnu = false;
    const auto parse_input = [&](std::istream& input) {
        // 只缓冲单个字段/记录；格式探测无需保留任意长度的前导空白。
        if (input.peek() == 0xEF) {
            if (input.get() != 0xEF || input.get() != 0xBB || input.get() != 0xBF) {
                return output::ParsedManifest{false, "invalid_manifest", "清单开头不是合法 UTF-8 BOM", {}};
            }
        }
        bool bad_gnu_prefix = false, cr = false;
        while (input.peek() == ' ' || input.peek() == '\t' || input.peek() == '\r' || input.peek() == '\n') {
            const int c = input.get();
            if (c == ' ' || c == '\t' || (cr && c != '\n')) bad_gnu_prefix = true;
            cr = c == '\r';
        }
        if (input.peek() == '{') return output::parse_manifest_stream(input);
        if (input.bad()) return output::ParsedManifest{false, "io_error", "读取清单失败", {}};
        from_gnu = true;
        if (bad_gnu_prefix || cr) return output::ParsedManifest{false, "invalid_manifest", "GNU 清单行不是合法校验和格式", {}};
        auto gnu = core::parse_gnu_checksum_stream(input);
        output::ParsedManifest result;
        result.ok = gnu.ok; result.error_code = gnu.error_code; result.error_message = gnu.error_message;
        result.report.algorithm = gnu.file.algorithm; result.report.root = ".";
        if (gnu.ok) for (const auto& row : gnu.file.files) result.report.files.push_back({row.path, 0, row.hash});
        return result;
    };
    if (manifest_file == "-") {
#ifdef _WIN32
        _setmode(_fileno(stdin), _O_BINARY);
#endif
        parsed = parse_input(std::cin);
    } else {
        const auto info = core::inspect_path(manifest_file);
        if (info.kind != core::PathKind::RegularFile) {
            report.exit_code = info.exit_code;
            std::string code = "invalid_input";
            if (info.kind == core::PathKind::Missing) code = "not_found";
            else if (info.kind == core::PathKind::Permission) code = "permission_denied";
            else if (info.kind == core::PathKind::Directory) code = "invalid_manifest";
            report.error = output::ErrorInfo{code, info.message};
            return report;
        }
        core::FileInput input(info.native);
        if (!input.ok()) {
            report.exit_code = input.exit_code;
            report.error = output::ErrorInfo{input.error_code, "无法读取普通清单文件：" + manifest_file};
            return report;
        }
        parsed = parse_input(input.stream());
    }
    if (!parsed.ok) {
        report.exit_code = parsed.error_code == "io_error" ? core::kExitNo : core::kExitInvalid;
        report.suppress_result = parsed.error_code == "io_error";
        report.error = output::ErrorInfo{parsed.error_code, parsed.error_message};
        return report;
    }
    if (opts.algorithm_explicit && !ascii_ieq(opts.algorithm, parsed.report.algorithm)) {
        // GNU 64 hex 推导为 sha256；与 blake3 同长，显式 --algorithm blake3 以 flag 为准。
        const bool gnu_blake3_alias = from_gnu && ascii_ieq(parsed.report.algorithm, "sha256") &&
                                      ascii_ieq(opts.algorithm, "blake3");
        if (!gnu_blake3_alias) {
            report.exit_code = core::kExitUsage;
            report.error = output::ErrorInfo{"usage_error", "--algorithm 与清单内算法不一致"};
            return report;
        }
        parsed.report.algorithm = "blake3";
    }

    report.algorithm = parsed.report.algorithm;
    const auto algo = require_algo(parsed.report.algorithm);
    report.root = has_root_override ? root_override : parsed.report.root;

    namespace fs = std::filesystem;
    const auto root_path = core::utf8_to_path(report.root);

    std::optional<std::uint64_t> total = manifest_file == "-" ? std::nullopt
                                                           : std::optional<std::uint64_t>(0);
    if (opts.progress_callback && total) {
        for (const auto& item : parsed.report.files) {
            core::add_total(total, core::regular_file_size(root_path / core::utf8_to_path(item.path)));
        }
    }
    core::ProgressTracker progress(opts.progress_callback, parsed.report.files.size(), total);
    for (const auto& item : parsed.report.files) {
        output::VerifyFileJson row;
        row.path = item.path;
        row.expected = item.hash;
        ++report.checked;
        fs::path rel = core::utf8_to_path(item.path);
        const auto actual_path = root_path / rel;
#ifdef _WIN32
        auto u8 = actual_path.u8string();
        const std::string open_utf8(reinterpret_cast<const char*>(u8.data()), u8.size());
#else
        const std::string open_utf8 = actual_path.string();
#endif
        const auto hashed = core::hash_file_path(open_utf8, algo, progress.begin(item.path));
        progress.finish();
        if (!hashed.ok) {
            if (hashed.exit_code == core::kExitNotFound) {
                row.status = "missing";
                ++report.missing;
            } else {
                row.status = "error";
                row.error = output::ErrorInfo{hashed.error_code, hashed.error_message};
                ++report.errored;
            }
        } else if (hashed.hash && ascii_ieq(*hashed.hash, item.hash)) {
            row.status = "match";
            row.actual = hashed.hash;
            ++report.matched;
        } else {
            row.status = "mismatch";
            row.actual = hashed.hash;
            ++report.mismatched;
        }
        report.files.push_back(std::move(row));
    }

    if (strict) {
        const auto listed = core::list_regular_relpaths(report.root, false, exclude);
        for (const auto& rel : listed.paths) {
            if (parsed.report.files.contains(rel)) {
                continue;
            }
            output::VerifyFileJson row;
            row.path = rel;
            row.status = "extra";
            row.error = output::ErrorInfo{"extra", "清单未收录的多余文件"};
            ++report.extra;
            report.files.push_back(std::move(row));
        }
    }

    if (report.mismatched + report.missing + report.errored + report.extra > 0) {
        report.exit_code = core::kExitNo;
        report.error = output::ErrorInfo{"verify_failed", "清单核对未全部通过"};
    } else {
        report.exit_code = core::kExitOk;
    }
    return report;
}

output::DuplicatesReport exec_duplicates(const GlobalOptions& opts, const std::string& root, bool quick,
                                         std::span<const std::string> exclude) {
    output::DuplicatesReport report;
    report.algorithm = canon_algo(opts.algorithm);
    report.root = root;
    report.quick = quick;
    if (const auto bad = first_bad_exclude(exclude)) {
        report.exit_code = core::kExitInvalid;
        report.error = output::ErrorInfo{"invalid_exclude", *bad};
        return report;
    }
    const auto walked = core::find_duplicates(root, require_algo(opts.algorithm), quick, exclude, opts.progress_callback);
    report.exit_code = walked.exit_code;
    report.root = walked.root;
    report.quick = walked.quick;
    report.groups = walked.groups;
    for (const auto& e : walked.errors) {
        report.errors.push_back(output::ManifestSkipJson{e.path, e.code, e.message});
    }
    if (walked.exit_code != 0) {
        if (!walked.top_code.empty()) {
            report.error = output::ErrorInfo{walked.top_code, walked.top_message};
        } else {
            report.error = output::ErrorInfo{"partial_failure", "存在被跳过的子项"};
        }
    }
    return report;
}

output::DiffReport exec_diff(const GlobalOptions& opts, const std::string& left, const std::string& right,
                             std::span<const std::string> exclude) {
    output::DiffReport report;
    report.algorithm = canon_algo(opts.algorithm);
    report.left = left;
    report.right = right;
    if (const auto bad = first_bad_exclude(exclude)) {
        report.exit_code = core::kExitInvalid;
        report.error = output::ErrorInfo{"invalid_exclude", *bad};
        return report;
    }
    const auto walked = core::diff_trees(left, right, require_algo(opts.algorithm), exclude, opts.progress_callback);
    report.exit_code = walked.exit_code;
    report.left = walked.left;
    report.right = walked.right;
    report.added = walked.added;
    report.removed = walked.removed;
    for (const auto& c : walked.changed) {
        report.changed.push_back(output::ChangedFileJson{c.path, c.left_hash, c.right_hash});
    }
    for (const auto& e : walked.errors) {
        report.errors.push_back(output::ManifestSkipJson{e.path, e.code, e.message});
    }
    if (walked.exit_code != 0) {
        if (!walked.top_code.empty()) {
            report.error = output::ErrorInfo{walked.top_code, walked.top_message};
        } else {
            report.error = output::ErrorInfo{"partial_failure", "存在被跳过的子项"};
        }
    }
    return report;
}

}  // namespace hashx::cli
