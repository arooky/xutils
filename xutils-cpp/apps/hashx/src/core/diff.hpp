#pragma once

#include "algorithm.hpp"
#include "exit_codes.hpp"
#include "walk.hpp"

#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace hashx::core {

struct ChangedFile {
    std::string path;
    std::string left_hash;
    std::string right_hash;
};
inline auto row_fields(ChangedFile& row) { return std::tie(row.path, row.left_hash, row.right_hash); }

struct TreeDiff {
    std::string left;
    std::string right;
    DiskRows<std::string> added;
    DiskRows<std::string> removed;
    DiskRows<ChangedFile> changed;
    DiskRows<ManifestSkip> errors;
    int exit_code = kExitOk;
    std::string top_code;
    std::string top_message;
};

// 三类路径均按 UTF-8 字节序（可单测）。
void sort_tree_diff(TreeDiff& diff);

// 按相对路径 + 内容哈希比较两棵树。follow 恒为 false（不跟随目录链接）。读文件是 I/O。
// 两侧使用同一组 exclude。
TreeDiff diff_trees(std::string_view left_utf8, std::string_view right_utf8, Algorithm algorithm,
                    std::span<const std::string> exclude = {}, const ProgressCallback& progress = {});

}  // namespace hashx::core
