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

ManifestWalk walk_manifest(std::string_view root_utf8, Algorithm algorithm);

}  // namespace hashx::core
