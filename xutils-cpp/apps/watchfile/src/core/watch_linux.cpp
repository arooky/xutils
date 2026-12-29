#include "watch.hpp"
#include "diagnostics.hpp"

#include "duration.hpp"
#include "exit_codes.hpp"
#include "fsx.hpp"

#include <poll.h>
#include <sys/inotify.h>
#include <unistd.h>

#include <algorithm>
#include <atomic>
#include <cerrno>
#include <cstring>
#include <filesystem>
#include <map>
#include <memory>
#include <system_error>
#include <vector>

namespace watchfile::core {
namespace {

constexpr uint32_t kMask = IN_CREATE | IN_DELETE | IN_MODIFY | IN_ATTRIB | IN_CLOSE_WRITE | IN_MOVED_FROM |
                           IN_MOVED_TO | IN_DELETE_SELF | IN_MOVE_SELF | IN_Q_OVERFLOW;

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
    if (mask & IN_CREATE) {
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

std::string join_rel(const std::string& dir_rel, const std::string& name) {
    if (dir_rel.empty()) {
        return name;
    }
    if (name.empty()) {
        return dir_rel;
    }
    return dir_rel + "/" + name;
}

class LinuxWatcher final : public Watcher {
public:
    LinuxWatcher(int fd, WatchConfig cfg) : fd_(fd), cfg_(std::move(cfg)) {}

    ~LinuxWatcher() override {
        if (fd_ >= 0) {
            close(fd_);
            fd_ = -1;
        }
    }

    bool init(OpenWatch& out) {
        root_wd_ = try_add(cfg_.watch_dir, "");
        if (root_wd_ < 0) {
            if (errno == EACCES || errno == EPERM) {
                out.exit_code = kExitPermission;
                out.error_code = "permission_denied";
                out.error_message = "权限不足，无法监视：" + cfg_.user_path;
            } else {
                out.exit_code = kExitPermission;
                out.error_code = "permission_denied";
                out.error_message = "无法添加 inotify 监视：" + cfg_.user_path;
            }
            return false;
        }
        if (cfg_.recursive && !walk_existing(cfg_.watch_dir, "", /*runtime_out=*/nullptr)) {
            out.exit_code = kExitPermission;
            out.error_code = "permission_denied";
            out.error_message = "无法递归添加 inotify 监视：" + cfg_.user_path;
            return false;
        }
        return true;
    }

    std::string backend() const override { return "inotify"; }

    void request_stop() override { stop_.store(true); }

    WaitResult wait(std::chrono::milliseconds timeout) override {
        using clock = std::chrono::steady_clock;
        const auto start = clock::now();
        WaitResult out;
        if (!read_events(timeout.count() < 0 ? -1 : wait_slice_ms(timeout), out) || pending_from_.empty()) {
            return out;
        }

        // 同一次 rename 的两条通知可能跨 read，甚至分两次入队。只为未配对的
        // MOVED_FROM 短暂续读，不让真实移出或连续写入无限推迟交付。
        const auto pairing = clock::now();
        constexpr std::chrono::milliseconds grace{5};
        const auto budget = timeout.count() < 0 ? grace : std::min(grace, remaining_wait(timeout, pairing - start));
        for (int i = 0; i < 8 && !pending_from_.empty() && !out.watch_gone; ++i) {
            const auto left = remaining_wait(budget, clock::now() - pairing);
            // 原等待已到期时，只检查一次已经就绪的后续数据。
            if ((i != 0 && left.count() == 0) || !read_events(wait_slice_ms(left), out)) {
                break;
            }
        }
        for (const auto& [cookie, path] : pending_from_) {
            emit(EventKind::Deleted, path, std::nullopt, out);
            drop_tree(path);
        }
        pending_from_.clear();
        return out;
    }

private:
    bool read_events(int timeout_ms, WaitResult& out) {
        if (stop_.load()) {
            out.stopped = true;
            return false;
        }
        pollfd pfd{};
        pfd.fd = fd_;
        pfd.events = POLLIN;
        const int pr = poll(&pfd, 1, timeout_ms);
        if (stop_.load()) {
            out.stopped = true;
            return false;
        }
        if (pr == 0) {
            return false;
        }
        if (pr < 0) {
            if (errno == EINTR) {
                if (stop_.load()) {
                    out.stopped = true;
                }
                return false;
            }
            out.watch_gone = true;
            out.gone_message = "poll 失败";
            return false;
        }
        alignas(inotify_event) char buf[4096];
        const ssize_t n = read(fd_, buf, sizeof(buf));
        if (n < 0) {
            if (errno == EAGAIN || errno == EWOULDBLOCK) {
                return false;
            }
            out.watch_gone = true;
            out.gone_message = "读取 inotify 失败";
            return false;
        }
        parse(buf, static_cast<std::size_t>(n), out);
        return true;
    }

    int try_add(const std::filesystem::path& abs, const std::string& rel) {
        if (const auto it = rel_to_wd_.find(rel); it != rel_to_wd_.end()) {
            return it->second;
        }
        const int wd = inotify_add_watch(fd_, abs.c_str(), kMask);
        if (wd < 0) {
            return -1;
        }
        wd_to_rel_[wd] = rel;
        rel_to_wd_[rel] = wd;
        if (rel.empty()) {
            root_wd_ = wd;
        }
        return wd;
    }

    bool walk_existing(const std::filesystem::path& abs, const std::string& rel, WaitResult* runtime_out) {
        std::error_code ec;
        std::filesystem::directory_iterator it(abs, ec);
        if (ec) {
            return runtime_out != nullptr;
        }
        const std::filesystem::directory_iterator end;
        for (; it != end; it.increment(ec)) {
            if (ec) {
                return runtime_out != nullptr;
            }
            std::error_code st_ec;
            if (it->is_symlink(st_ec) || st_ec) {
                continue;
            }
            if (!it->is_directory(st_ec) || st_ec) {
                continue;
            }
            const auto child_rel = join_rel(rel, path_to_utf8(it->path().filename()));
            if (try_add(it->path(), child_rel) < 0) {
                if (runtime_out == nullptr) {
                    return false;
                }
                runtime_out->events.push_back(
                    RawEvent{EventKind::Overflow, child_rel.empty() ? cfg_.user_path : child_rel, std::nullopt});
                continue;
            }
            if (!walk_existing(it->path(), child_rel, runtime_out)) {
                return false;
            }
        }
        return true;
    }

    void scan_new_dir(const std::string& rel, WaitResult& out) {
        const auto abs = rel.empty() ? cfg_.watch_dir : cfg_.watch_dir / rel;
        if (try_add(abs, rel) < 0) {
            out.events.push_back(RawEvent{EventKind::Overflow, rel.empty() ? cfg_.user_path : rel, std::nullopt});
            return;
        }
        std::error_code ec;
        std::filesystem::directory_iterator it(abs, std::filesystem::directory_options::skip_permission_denied, ec);
        if (ec) {
            return;
        }
        const std::filesystem::directory_iterator end;
        for (; it != end; it.increment(ec)) {
            if (ec) {
                return;
            }
            std::error_code st_ec;
            if (it->is_symlink(st_ec)) {
                continue;
            }
            const auto child_rel = join_rel(rel, path_to_utf8(it->path().filename()));
            const bool is_dir = it->is_directory(st_ec) && !st_ec;
            if (is_dir) {
                scan_new_dir(child_rel, out);
            }
            emit(EventKind::Created, child_rel, std::nullopt, out);
        }
    }

    void drop_watch(int wd) {
        const auto it = wd_to_rel_.find(wd);
        if (it == wd_to_rel_.end()) {
            return;
        }
        rel_to_wd_.erase(it->second);
        wd_to_rel_.erase(it);
    }

    void drop_tree(const std::string& rel) {
        if (rel.empty()) {
            return;
        }
        const std::string prefix = rel + "/";
        std::vector<int> wds;
        for (const auto& [wd, r] : wd_to_rel_) {
            if (r == rel || r.starts_with(prefix)) {
                wds.push_back(wd);
            }
        }
        for (const int wd : wds) {
            drop_watch(wd);
        }
    }

    void rename_tree(const std::string& from, const std::string& to) {
        if (from.empty() || from == to) {
            return;
        }
        const std::string prefix = from + "/";
        std::vector<std::pair<int, std::string>> updates;
        for (const auto& [wd, rel] : wd_to_rel_) {
            if (rel == from) {
                updates.emplace_back(wd, to);
            } else if (rel.starts_with(prefix)) {
                updates.emplace_back(wd, to + rel.substr(from.size()));
            }
        }
        for (const auto& [wd, rel] : updates) {
            rel_to_wd_.erase(wd_to_rel_[wd]);
            wd_to_rel_[wd] = rel;
            rel_to_wd_[rel] = wd;
        }
    }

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

            std::string dir_rel;
            const auto wd_it = wd_to_rel_.find(ev->wd);
            if (wd_it != wd_to_rel_.end()) {
                dir_rel = wd_it->second;
            }

            const bool is_root = ev->wd == root_wd_;
            if (ev->mask & (IN_DELETE_SELF | IN_IGNORED | IN_MOVE_SELF)) {
                if (is_root) {
                    out.watch_gone = true;
                    out.gone_message = "监视目录已失效";
                    off += rec;
                    continue;
                }
                if (ev->mask & IN_IGNORED) {
                    drop_watch(ev->wd);
                } else if (ev->mask & IN_DELETE_SELF) {
                    drop_watch(ev->wd);
                }
                off += rec;
                continue;
            }

            const auto full = join_rel(dir_rel, name);

            if (ev->mask & IN_MOVED_FROM) {
                pending_from_[ev->cookie] = full;
                off += rec;
                continue;
            }
            if (ev->mask & IN_MOVED_TO) {
                auto it = pending_from_.find(ev->cookie);
                if (it != pending_from_.end()) {
                    const auto old_rel = it->second;
                    emit(EventKind::Renamed, full, old_rel, out);
                    rename_tree(old_rel, full);
                    pending_from_.erase(it);
                    if (cfg_.recursive && (ev->mask & IN_ISDIR) && rel_to_wd_.find(full) == rel_to_wd_.end()) {
                        scan_new_dir(full, out);
                    }
                } else {
                    emit(EventKind::Created, full, std::nullopt, out);
                    if (cfg_.recursive && (ev->mask & IN_ISDIR)) {
                        scan_new_dir(full, out);
                    }
                }
                off += rec;
                continue;
            }

            emit(mask_to_kind(ev->mask), full.empty() ? cfg_.user_path : full, std::nullopt, out);
            if (cfg_.recursive && (ev->mask & IN_CREATE) && (ev->mask & IN_ISDIR)) {
                scan_new_dir(full, out);
            }
            if ((ev->mask & IN_DELETE) && (ev->mask & IN_ISDIR)) {
                drop_tree(full);
            }
            off += rec;
        }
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
    int root_wd_ = -1;
    WatchConfig cfg_;
    std::atomic<bool> stop_{false};
    std::map<uint32_t, std::string> pending_from_;
    std::map<int, std::string> wd_to_rel_;
    std::map<std::string, int> rel_to_wd_;
};

}  // namespace

OpenWatch open_watch(const WatchConfig& cfg) {
    if (cfg.poll_interval) {
        return open_poll_watch(cfg);
    }
    OpenWatch out;
    const int fd = inotify_init1(IN_CLOEXEC | IN_NONBLOCK);
    if (fd < 0) {
        out.exit_code = kExitPermission;
        out.error_code = "permission_denied";
        out.error_message = "无法初始化 inotify";
        return out;
    }
    auto watcher = std::make_unique<LinuxWatcher>(fd, cfg);
    if (!watcher->init(out)) {
        return out;
    }
    out.watcher = std::move(watcher);
    observe("watch-submitted");
    return out;
}

}  // namespace watchfile::core
