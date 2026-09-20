#pragma once

#include "event.hpp"
#include "watch.hpp"

#include <cstddef>
#include <filesystem>
#include <optional>
#include <string>
#include <string_view>
#include <unordered_map>

namespace watchfile::core {

inline constexpr std::size_t kDiffOutputLimit = 4096;
inline constexpr std::size_t kDiffSourceLimit = 256 * 1024;

struct DiffText {
    std::string text;
    bool truncated = false;
};

// 普通文件 UTF-8 正文；目录 / 缺失 / NUL / 非法 UTF-8 / 超过快照上限返回 nullopt。读文件是 I/O。
std::optional<std::string> read_utf8_text(const std::filesystem::path& native);

// 有限 unified（不是 git diff 全家桶）。相同文本返回空字符串。输出按 4096 字节截断。纯函数。
DiffText unified_diff(std::string_view old_text, std::string_view new_text, std::string_view path);

struct DiffStore {
    std::unordered_map<std::string, std::string> last;

    void seed(const WatchConfig& cfg);

    // overflow / watch_gone 不要调用。无法配对则 has_value=false（省略字段）。
    std::optional<DiffText> capture(const RawEvent& e, const std::filesystem::path& watch_dir);
};

}  // namespace watchfile::core
