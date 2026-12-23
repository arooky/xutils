#pragma once

#include "event.hpp"

#include <chrono>
#include <vector>

namespace watchfile::core {

class PendingBatch {
public:
    bool empty() const { return batch_.count == 0; }
    std::uint64_t count() const { return batch_.count; }
    void append(TimedEvent event);
    EventBatch take();

private:
    EventBatch batch_;
};

EventBatch make_batch(const std::vector<TimedEvent>& group);

// 尾部防抖：相邻间隔 ≤ debounce 并入一批；debounce=0 时每条单独一批。
std::vector<EventBatch> coalesce(const std::vector<TimedEvent>& events, std::chrono::milliseconds debounce);

}  // namespace watchfile::core
