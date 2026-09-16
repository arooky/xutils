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
};

struct PathInfo {
    PathKind kind = PathKind::Missing;
    std::filesystem::path native;
    std::string message;
    int exit_code = kExitNotFound;
};

std::filesystem::path utf8_to_path(std::string_view utf8);
bool is_directory_link(const std::filesystem::path& path);
PathInfo inspect_path(std::string_view utf8);

}  // namespace headx::core
