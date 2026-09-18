#pragma once

#include "algorithm.hpp"
#include "exit_codes.hpp"

#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace hashx::core {

struct ManifestFile {
    std::string path;
    std::uint64_t size = 0;
    std::string hash;
};

struct ManifestSkip {
    std::string path;
    std::string code;
    std::string message;
};

struct ManifestWalk {
    std::string root;
    std::vector<ManifestFile> files;
    std::vector<ManifestSkip> errors;
    int exit_code = kExitOk;
    std::string top_code;
    std::string top_message;
};

// 按 UTF-8 字节序排序（可单测）。
void sort_manifest_files(std::vector<ManifestFile>& files);
void sort_rel_paths(std::vector<std::string>& paths);

struct ListedFiles {
    std::vector<std::string> paths;  // 相对 root、`/` 分隔，已排序
    std::vector<ManifestSkip> errors;
    int exit_code = kExitOk;
    std::string top_code;
    std::string top_message;
};

// 列出 root 下普通文件相对路径，不哈希。缺省不跟随目录链接；follow 时进入并按祖先链判环。
// root 不是目录时 paths 为空。
ListedFiles list_regular_relpaths(std::string_view root_utf8, bool follow = false);

ManifestWalk walk_manifest(std::string_view root_utf8, Algorithm algorithm, bool follow = false);

}  // namespace hashx::core
