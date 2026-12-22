#pragma once

#include "algorithm.hpp"
#include "exit_codes.hpp"
#include "progress.hpp"
#include "disk_rows.hpp"

#include <cstdint>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace hashx::core {

struct ManifestFile {
    std::string path;
    std::uint64_t size = 0;
    std::string hash;
};
inline auto row_fields(ManifestFile& row) { return std::tie(row.path, row.size, row.hash); }

struct ManifestSkip {
    std::string path;
    std::string code;
    std::string message;
};
inline auto row_fields(ManifestSkip& row) { return std::tie(row.path, row.code, row.message); }

struct ManifestWalk {
    std::string root;
    DiskRows<ManifestFile> files;
    DiskRows<ManifestSkip> errors;
    int exit_code = kExitOk;
    std::string top_code;
    std::string top_message;
};

// 按 UTF-8 字节序排序（可单测）。
void sort_manifest_files(std::vector<ManifestFile>& files);
inline void sort_manifest_files(DiskRows<ManifestFile>& files) { files.sort_by_path(); }
void sort_rel_paths(std::vector<std::string>& paths);
inline void sort_rel_paths(DiskRows<std::string>& paths) { paths.sort_by_path(); }

struct ListedFiles {
    DiskRows<std::string> paths;  // 相对 root、`/` 分隔，已排序
    DiskRows<ManifestSkip> errors;
    int exit_code = kExitOk;
    std::string top_code;
    std::string top_message;
};

enum class WalkPurpose { enumerate, verify };

// 列出 root 下普通文件相对路径，不哈希。缺省不跟随目录链接；follow 时进入并按祖先链判环。
// exclude 非空时，相对 root、分隔符归一为 / 的路径命中则跳过；目录命中则不入队（整棵子树剪枝）。
// 扫描根自身不参与匹配。严格核对要求目录根，纯文件清单不把跳过目录链接视为扫描错误。
ListedFiles list_regular_relpaths(std::string_view root_utf8, bool follow = false,
                                  std::span<const std::string> exclude = {}, DiskRows<std::string>* directories = nullptr,
                                  WalkPurpose purpose = WalkPurpose::enumerate);

struct ManifestInput {
    std::string path;
    std::string open_path;
};
inline auto row_fields(ManifestInput& row) { return std::tie(row.path, row.open_path); }

struct ManifestPlan {
    ManifestWalk report;
    DiskRows<ManifestInput> inputs;
    std::optional<std::uint64_t> total_bytes;
};

ManifestPlan prepare_manifest(std::string_view root_utf8, bool follow, std::span<const std::string> exclude,
                              bool measure, DiskRows<std::string>* directories = nullptr);
ManifestWalk hash_manifest(ManifestPlan plan, Algorithm algorithm, ProgressTracker& progress);

// 单文件 root 是扫描根，不参与 exclude。
ManifestWalk walk_manifest(std::string_view root_utf8, Algorithm algorithm, bool follow = false,
                           std::span<const std::string> exclude = {}, const ProgressCallback& progress = {},
                           DiskRows<std::string>* directories = nullptr);

}  // namespace hashx::core
