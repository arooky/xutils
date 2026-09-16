#include "watch.hpp"

#include "exit_codes.hpp"

#include <poll.h>
#include <sys/inotify.h>
#include <unistd.h>

#include <atomic>
#include <cerrno>
#include <cstring>
#include <map>
#include <vector>

namespace watchfile::core {
namespace {

bool passes_filter(const std::optional<std::string>& filter, const std::string& name,
                   const std::optional<std::string>& old_name) {
    if (!filter) {
        return true;
    }
    if (name == *filter) {
        return true;
    }
    return old_name && *old_name == *filter;
}

EventKind mask_to_kind(uint32_t mask) {
    if (mask & (IN_CREATE)) {
        return EventKind::Created;
    }
    if (mask & IN_DELETE) {
        return EventKind::Deleted;
    }
    if (mask & (IN_MODIFY | IN_ATTRIB | IN_CLOSE_WRITE)) {
        return EventKind::Modified;
    }
    return EventKind::Modified;
}

class LinuxWatcher final : public Watcher {
public:
    LinuxWatcher(int fd, int wd, WatchConfig cfg) : fd_(fd), wd_(wd), cfg_(std::move(cfg)) {}

    ~LinuxWatcher() override {
        if (fd_ >= 0) {
            close(fd_);
            fd_ = -1;
        }
    }

    std::string backend() const override { return "inotify"; }

    void request_stop() override { stop_.store(true); }

    WaitResult wait(std::chrono::milliseconds timeout) override {
        WaitResult out;
        if (stop_.load()) {
            out.stopped = true;
            return out;
        }
        pollfd pfd{};
        pfd.fd = fd_;
        pfd.events = POLLIN;
        int to = -1;
        if (timeout.count() >= 0) {
            to = static_cast<int>(timeout.count());
        }
        const int pr = poll(&pfd, 1, to);
        if (stop_.load()) {
            out.stopped = true;
            return out;
        }
        if (pr == 0) {
            return out;
        }
        if (pr < 0) {
            if (errno == EINTR) {
                if (stop_.load()) {
                    out.stopped = true;
                }
                return out;
            }
            out.watch_gone = true;
            out.gone_message = "poll 失败";
            return out;
        }
        alignas(inotify_event) char buf[4096];
        const ssize_t n = read(fd_, buf, sizeof(buf));
        if (n < 0) {
            if (errno == EAGAIN || errno == EWOULDBLOCK) {
                return out;
            }
            out.watch_gone = true;
            out.gone_message = "读取 inotify 失败";
            return out;
        }
        parse(buf, static_cast<std::size_t>(n), out);
        return out;
    }

private:
    void parse(const char* buf, std::size_t n, WaitResult& out) {
        std::size_t off = 0;
        while (off + sizeof(inotify_event) <= n) {
            const auto* ev = reinterpret_cast<const inotify_event*>(buf + off);
            const std::size_t rec = sizeof(inotify_event) + ev->len;
            if (off + rec > n) {
                break;
            }
            std::string name;
            if (ev->len > 0) {
                name = ev->name;
                if (const auto z = name.find('\0'); z != std::string::npos) {
                    name.resize(z);
                }
            }
            if (ev->mask & IN_Q_OVERFLOW) {
                out.events.push_back(RawEvent{EventKind::Overflow, cfg_.user_path, std::nullopt});
                off += rec;
                continue;
            }
            if (ev->mask & (IN_DELETE_SELF | IN_IGNORED)) {
                out.watch_gone = true;
                out.gone_message = "监视目录已失效";
                off += rec;
                continue;
            }
            if (ev->mask & IN_MOVED_FROM) {
                pending_from_[ev->cookie] = name;
                off += rec;
                continue;
            }
            if (ev->mask & IN_MOVED_TO) {
                auto it = pending_from_.find(ev->cookie);
                if (it != pending_from_.end()) {
                    emit(EventKind::Renamed, name, it->second, out);
                    pending_from_.erase(it);
                } else {
                    emit(EventKind::Created, name, std::nullopt, out);
                }
                off += rec;
                continue;
            }
            emit(mask_to_kind(ev->mask), name.empty() ? cfg_.user_path : name, std::nullopt, out);
            off += rec;
        }
        for (auto& kv : pending_from_) {
            emit(EventKind::Deleted, kv.second, std::nullopt, out);
        }
        pending_from_.clear();
    }

    void emit(EventKind kind, const std::string& name, const std::optional<std::string>& old_name, WaitResult& out) {
        if (kind != EventKind::Overflow && !passes_filter(cfg_.filter_utf8, name, old_name)) {
            return;
        }
        RawEvent ev;
        ev.kind = kind;
        ev.path = name.empty() ? cfg_.user_path : name;
        ev.old_path = old_name;
        out.events.push_back(std::move(ev));
    }

    int fd_ = -1;
    int wd_ = -1;
    WatchConfig cfg_;
    std::atomic<bool> stop_{false};
    std::map<uint32_t, std::string> pending_from_;
};

}  // namespace

OpenWatch open_watch(const WatchConfig& cfg) {
    OpenWatch out;
    const int fd = inotify_init1(IN_CLOEXEC | IN_NONBLOCK);
    if (fd < 0) {
        out.exit_code = kExitPermission;
        out.error_code = "permission_denied";
        out.error_message = "无法初始化 inotify";
        return out;
    }
    const uint32_t mask = IN_CREATE | IN_DELETE | IN_MODIFY | IN_ATTRIB | IN_CLOSE_WRITE | IN_MOVED_FROM |
                          IN_MOVED_TO | IN_DELETE_SELF | IN_MOVE_SELF | IN_Q_OVERFLOW;
    const int wd = inotify_add_watch(fd, cfg.watch_dir.c_str(), mask);
    if (wd < 0) {
        close(fd);
        if (errno == EACCES || errno == EPERM) {
            out.exit_code = kExitPermission;
            out.error_code = "permission_denied";
            out.error_message = "权限不足，无法监视：" + cfg.user_path;
        } else {
            out.exit_code = kExitPermission;
            out.error_code = "permission_denied";
            out.error_message = "无法添加 inotify 监视：" + cfg.user_path;
        }
        return out;
    }
    out.watcher = std::make_unique<LinuxWatcher>(fd, wd, cfg);
    return out;
}

}  // namespace watchfile::core
