#include "debounce.hpp"

#include <utility>

namespace watchfile::core {

void PendingBatch::append(TimedEvent event) {
    // 成批后只有总数和种类依赖前缀。其余字段始终属于同一条末事件。
    if (empty()) {
        batch_.kind = event.kind;
    } else if (batch_.kind != event.kind) {
        batch_.kind = EventKind::Mixed;
    }
    ++batch_.count;
    batch_.path = std::move(event.path);
    batch_.old_path = batch_.kind == EventKind::Renamed ? std::move(event.old_path) : std::nullopt;
    batch_.hash = std::move(event.hash);
    batch_.diff = std::move(event.diff);
}

EventBatch PendingBatch::take() {
    return std::exchange(batch_, {});
}

EventBatch make_batch(const std::vector<TimedEvent>& group) {
    PendingBatch pending;
    for (const auto& event : group) {
        pending.append(event);
    }
    return pending.take();
}

std::vector<EventBatch> coalesce(const std::vector<TimedEvent>& events, std::chrono::milliseconds debounce) {
    std::vector<EventBatch> out;
    PendingBatch pending;
    std::int64_t previous = 0;
    for (const auto& event : events) {
        if (!pending.empty() && (debounce.count() <= 0 || event.t_ms - previous > debounce.count())) {
            out.push_back(pending.take());
        }
        pending.append(event);
        previous = event.t_ms;
    }
    if (!pending.empty()) {
        out.push_back(pending.take());
    }
    return out;
}

}  // namespace watchfile::core
