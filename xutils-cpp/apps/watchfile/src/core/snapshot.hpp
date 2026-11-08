#pragma once

#include "event.hpp"

#include <chrono>
#include <cstdint>
#include <filesystem>
#include <map>
#include <string>
#include <string_view>
#include <vector>

namespace watchfile::core {

// --poll 的下限。0 与更短的间隔都是 invalid_input。
inline constexpr std::chrono::milliseconds kMinPollInterval{50};

enum class NodeKind {
    File,
    Directory,
    Other,
};

struct FileId {
    bool present = false;
    std::uint64_t volume = 0;
    std::uint64_t index = 0;
};

struct SnapshotNode {
    NodeKind kind = NodeKind::Other;
    std::uintmax_t size = 0;
    std::filesystem::file_time_type mtime{};
    FileId id{};
};

// 键是相对监视根的路径，分隔符固定为 /，按字典序排列。
using Snapshot = std::map<std::string, SnapshotNode>;

// 目录的相对路径或裸文件名命中任一 --exclude 时为 true。不用于文件。
bool directory_excluded(std::string_view rel, const std::vector<std::string>& patterns);

// 去掉命中排除的目录及其子孙。纯函数，不访问文件系统。
Snapshot prune_snapshot(Snapshot snap, const std::vector<std::string>& patterns);

// 对比两拍。顺序：全部 deleted、全部 created、全部 modified，组内按路径字典序。
// 不跨路径配对，因此不产出 renamed。目录的 size / mtime / 文件 ID 变化不产出 modified。
std::vector<RawEvent> diff_snapshots(const Snapshot& prev, const Snapshot& next);

}  // namespace watchfile::core
