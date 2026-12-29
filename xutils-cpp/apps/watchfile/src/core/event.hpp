#pragma once

#include <cstdint>
#include <memory>
#include <optional>
#include <string>
#include <string_view>

namespace watchfile::core {

enum class EventKind {
    Created,
    Modified,
    Deleted,
    Renamed,
    Overflow,
    Mixed,
};

inline constexpr std::string_view kind_name(EventKind k) {
    switch (k) {
        case EventKind::Created:
            return "created";
        case EventKind::Modified:
            return "modified";
        case EventKind::Deleted:
            return "deleted";
        case EventKind::Renamed:
            return "renamed";
        case EventKind::Overflow:
            return "overflow";
        case EventKind::Mixed:
            return "mixed";
    }
    return "mixed";
}

struct RawEvent {
    EventKind kind = EventKind::Modified;
    std::string path;
    std::optional<std::string> old_path;
};

// 只共享观察时已读到的不可变正文。出批时不再打开文件。
using TextSnapshot = std::shared_ptr<const std::string>;
struct DiffObservation {
    TextSnapshot before;
    TextSnapshot after;
    bool cache_limited = false;
};

struct TimedEvent {
    std::int64_t t_ms = 0;
    EventKind kind = EventKind::Modified;
    std::string path;
    std::optional<std::string> old_path;
    std::optional<std::string> hash;
    DiffObservation diff;
};

struct EventBatch {
    EventKind kind = EventKind::Modified;
    std::string path;
    std::optional<std::string> old_path;
    std::uint64_t count = 0;
    bool overflowed = false;
    std::optional<std::string> hash;
    DiffObservation diff;
};

}  // namespace watchfile::core
