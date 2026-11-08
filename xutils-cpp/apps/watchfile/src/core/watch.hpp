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
    // 有值时改走轮询后端，不再打开原生监视。
    std::optional<std::chrono::milliseconds> poll_interval;
    std::vector<std::string> exclude;
    int verbose = 0;
};

struct WaitResult {
    std::vector<RawEvent> events;
    bool stopped = false;
    bool watch_gone = false;
    // 轮询列出监视根被拒绝。与 watch_gone 互斥，说明放在 gone_message。
    bool permission_denied = false;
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

// 仅 Windows / Linux 的 watch_poll.cpp 提供定义。open_watch 在传入 poll_interval 时转发到这里。
OpenWatch open_poll_watch(const WatchConfig& cfg);

}  // namespace watchfile::core
