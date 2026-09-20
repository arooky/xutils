#pragma once

#include <cstdint>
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

struct TimedEvent {
    std::int64_t t_ms = 0;
    EventKind kind = EventKind::Modified;
    std::string path;
    std::optional<std::string> old_path;
    std::optional<std::string> hash;
    bool has_diff = false;
    std::string diff;
    bool diff_truncated = false;
};

struct EventBatch {
    EventKind kind = EventKind::Modified;
    std::string path;
    std::optional<std::string> old_path;
    int count = 1;
    std::optional<std::string> hash;
    bool has_diff = false;
    std::string diff;
    bool diff_truncated = false;
};

}  // namespace watchfile::core
