#include "watch.hpp"
#include "diagnostics.hpp"

#include "exit_codes.hpp"
#include "fsx.hpp"
#include "snapshot.hpp"

#include <atomic>
#include <chrono>
#include <iostream>
#include <limits>
#include <string>
#include <system_error>
#include <utility>
#include <vector>

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#else
#include <cerrno>
#include <fcntl.h>
#include <poll.h>
#include <sys/stat.h>
#include <unistd.h>
#endif

namespace watchfile::core {
namespace {

bool is_denied(const std::error_code& ec) {
    if (!ec) {
        return false;
    }
    if (ec == std::errc::permission_denied || ec == std::errc::operation_not_permitted) {
        return true;
    }
#ifdef _WIN32
    return ec.value() == ERROR_ACCESS_DENIED;
#else
    return false;
#endif
}

void diagnose(const WatchConfig& cfg, std::string_view path, std::string_view why) {
    if (cfg.verbose <= 0) {
        return;
    }
    std::cerr << "watchfile: skip " << path << ": " << why << '\n';
}

FileId read_file_id(const std::filesystem::path& path) {
    FileId id;
#ifdef _WIN32
    const HANDLE handle = CreateFileW(path.c_str(), FILE_READ_ATTRIBUTES,
                                      FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING,
                                      FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (handle == INVALID_HANDLE_VALUE) {
        return id;
    }
    BY_HANDLE_FILE_INFORMATION info{};
    if (GetFileInformationByHandle(handle, &info)) {
        id.present = true;
        id.volume = info.dwVolumeSerialNumber;
        id.index = (static_cast<std::uint64_t>(info.nFileIndexHigh) << 32) | info.nFileIndexLow;
    }
    CloseHandle(handle);
#else
    struct stat st {};
    if (::lstat(path.c_str(), &st) == 0) {
        id.present = true;
        id.volume = static_cast<std::uint64_t>(st.st_dev);
        id.index = static_cast<std::uint64_t>(st.st_ino);
    }
#endif
    return id;
}

NodeKind kind_of(const std::filesystem::file_status& st) {
    if (std::filesystem::is_symlink(st)) {
        return NodeKind::Other;
    }
    if (std::filesystem::is_directory(st)) {
        return NodeKind::Directory;
    }
    if (std::filesystem::is_regular_file(st)) {
        return NodeKind::File;
    }
    return NodeKind::Other;
}

void keep_previous(const Snapshot& prev, Snapshot& next, const std::string& rel) {
    const auto it = prev.find(rel);
    if (it == prev.end()) {
        return;
    }
    next.insert(*it);
    if (it->second.kind != NodeKind::Directory) {
        return;
    }
    const std::string prefix = rel + "/";
    for (const auto& [path, node] : prev) {
        if (path.starts_with(prefix)) {
            next.emplace(path, node);
        }
    }
}

void retain_unseen(const Snapshot& prev, Snapshot& next, const std::string& rel) {
    const std::string prefix = rel.empty() ? std::string() : rel + "/";
    for (const auto& [path, node] : prev) {
        if (next.contains(path)) {
            continue;
        }
        if (prefix.empty() || path.starts_with(prefix)) {
            next.emplace(path, node);
        }
    }
}

struct CaptureStatus {
    bool missing = false;
    std::string message;
    bool denied = false;
};

bool fill_file_meta(SnapshotNode& node, const std::filesystem::path& path, std::error_code& ec) {
    ec.clear();
    node.size = std::filesystem::file_size(path, ec);
    if (ec) {
        return false;
    }
    node.mtime = std::filesystem::last_write_time(path, ec);
    if (ec) {
        return false;
    }
    node.id = read_file_id(path);
    return true;
}

class PollSleeper {
public:
    PollSleeper() { init(); }

    ~PollSleeper() { close(); }

    PollSleeper(const PollSleeper&) = delete;
    PollSleeper& operator=(const PollSleeper&) = delete;

    bool ok() const { return ok_; }

    void request_stop() {
        stop_.store(true, std::memory_order_release);
#ifdef _WIN32
        if (event_ != nullptr) {
            SetEvent(event_);
        }
#else
        if (wfd_ >= 0) {
            const char byte = 1;
            (void)::write(wfd_, &byte, 1);
        }
#endif
    }

    bool stopped() const { return stop_.load(std::memory_order_acquire); }

    // 睡满返回 true。停止返回 false。slice <= 0 时不睡。
    bool sleep_for(std::chrono::milliseconds slice) {
        if (stopped()) {
            return false;
        }
        if (slice.count() <= 0) {
            return !stopped();
        }
        const auto deadline = std::chrono::steady_clock::now() + slice;
        while (!stopped()) {
            const auto now = std::chrono::steady_clock::now();
            if (now >= deadline) {
                return true;
            }
            const auto left = std::chrono::duration_cast<std::chrono::milliseconds>(deadline - now);
            if (left.count() <= 0) {
                return true;
            }
#ifdef _WIN32
            const auto cap = static_cast<std::chrono::milliseconds::rep>(0xFFFFFFFE);
            const DWORD ms = static_cast<DWORD>(left.count() > cap ? cap : left.count());
            const DWORD wr = WaitForSingleObject(event_, ms);
            if (stopped() || wr == WAIT_OBJECT_0) {
                return false;
            }
            if (wr == WAIT_TIMEOUT) {
                return true;
            }
            return !stopped();
#else
            const auto cap = static_cast<std::chrono::milliseconds::rep>(std::numeric_limits<int>::max());
            const int ms = static_cast<int>(left.count() > cap ? cap : left.count());
            pollfd pfd{};
            pfd.fd = rfd_;
            pfd.events = POLLIN;
            const int pr = ::poll(&pfd, 1, ms);
            if (stopped()) {
                return false;
            }
            if (pr == 0) {
                return true;
            }
            if (pr < 0 && errno == EINTR) {
                continue;
            }
            if (pr > 0) {
                char buf[64];
                while (::read(rfd_, buf, sizeof(buf)) > 0) {
                }
                return false;
            }
            return !stopped();
#endif
        }
        return false;
    }

private:
    void init() {
#ifdef _WIN32
        event_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        ok_ = event_ != nullptr;
#else
        int fds[2] = {-1, -1};
        if (::pipe(fds) != 0) {
            ok_ = false;
            return;
        }
        (void)::fcntl(fds[0], F_SETFD, FD_CLOEXEC);
        (void)::fcntl(fds[1], F_SETFD, FD_CLOEXEC);
        (void)::fcntl(fds[0], F_SETFL, O_NONBLOCK);
        (void)::fcntl(fds[1], F_SETFL, O_NONBLOCK);
        rfd_ = fds[0];
        wfd_ = fds[1];
        ok_ = true;
#endif
    }

    void close() {
#ifdef _WIN32
        if (event_ != nullptr) {
            CloseHandle(event_);
            event_ = nullptr;
        }
#else
        if (rfd_ >= 0) {
            ::close(rfd_);
            rfd_ = -1;
        }
        if (wfd_ >= 0) {
            ::close(wfd_);
            wfd_ = -1;
        }
#endif
    }

    std::atomic<bool> stop_{false};
    bool ok_ = false;
#ifdef _WIN32
    HANDLE event_ = nullptr;
#else
    int rfd_ = -1;
    int wfd_ = -1;
#endif
};

void walk_dir(const WatchConfig& cfg, const Snapshot& prev, Snapshot& next, const std::filesystem::path& dir,
              const std::string& rel, CaptureStatus& status);

void note_child_failure(const WatchConfig& cfg, const Snapshot& prev, Snapshot& next, const std::string& child,
                        const std::error_code& ec) {
    diagnose(cfg, child, is_denied(ec) ? "权限不足" : "无法读取");
    if (is_denied(ec)) {
        keep_previous(prev, next, child);
    }
}

void consider_entry(const WatchConfig& cfg, const Snapshot& prev, Snapshot& next, const std::filesystem::path& path,
                    const std::string& child, CaptureStatus& status) {
    std::error_code sec;
    const auto st = std::filesystem::symlink_status(path, sec);
    if (sec || !std::filesystem::exists(st)) {
        if (sec) {
            note_child_failure(cfg, prev, next, child, sec);
        } else {
            diagnose(cfg, child, "已消失");
        }
        return;
    }
    SnapshotNode node;
    node.kind = kind_of(st);
    if (node.kind == NodeKind::Directory && directory_excluded(child, cfg.exclude)) {
        return;
    }
    if (node.kind != NodeKind::Directory && !fill_file_meta(node, path, sec)) {
        note_child_failure(cfg, prev, next, child, sec);
        return;
    }
    next.emplace(child, node);
    if (node.kind == NodeKind::Directory && cfg.recursive) {
        walk_dir(cfg, prev, next, path, child, status);
    }
}

void walk_dir(const WatchConfig& cfg, const Snapshot& prev, Snapshot& next, const std::filesystem::path& dir,
              const std::string& rel, CaptureStatus& status) {
    std::error_code ec;
    std::filesystem::directory_iterator it(dir, ec);
    if (ec) {
        if (rel.empty()) {
            if (is_denied(ec)) {
                status.denied = true;
                status.message = "权限不足，无法读取监视根：" + cfg.user_path;
            } else {
                status.missing = true;
                status.message = "监视目标已消失：" + cfg.user_path;
            }
            return;
        }
        diagnose(cfg, rel, is_denied(ec) ? "权限不足" : "无法遍历");
        const std::string prefix = rel + "/";
        for (const auto& [path, node] : prev) {
            if (path.starts_with(prefix)) {
                next.emplace(path, node);
            }
        }
        return;
    }
    const std::filesystem::directory_iterator end;
    for (; !ec && it != end; it.increment(ec)) {
        if (ec) {
            diagnose(cfg, rel.empty() ? std::string_view{cfg.user_path} : std::string_view{rel}, "遍历中断");
            retain_unseen(prev, next, rel);
            return;
        }
        const auto name = path_to_utf8(it->path().filename());
        if (name.empty() || name == "." || name == "..") {
            continue;
        }
        const std::string child = rel.empty() ? name : rel + "/" + name;
        consider_entry(cfg, prev, next, it->path(), child, status);
        if (status.missing || status.denied) {
            return;
        }
    }
}

Snapshot capture_snapshot(const WatchConfig& cfg, const Snapshot& prev, CaptureStatus& status) {
    Snapshot next;
    std::error_code ec;
    if (cfg.filter_utf8) {
        const auto parent = std::filesystem::status(cfg.watch_dir, ec);
        if (ec || !std::filesystem::exists(parent) || !std::filesystem::is_directory(parent)) {
            if (is_denied(ec)) {
                status.denied = true;
                status.message = "权限不足，无法读取监视根：" + cfg.user_path;
            } else {
                status.missing = true;
                status.message = "监视目标已消失：" + cfg.user_path;
            }
            return next;
        }
        const auto full = cfg.watch_dir / utf8_to_path(*cfg.filter_utf8);
        const std::string key = *cfg.filter_utf8;
        std::error_code sec;
        const auto st = std::filesystem::symlink_status(full, sec);
        if (sec || !std::filesystem::exists(st)) {
            // 文件目标消失是 deleted，不是每拍都要诊断的遍历故障。
            if (is_denied(sec)) {
                diagnose(cfg, key, "权限不足");
                keep_previous(prev, next, key);
            }
            return next;
        }
        SnapshotNode node;
        node.kind = kind_of(st);
        if (node.kind != NodeKind::Directory && !fill_file_meta(node, full, sec)) {
            diagnose(cfg, key, is_denied(sec) ? "权限不足" : "无法读取");
            if (is_denied(sec)) {
                keep_previous(prev, next, key);
            }
            return next;
        }
        next.emplace(key, node);
        return next;
    }

    const auto root = std::filesystem::status(cfg.watch_dir, ec);
    if (ec || !std::filesystem::exists(root) || !std::filesystem::is_directory(root)) {
        if (is_denied(ec)) {
            status.denied = true;
            status.message = "权限不足，无法读取监视根：" + cfg.user_path;
        } else {
            status.missing = true;
            status.message = "监视目标已消失：" + cfg.user_path;
        }
        return next;
    }
    walk_dir(cfg, prev, next, cfg.watch_dir, "", status);
    return next;
}

class PollWatcher final : public Watcher {
public:
    PollWatcher(WatchConfig cfg, Snapshot baseline)
        : cfg_(std::move(cfg)),
          last_(std::move(baseline)),
          next_(std::chrono::steady_clock::now() + *cfg_.poll_interval) {}

    std::string backend() const override { return "poll"; }

    bool ready() const { return sleeper_.ok(); }

    void request_stop() override { sleeper_.request_stop(); }

    WaitResult wait(std::chrono::milliseconds timeout) override {
        WaitResult out;
        if (sleeper_.stopped()) {
            out.stopped = true;
            return out;
        }
        const auto now = std::chrono::steady_clock::now();
        auto wake = next_;
        if (timeout.count() >= 0) {
            const auto caller_end = now + timeout;
            if (caller_end < wake) {
                wake = caller_end;
            }
        }
        auto slice = std::chrono::duration_cast<std::chrono::milliseconds>(wake - now);
        if (slice.count() < 0) {
            slice = std::chrono::milliseconds{0};
        }
        if (!sleeper_.sleep_for(slice)) {
            out.stopped = true;
            return out;
        }
        if (std::chrono::steady_clock::now() < next_) {
            return out;
        }
        next_ = std::chrono::steady_clock::now() + *cfg_.poll_interval;
        CaptureStatus status;
        Snapshot snap = capture_snapshot(cfg_, last_, status);
        if (sleeper_.stopped()) {
            out.stopped = true;
            return out;
        }
        if (status.denied) {
            out.permission_denied = true;
            out.gone_message = std::move(status.message);
            return out;
        }
        if (status.missing) {
            out.watch_gone = true;
            out.gone_message = std::move(status.message);
            return out;
        }
        out.events = diff_snapshots(last_, snap);
        last_ = std::move(snap);
        return out;
    }

private:
    WatchConfig cfg_;
    Snapshot last_;
    std::chrono::steady_clock::time_point next_;
    PollSleeper sleeper_;
};

}  // namespace

OpenWatch open_poll_watch(const WatchConfig& cfg) {
    OpenWatch out;
    if (!cfg.poll_interval || *cfg.poll_interval < kMinPollInterval) {
        out.exit_code = kExitInvalid;
        out.error_code = "invalid_input";
        out.error_message = "轮询间隔必须大于等于 50ms";
        return out;
    }
    CaptureStatus status;
    Snapshot baseline = capture_snapshot(cfg, {}, status);
    if (status.denied) {
        out.exit_code = kExitPermission;
        out.error_code = "permission_denied";
        out.error_message = status.message.empty() ? "权限不足，无法读取监视根：" + cfg.user_path : status.message;
        return out;
    }
    if (status.missing) {
        out.exit_code = kExitNotFound;
        out.error_code = "not_found";
        out.error_message = status.message.empty() ? "路径不存在：" + cfg.user_path : status.message;
        return out;
    }
    auto watcher = std::make_unique<PollWatcher>(cfg, std::move(baseline));
    if (!watcher->ready()) {
        out.exit_code = kExitPermission;
        out.error_code = "permission_denied";
        out.error_message = "无法建立轮询等待";
        return out;
    }
    out.watcher = std::move(watcher);
    observe("watch-submitted");
    return out;
}

}  // namespace watchfile::core
