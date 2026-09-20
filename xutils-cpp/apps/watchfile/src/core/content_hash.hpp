#pragma once

#include "event.hpp"

#include <filesystem>
#include <optional>
#include <string>
#include <string_view>
#include <unordered_map>

namespace watchfile::core {

// 普通文件 SHA-256 小写 hex；非普通文件或读失败返回 nullopt。读文件是 I/O。
std::optional<std::string> sha256_file(const std::filesystem::path& native);

std::filesystem::path event_full_path(const std::filesystem::path& watch_dir, std::string_view rel);

struct HashFilter {
    std::unordered_map<std::string, std::string> last;

    // overflow / watch_gone 不要调用。返回 true 表示丢弃（同路径哈希未变）。
    bool should_drop(const RawEvent& e, const std::filesystem::path& watch_dir,
                     std::optional<std::string>& hex_out);
};

}  // namespace watchfile::core
