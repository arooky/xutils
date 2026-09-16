#pragma once

#include "exit_codes.hpp"

#include <filesystem>
#include <string>
#include <string_view>

namespace hashx::core {

enum class PathKind {
    RegularFile,   // 可哈希的普通文件（含跟随后的文件符号链接）
    Directory,     // 目录，或目录符号链接 / junction
    Missing,
    Permission,
    IoError,
    Empty,  // 空字符串路径
};

struct PathInfo {
    PathKind kind = PathKind::Missing;
    std::filesystem::path native;
    std::string message;
    int exit_code = kExitNotFound;
};

std::filesystem::path utf8_to_path(std::string_view utf8);

// 探测路径种类。file 符号链接跟随目标；目录链接 / junction 归为 Directory。
PathInfo inspect_path(std::string_view utf8);

bool is_directory_link(const std::filesystem::path& path);

std::string generic_relative_utf8(const std::filesystem::path& path, const std::filesystem::path& root);

}  // namespace hashx::core
