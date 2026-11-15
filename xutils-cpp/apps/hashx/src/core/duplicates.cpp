#include "duplicates.hpp"

#include "fsx.hpp"
#include "hash_file.hpp"

#include <algorithm>
#include <cstdint>
#include <filesystem>
#include <map>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace hashx::core {
namespace {

std::string path_to_utf8(const std::filesystem::path& p) {
#ifdef _WIN32
    auto u8 = p.u8string();
    return std::string(reinterpret_cast<const char*>(u8.data()), u8.size());
#else
    return p.string();
#endif
}

bool utf8_less(std::string_view a, std::string_view b) {
    return std::lexicographical_compare(a.begin(), a.end(), b.begin(), b.end(),
                                        [](unsigned char x, unsigned char y) { return x < y; });
}

}  // namespace

void sort_duplicate_groups(std::vector<DuplicateGroup>& groups) {
    for (auto& g : groups) {
        sort_rel_paths(g.paths);
    }
    std::sort(groups.begin(), groups.end(), [](const DuplicateGroup& a, const DuplicateGroup& b) {
        return utf8_less(a.hash, b.hash);
    });
}

DuplicatesWalk find_duplicates(std::string_view root_utf8, Algorithm algorithm, bool quick,
                               std::span<const std::string> exclude, const ProgressCallback& callback) {
    DuplicatesWalk out;
    out.root = std::string(root_utf8);
    out.quick = quick;
    if (root_utf8.empty()) {
        out.exit_code = kExitInvalid;
        out.top_code = "invalid_input";
        out.top_message = "路径为空";
        return out;
    }

    const auto listed = list_regular_relpaths(root_utf8, false, exclude);
    out.exit_code = listed.exit_code;
    out.top_code = listed.top_code;
    out.top_message = listed.top_message;
    out.errors = listed.errors;
    if (listed.exit_code == kExitInvalid || listed.exit_code == kExitNotFound ||
        listed.exit_code == kExitPermission) {
        return out;
    }

    const auto root_path = utf8_to_path(root_utf8);
    std::map<std::uint64_t, std::vector<std::string>> by_size;
    for (const auto& rel : listed.paths) {
        const auto native = root_path / utf8_to_path(rel);
        // 先判定类型再按 size 分桶。FIFO 等非普通文件的 file_size 会失败，
        // 若先分桶就会记成 io_error；--quick 在 size 唯一时还会直接跳过，漏掉拒绝。
        // inspect_path 只用 status，不打开。
        const auto info = inspect_path(path_to_utf8(native));
        if (info.kind == PathKind::NotRegular) {
            out.errors.push_back(ManifestSkip{rel, "invalid_input", info.message});
            out.exit_code = std::max(out.exit_code, kExitNo);
            continue;
        }
        const auto sz = regular_file_size(native);
        if (!sz) {
            out.errors.push_back(ManifestSkip{rel, "io_error", "无法读取大小：" + rel});
            out.exit_code = std::max(out.exit_code, kExitNo);
            continue;
        }
        by_size[*sz].push_back(rel);
    }

    std::uint64_t total_files = 0;
    std::optional<std::uint64_t> total_bytes = 0;
    for (const auto& [size, paths] : by_size) {
        if (quick && paths.size() < 2) {
            continue;
        }
        total_files += paths.size();
        for (std::size_t i = 0; i < paths.size(); ++i) {
            add_total(total_bytes, size);
        }
    }
    ProgressTracker progress(callback, total_files, total_bytes);
    std::map<std::string, std::vector<std::string>> by_hash;
    for (const auto& [size, paths] : by_size) {
        if (quick && paths.size() < 2) {
            continue;
        }
        for (const auto& rel : paths) {
            const auto native = root_path / utf8_to_path(rel);
            const auto hashed = hash_file_path(path_to_utf8(native), algorithm, progress.begin(rel));
            progress.finish();
            if (!hashed.ok) {
                const auto code = hashed.error_code.empty() ? std::string("io_error") : hashed.error_code;
                out.errors.push_back(ManifestSkip{rel, code, hashed.error_message});
                out.exit_code = std::max(out.exit_code, kExitNo);
                continue;
            }
            by_hash[hashed.hash.value_or("")].push_back(rel);
        }
    }

    for (auto& [hash, paths] : by_hash) {
        if (paths.size() < 2) {
            continue;
        }
        DuplicateGroup g;
        g.hash = hash;
        g.paths = std::move(paths);
        out.groups.push_back(std::move(g));
    }
    sort_duplicate_groups(out.groups);
    if (!out.errors.empty() && out.exit_code == kExitOk) {
        out.exit_code = kExitNo;
    }
    return out;
}

}  // namespace hashx::core
