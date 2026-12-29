#include "debounce.hpp"

#include <utility>

namespace watchfile::core {

void PendingBatch::append(TimedEvent event) {
    // 溢出属于整批，不能因种类合并为 mixed 或后续路径变化而丢失。
    batch_.overflowed = batch_.overflowed || event.kind == EventKind::Overflow;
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
