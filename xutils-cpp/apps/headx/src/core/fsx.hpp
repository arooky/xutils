#pragma once

#include "exit_codes.hpp"

#include <filesystem>
#include <string>
#include <string_view>

namespace headx::core {

enum class PathKind {
    RegularFile,
    Directory,
    Missing,
    Permission,
    IoError,
    Empty,
    NotRegular,  // FIFO、socket、字符/块设备等；含指向这些目标的符号链接。不打开。
};

struct PathInfo {
    PathKind kind = PathKind::Missing;
    std::filesystem::path native;
    std::string message;
    int exit_code = kExitNotFound;
};

std::filesystem::path utf8_to_path(std::string_view utf8);
bool is_directory_link(const std::filesystem::path& path);

// 探测路径种类。文件符号链接跟随目标；目录链接 / junction 归为 Directory。
// 直接路径与符号链接目标都必须是普通文件，否则为 NotRegular（不打开）。
PathInfo inspect_path(std::string_view utf8);

}  // namespace headx::core
