#include "debounce.hpp"

namespace watchfile::core {

EventBatch make_batch(const std::vector<TimedEvent>& group) {
    EventBatch b;
    if (group.empty()) {
        return b;
    }
    b.kind = group.front().kind;
    b.count = static_cast<int>(group.size());
    b.path = group.back().path;
    for (const auto& e : group) {
        if (e.kind != b.kind) {
            b.kind = EventKind::Mixed;
            break;
        }
    }
    if (b.kind == EventKind::Renamed) {
        b.old_path = group.back().old_path;
    }
    b.hash = group.back().hash;
    b.has_diff = group.back().has_diff;
    b.diff = group.back().diff;
    b.diff_truncated = group.back().diff_truncated;
    return b;
}

std::vector<EventBatch> coalesce(const std::vector<TimedEvent>& events, std::chrono::milliseconds debounce) {
    std::vector<EventBatch> out;
    if (events.empty()) {
        return out;
    }
    const auto win = debounce.count();
    if (win <= 0) {
        for (const auto& e : events) {
            out.push_back(make_batch({e}));
        }
        return out;
    }

    std::vector<TimedEvent> group;
    group.push_back(events.front());
    for (std::size_t i = 1; i < events.size(); ++i) {
        const auto gap = events[i].t_ms - group.back().t_ms;
        if (gap <= win) {
            group.push_back(events[i]);
        } else {
            out.push_back(make_batch(group));
            group.clear();
            group.push_back(events[i]);
        }
    }
    out.push_back(make_batch(group));
    return out;
}

}  // namespace watchfile::core
