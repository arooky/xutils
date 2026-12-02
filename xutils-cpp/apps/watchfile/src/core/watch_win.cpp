#include "watch.hpp"

#include "exit_codes.hpp"
#include "fsx.hpp"
#include "diagnostics.hpp"

#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>

#include <atomic>
#include <cwchar>
#include <vector>

namespace watchfile::core {
namespace {

constexpr DWORD kNotifyFilter = FILE_NOTIFY_CHANGE_FILE_NAME | FILE_NOTIFY_CHANGE_DIR_NAME |
                                FILE_NOTIFY_CHANGE_ATTRIBUTES | FILE_NOTIFY_CHANGE_SIZE |
                                FILE_NOTIFY_CHANGE_LAST_WRITE | FILE_NOTIFY_CHANGE_CREATION;

bool names_equal_ci(std::wstring_view a, std::wstring_view b) {
    if (a.size() != b.size()) {
        return false;
    }
    return CompareStringOrdinal(a.data(), static_cast<int>(a.size()), b.data(), static_cast<int>(b.size()), TRUE) ==
           CSTR_EQUAL;
}

bool passes_filter(const std::optional<std::wstring>& filter, std::wstring_view name,
                   const std::optional<std::wstring>& old_name) {
    if (!filter) {
        return true;
    }
    if (names_equal_ci(name, *filter)) {
        return true;
    }
    return old_name && names_equal_ci(*old_name, *filter);
}

class WinWatcher final : public Watcher {
public:
    WinWatcher(HANDLE dir, HANDLE io_event, HANDLE stop_event, WatchConfig cfg, std::optional<std::wstring> filter)
        : dir_(dir), io_event_(io_event), stop_event_(stop_event), cfg_(std::move(cfg)), filter_(std::move(filter)) {
        buf_.resize(64 * 1024);
        ov_.hEvent = io_event_;
    }

    ~WinWatcher() override {
        request_stop();
        if (dir_ != INVALID_HANDLE_VALUE && pending_) {
            CancelIoEx(dir_, &ov_);
            WaitForSingleObject(io_event_, 500);
        }
        if (dir_ != INVALID_HANDLE_VALUE) {
            CloseHandle(dir_);
        }
        if (io_event_ != nullptr) {
            CloseHandle(io_event_);
        }
        if (stop_event_ != nullptr) {
            CloseHandle(stop_event_);
        }
    }

    std::string backend() const override { return "read_directory_changes"; }

    void request_stop() override {
        stop_.store(true);
        if (stop_event_ != nullptr) {
            SetEvent(stop_event_);
        }
        if (dir_ != INVALID_HANDLE_VALUE && pending_) {
            CancelIoEx(dir_, &ov_);
        }
    }

    WaitResult wait(std::chrono::milliseconds timeout) override {
        WaitResult out;
        if (stop_.load()) {
            out.stopped = true;
            return out;
        }
        if (!arm_read(out)) {
            return out;
        }

        DWORD to = INFINITE;
        if (timeout.count() >= 0 && timeout.count() < static_cast<std::chrono::milliseconds::rep>(INFINITE)) {
            to = static_cast<DWORD>(timeout.count());
        }
        HANDLE waits[2] = {io_event_, stop_event_};
        const DWORD wr = WaitForMultipleObjects(2, waits, FALSE, to);
        observe("wait-result", wr, to);
        if (wr == WAIT_TIMEOUT) {
            return out;
        }
        if (wr == WAIT_OBJECT_0 + 1 || stop_.load()) {
            out.stopped = true;
            return out;
        }
        if (wr != WAIT_OBJECT_0) {
            out.watch_gone = true;
            out.gone_message = "监视失败";
            return out;
        }

        DWORD transferred = 0;
        if (!GetOverlappedResult(dir_, &ov_, &transferred, FALSE)) {
            const DWORD err = GetLastError();
            observe("overlapped-result", err, transferred);
            pending_ = false;
            if (err == ERROR_OPERATION_ABORTED && stop_.load()) {
                out.stopped = true;
                return out;
            }
            if (err == ERROR_NOTIFY_ENUM_DIR) {
                out.events.push_back(RawEvent{EventKind::Overflow, cfg_.user_path, std::nullopt});
                return out;
            }
            out.watch_gone = true;
            out.gone_message = "监视目录已失效";
            return out;
        }
        pending_ = false;
        if (transferred == 0) {
            out.events.push_back(RawEvent{EventKind::Overflow, cfg_.user_path, std::nullopt});
            return out;
        }
        observe("overlapped-result", 0, transferred);
        parse_buffer(transferred, out);
        return out;
    }

private:
    bool arm_read(WaitResult& out) {
        if (pending_) {
            return true;
        }
        ZeroMemory(&ov_, sizeof(ov_));
        ov_.hEvent = io_event_;
        ResetEvent(io_event_);
        const BOOL ok = ReadDirectoryChangesW(dir_, buf_.data(), static_cast<DWORD>(buf_.size()),
                                              cfg_.recursive ? TRUE : FALSE, kNotifyFilter, nullptr, &ov_, nullptr);
        const DWORD submit_error = ok ? ERROR_SUCCESS : GetLastError();
        observe("read-directory-changes", submit_error, ok ? 1 : 0);
        if (!ok) {
            const DWORD err = submit_error;
            if (err != ERROR_IO_PENDING) {
                out.watch_gone = true;
                out.gone_message = "ReadDirectoryChangesW 失败";
                return false;
            }
        }
        pending_ = true;
        observe("watch-submitted", 0, cfg_.recursive ? 1 : 0);
        return true;
    }

    void parse_buffer(DWORD transferred, WaitResult& out) {
        std::optional<std::wstring> pending_old;
        auto flush_old = [&]() {
            if (!pending_old) {
                return;
            }
            emit(EventKind::Deleted, *pending_old, std::nullopt, out);
            pending_old.reset();
        };

        const BYTE* ptr = buf_.data();
        const BYTE* end = buf_.data() + transferred;
        while (ptr + sizeof(FILE_NOTIFY_INFORMATION) <= end) {
            const auto* info = reinterpret_cast<const FILE_NOTIFY_INFORMATION*>(ptr);
            const auto name_chars = info->FileNameLength / sizeof(WCHAR);
            std::wstring name(info->FileName, name_chars);

            switch (info->Action) {
                case FILE_ACTION_ADDED:
                    flush_old();
                    emit(EventKind::Created, name, std::nullopt, out);
                    break;
                case FILE_ACTION_REMOVED:
                    flush_old();
                    emit(EventKind::Deleted, name, std::nullopt, out);
                    break;
                case FILE_ACTION_MODIFIED:
                    flush_old();
                    emit(EventKind::Modified, name, std::nullopt, out);
                    break;
                case FILE_ACTION_RENAMED_OLD_NAME:
                    flush_old();
                    pending_old = std::move(name);
                    break;
                case FILE_ACTION_RENAMED_NEW_NAME:
                    if (pending_old) {
                        emit(EventKind::Renamed, name, pending_old, out);
                        pending_old.reset();
                    } else {
                        emit(EventKind::Created, name, std::nullopt, out);
                    }
                    break;
                default:
                    flush_old();
                    break;
            }

            if (info->NextEntryOffset == 0) {
                break;
            }
            ptr += info->NextEntryOffset;
        }
        flush_old();
    }

    void emit(EventKind kind, const std::wstring& name, const std::optional<std::wstring>& old_name, WaitResult& out) {
        if (kind != EventKind::Overflow && !passes_filter(filter_, name, old_name)) {
            return;
        }
        RawEvent ev;
        ev.kind = kind;
        ev.path = name.empty() ? cfg_.user_path : wide_to_utf8(name);
        if (old_name) {
            ev.old_path = wide_to_utf8(*old_name);
        }
        out.events.push_back(std::move(ev));
    }

    HANDLE dir_ = INVALID_HANDLE_VALUE;
    HANDLE io_event_ = nullptr;
    HANDLE stop_event_ = nullptr;
    WatchConfig cfg_;
    std::optional<std::wstring> filter_;
    std::vector<BYTE> buf_;
    OVERLAPPED ov_{};
    bool pending_ = false;
    std::atomic<bool> stop_{false};
};

}  // namespace

OpenWatch open_watch(const WatchConfig& cfg) {
    if (cfg.poll_interval) {
        return open_poll_watch(cfg);
    }
    OpenWatch out;
    const auto wdir = cfg.watch_dir.wstring();
    HANDLE dir = CreateFileW(wdir.c_str(), FILE_LIST_DIRECTORY,
                             FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING,
                             FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OVERLAPPED, nullptr);
    if (dir == INVALID_HANDLE_VALUE) {
        const DWORD err = GetLastError();
        if (err == ERROR_ACCESS_DENIED) {
            out.exit_code = kExitPermission;
            out.error_code = "permission_denied";
            out.error_message = "权限不足，无法监视：" + cfg.user_path;
        } else {
            out.exit_code = kExitPermission;
            out.error_code = "permission_denied";
            out.error_message = "无法打开监视目录：" + cfg.user_path;
        }
        return out;
    }
    HANDLE io_event = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    HANDLE stop_event = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (io_event == nullptr || stop_event == nullptr) {
        if (io_event != nullptr) {
            CloseHandle(io_event);
        }
        if (stop_event != nullptr) {
            CloseHandle(stop_event);
        }
        CloseHandle(dir);
        out.exit_code = kExitPermission;
        out.error_code = "permission_denied";
        out.error_message = "无法创建监视事件";
        return out;
    }
    std::optional<std::wstring> filter;
    if (cfg.filter_utf8) {
        filter = utf8_to_wide(*cfg.filter_utf8);
    }
    out.watcher = std::make_unique<WinWatcher>(dir, io_event, stop_event, cfg, std::move(filter));
    return out;
}

}  // namespace watchfile::core
