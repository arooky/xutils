#pragma once

#include "exit_codes.hpp"

#include <cstdint>
#include <filesystem>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace encx::core {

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
std::string path_to_utf8(const std::filesystem::path& path);
bool is_directory_link(const std::filesystem::path& path);
PathInfo inspect_path(std::string_view utf8);
std::string generic_relative_utf8(const std::filesystem::path& path, const std::filesystem::path& root);
std::string join_display(std::string_view root_arg, std::string_view rel);

struct ListedFile {
    std::string display;
    std::string open_utf8;
    bool from_directory = false;
};

// 深层遍历失败。顶层失败走 ListResult::failed_top，不放这里。
struct WalkFailure {
    std::string display;
    std::string code;
    std::string message;
    int exit_code = kExitNo;
};

struct ListResult {
    std::vector<ListedFile> files;
    std::vector<WalkFailure> failures;
    std::vector<std::string> skip_messages;
    int walk_exit = kExitOk;
    std::string top_code;
    std::string top_message;
    int top_exit = kExitOk;
    bool failed_top = false;
};

ListResult list_targets(std::string_view path_utf8, std::span<const std::string> exclude = {});

struct WriteError {
    std::string message;
    int exit_code = kExitNo;
    const char* code() const { return exit_code == kExitInvalid ? "backup_conflict" : "io_error"; }
};

// 保留显式指定但不存在的输入名。检查备份末段时不跟随链接。
std::optional<WriteError> check_backup_plan(std::span<const std::string> paths, std::span<const ListResult> lists);

struct ReadResult {
    bool ok = false;
    std::vector<std::byte> bytes;
    std::uint64_t size = 0;
    unsigned source_mode = 0600;
    std::string error_code;
    std::string error_message;
    int exit_code = kExitOk;
};

ReadResult read_all_bytes(std::string_view open_utf8);
// 仅整单成功后交出路径；失败时不返回部分结果。
ReadResult read_path_list(std::string_view source, std::vector<std::string>& paths);
ReadResult read_stdin_bytes();

std::optional<WriteError> atomic_write(std::string_view dest_utf8, std::span<const std::byte> bytes);
std::optional<WriteError> write_backup(std::string_view dest_utf8, std::span<const std::byte> original,
                                       unsigned source_mode);

}  // namespace encx::core
