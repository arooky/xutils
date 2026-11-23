#pragma once

#include "algorithm.hpp"
#include "exit_codes.hpp"
#include "walk.hpp"
#include "disk_groups.hpp"

#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace hashx::core {

struct DuplicateGroup {
    std::string hash;
    std::vector<std::string> paths;
};

struct DuplicatesWalk {
    std::string root;
    bool quick = false;
    GroupedPaths groups;
    DiskRows<ManifestSkip> errors;
    int exit_code = kExitOk;
    std::string top_code;
    std::string top_message;
};

// 组按 hash 字节序；组内 paths 按 UTF-8 字节序（可单测）。
void sort_duplicate_groups(std::vector<DuplicateGroup>& groups);

// 按内容哈希聚合重复普通文件。follow 恒为 false（不跟随目录链接）。
// quick：先拒绝指向非普通文件的符号链接，再按 size 分桶，同 size 才哈希。读文件是 I/O。
// exclude 命中的文件不参与分桶和哈希；命中的目录整棵剪枝。
DuplicatesWalk find_duplicates(std::string_view root_utf8, Algorithm algorithm, bool quick,
                               std::span<const std::string> exclude = {}, const ProgressCallback& progress = {});

}  // namespace hashx::core
