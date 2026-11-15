#pragma once

#include <cstdint>
#include <functional>
#include <limits>
#include <optional>
#include <string>
#include <utility>

namespace hashx::core {

using ByteProgress = std::function<void(std::uint64_t)>;

struct ProgressEvent {
    std::uint64_t bytes = 0;
    std::uint64_t completed_files = 0;
    std::uint64_t total_files = 0;
    std::optional<std::uint64_t> total_bytes;
    std::string path;
};

using ProgressCallback = std::function<void(const ProgressEvent&)>;

inline void add_total(std::optional<std::uint64_t>& total, std::optional<std::uint64_t> size) {
    if (!total || !size || *size > std::numeric_limits<std::uint64_t>::max() - *total) {
        total.reset();
    } else {
        *total += *size;
    }
}

class ProgressTracker {
public:
    ProgressTracker(const ProgressCallback& callback, std::uint64_t files,
                    std::optional<std::uint64_t> bytes)
        : callback_(callback) {
        event_.total_files = files;
        event_.total_bytes = bytes;
    }

    ByteProgress begin(std::string path) {
        event_.path = std::move(path);
        base_ = event_.bytes;
        emit();
        if (!callback_) {
            return {};
        }
        return [this](std::uint64_t bytes) {
            event_.bytes = bytes > std::numeric_limits<std::uint64_t>::max() - base_
                               ? std::numeric_limits<std::uint64_t>::max() : base_ + bytes;
            emit();
        };
    }

    void finish() {
        ++event_.completed_files;
        emit();
    }

private:
    void emit() const {
        if (callback_) {
            callback_(event_);
        }
    }
    ProgressCallback callback_;
    ProgressEvent event_;
    std::uint64_t base_ = 0;
};

}  // namespace hashx::core
