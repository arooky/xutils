#pragma once

#include "event.hpp"

#include <chrono>
#include <filesystem>
#include <memory>
#include <optional>
#include <string>
#include <vector>

namespace watchfile::core {

struct WatchConfig {
    std::filesystem::path watch_dir;
    std::optional<std::string> filter_utf8;
    std::string user_path;
    bool recursive = false;
};

struct WaitResult {
    std::vector<RawEvent> events;
    bool stopped = false;
    bool watch_gone = false;
    std::string gone_message;
};

class Watcher {
public:
    virtual ~Watcher() = default;
    virtual WaitResult wait(std::chrono::milliseconds timeout) = 0;
    virtual void request_stop() = 0;
    virtual std::string backend() const = 0;
};

struct OpenWatch {
    std::unique_ptr<Watcher> watcher;
    int exit_code = 0;
    std::string error_code;
    std::string error_message;
};

OpenWatch open_watch(const WatchConfig& cfg);

}  // namespace watchfile::core
