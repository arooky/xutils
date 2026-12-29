#pragma once

#include "exit_codes.hpp"

#include <cstdint>
#include <filesystem>
#include <optional>
#include <string>
#include <string_view>

namespace hashx::core {

enum class PathKind {
    RegularFile,  // 可哈希的普通文件（含跟随后的文件符号链接）
    Directory,    // 目录，或目录符号链接 / junction
    Missing,
    Permission,
    IoError,
    Empty,       // 空字符串路径
    NotRegular,  // FIFO、socket、字符/块设备等；含指向这些目标的符号链接。不打开。
};

struct PathInfo {
    PathKind kind = PathKind::Missing;
    std::filesystem::path native;
    std::string message;
    int exit_code = kExitNotFound;
};

// 校验字节序列本身，合法的 U+FFFD 与其他 Unicode 字符一样保留。
bool valid_utf8(std::string_view s);

std::filesystem::path utf8_to_path(std::string_view utf8);

// 普通文件 size（跟随文件符号链接）。失败返回 nullopt。
std::optional<std::uint64_t> regular_file_size(const std::filesystem::path& native);

// 探测路径种类。文件符号链接跟随目标；目录链接 / junction 归为 Directory。
// 直接路径与符号链接目标都必须是普通文件，否则为 NotRegular（不打开）。
PathInfo inspect_path(std::string_view utf8);

bool is_directory_link(const std::filesystem::path& path);

// 目录目标标识，供 --follow 祖先链判环。Unix 为 st_dev:st_ino（stat 跟随）；
// Windows 为 卷序列号:文件索引高:文件索引低（打开目录时跟随 junction）。失败返回 nullopt。
std::optional<std::string> directory_id(const std::filesystem::path& path);

std::string generic_relative_utf8(const std::filesystem::path& path, const std::filesystem::path& root);

// JSON manifest 的 files[].path：非空、无根、无 `..` 分量。GNU 校验和路径不走此函数。
bool is_json_manifest_relative_path(std::string_view utf8);

}  // namespace hashx::core
