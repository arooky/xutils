#include "snapshot.hpp"

#include "exit_codes.hpp"
#include "parse.hpp"

#include <algorithm>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <fstream>
#include <sstream>
#include <string>
#include <unordered_map>
#include <unordered_set>
#include <vector>

#ifndef _WIN32
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <sys/stat.h>
#include <unistd.h>
#endif

#if defined(__linux__)
#include <poll.h>
#include <signal.h>
#include <spawn.h>
#include <sys/wait.h>

extern char** environ;
#endif

namespace ownx::core {
namespace {

#if defined(__linux__)

void note_read_gap(Gap& gap, int error) {
    if (error == ENOENT || error == ESRCH) return;  // 已退出进程或已关闭的描述符。
    note_gap(gap, error == EACCES || error == EPERM ? Gap::Permission : Gap::PartialRead);
}

dirent* read_entry(DIR* dir, Gap& gap) {
    errno = 0;
    auto* entry = readdir(dir);
    if (entry == nullptr && errno != 0) note_read_gap(gap, errno);
    return entry;
}

bool is_digits(const char* s) {
    if (s == nullptr || s[0] == '\0') {
        return false;
    }
    for (const char* p = s; *p != '\0'; ++p) {
        if (*p < '0' || *p > '9') {
            return false;
        }
    }
    return true;
}

std::string read_comm(std::uint32_t pid, const std::string& proc_root = "/proc") {
    std::ifstream in(proc_root + "/" + std::to_string(pid) + "/comm");
    if (!in) {
        return {};
    }
    std::ostringstream ss;
    ss << in.rdbuf();
    std::string s = ss.str();
    while (!s.empty() && (s.back() == '\n' || s.back() == '\r')) {
        s.pop_back();
    }
    return s;
}

void collect_from_file(const char* path, bool ipv6, std::uint16_t port, std::vector<ProcTcpRow>& rows,
                       bool& unreadable, Gap& gap) {
    errno = 0;
    std::ifstream in(path);
    if (!in) {
        // tcp6 在仅 IPv4 内核上可能不存在，不当作整表失败。
        if (!ipv6) {
            unreadable = true;
        } else {
            note_read_gap(gap, errno);
        }
        return;
    }
    std::string line;
    while (std::getline(in, line)) {
        auto parsed = parse_proc_net_tcp_line(line, ipv6);
        if (!parsed) {
            continue;
        }
        if (!parsed->listen || parsed->local_port != port) {
            continue;
        }
        rows.push_back(std::move(*parsed));
    }
    if (in.bad()) note_gap(gap, Gap::PartialRead);
}

void collect_udp_from_file(const char* path, bool ipv6, std::uint16_t port, std::vector<ProcTcpRow>& rows,
                           bool& unreadable, Gap& gap) {
    errno = 0;
    std::ifstream in(path);
    if (!in) {
        // udp6 在仅 IPv4 内核上可能不存在，不当作整表失败。
        if (!ipv6) {
            unreadable = true;
        } else {
            note_read_gap(gap, errno);
        }
        return;
    }
    std::string line;
    while (std::getline(in, line)) {
        auto parsed = parse_proc_net_tcp_line(line, ipv6);
        if (!parsed) {
            continue;
        }
        // UDP 无 LISTEN；常见 st=07。只按本地端口匹配。
        if (parsed->local_port != port) {
            continue;
        }
        rows.push_back(std::move(*parsed));
    }
    if (in.bad()) note_gap(gap, Gap::PartialRead);
}

void collect_all_listen(const char* path, bool ipv6, std::vector<ProcTcpRow>& rows, bool& unreadable, Gap& gap) {
    errno = 0;
    std::ifstream in(path);
    if (!in) {
        if (!ipv6) {
            unreadable = true;
        } else {
            note_read_gap(gap, errno);
        }
        return;
    }
    std::string line;
    while (std::getline(in, line)) {
        auto parsed = parse_proc_net_tcp_line(line, ipv6);
        if (!parsed || !parsed->listen) {
            continue;
        }
        rows.push_back(std::move(*parsed));
    }
    if (in.bad()) note_gap(gap, Gap::PartialRead);
}

enum class PidFdStatus { Ok, Permission, Gone, Other };

PidFdStatus collect_pid_inodes(std::uint32_t pid, std::unordered_map<unsigned long long, std::uint32_t>& map, Gap& gap) {
    const std::string fd_dir = "/proc/" + std::to_string(pid) + "/fd";
    DIR* fds = opendir(fd_dir.c_str());
    if (fds == nullptr) {
        if (errno == EACCES) {
            return PidFdStatus::Permission;
        }
        if (errno == ENOENT || errno == ESRCH) {
            return PidFdStatus::Gone;
        }
        return PidFdStatus::Other;
    }
    while (dirent* fdent = read_entry(fds, gap)) {
        if (fdent->d_name[0] == '.') {
            continue;
        }
        const std::string linkpath = fd_dir + "/" + fdent->d_name;
        char target[256]{};
        const ssize_t n = readlink(linkpath.c_str(), target, sizeof(target) - 1);
        if (n <= 0) {
            note_read_gap(gap, errno);
            continue;
        }
        target[n] = '\0';
        unsigned long long inode = 0;
        if (std::sscanf(target, "socket:[%llu]", &inode) != 1) {
            continue;
        }
        map.emplace(inode, pid);
    }
    closedir(fds);
    return PidFdStatus::Ok;
}

// 同一 socket inode 对应去重后的多个 PID。扫描顺序保留：向量首元素即旧 emplace 会留下的那个 PID。
using InodePidMap = std::unordered_map<unsigned long long, std::vector<std::uint32_t>>;

void remember_inode_pid(InodePidMap& map, unsigned long long inode, std::uint32_t pid) {
    auto& pids = map[inode];
    if (std::find(pids.begin(), pids.end(), pid) == pids.end()) {
        pids.push_back(pid);
    }
}

InodePidMap inode_to_pid(Gap& gap) {
    InodePidMap map;
    DIR* proc = opendir("/proc");
    if (proc == nullptr) {
        note_read_gap(gap, errno);
        return map;
    }
    while (dirent* ent = read_entry(proc, gap)) {
        if (!is_digits(ent->d_name)) {
            continue;
        }
        const auto pid = static_cast<std::uint32_t>(std::strtoul(ent->d_name, nullptr, 10));
        const std::string fd_dir = "/proc/" + std::string(ent->d_name) + "/fd";
        DIR* fds = opendir(fd_dir.c_str());
        if (fds == nullptr) {
            note_read_gap(gap, errno);
            continue;
        }
        while (dirent* fdent = read_entry(fds, gap)) {
            if (fdent->d_name[0] == '.') {
                continue;
            }
            const std::string linkpath = fd_dir + "/" + fdent->d_name;
            char target[256]{};
            const ssize_t n = readlink(linkpath.c_str(), target, sizeof(target) - 1);
            if (n <= 0) {
                note_read_gap(gap, errno);
                continue;
            }
            target[n] = '\0';
            unsigned long long inode = 0;
            if (std::sscanf(target, "socket:[%llu]", &inode) != 1) {
                continue;
            }
            remember_inode_pid(map, inode, pid);
        }
        closedir(fds);
    }
    closedir(proc);
    return map;
}

bool process_exists(std::uint32_t pid) {
    struct stat st {};
    return ::stat(("/proc/" + std::to_string(pid)).c_str(), &st) == 0;
}

bool net_dir_exists(std::uint32_t pid) {
    struct stat st {};
    return ::stat(("/proc/" + std::to_string(pid) + "/net").c_str(), &st) == 0 && S_ISDIR(st.st_mode);
}

void fail_socket(SocketSnapshot& s, const char* code, const std::string& message, int exit_code) {
    s.ok = false;
    s.sockets.clear();
    s.error_code = code;
    s.error_message = message;
    s.exit_code = exit_code;
}

LoadedTable load_target_table(std::uint32_t pid, std::string_view leaf, bool ipv6) {
    LoadedTable loaded;
    const std::string path = socket_table_path(pid, leaf);
    const int fd = ::open(path.c_str(), O_RDONLY | O_CLOEXEC);
    if (fd < 0) {
        const int err = errno;
        ProcTableOpenInput fact;
        fact.ipv6 = ipv6;
        fact.process_exists = process_exists(pid);
        fact.net_dir_exists = net_dir_exists(pid);
        if (err == EACCES || err == EPERM) {
            fact.open = ProcTableOpen::Denied;
        } else if (err == ENOENT) {
            fact.open = ProcTableOpen::NoEntry;
        } else {
            fact.open = ProcTableOpen::Other;
        }
        loaded.decision = decide_proc_table(fact);
        return loaded;
    }

    std::string data;
    bool stream_bad = false;
    char buf[4096];
    for (;;) {
        const ssize_t n = ::read(fd, buf, sizeof(buf));
        if (n == 0) {
            break;
        }
        if (n < 0) {
            if (errno == EINTR) {
                continue;
            }
            stream_bad = true;
            break;
        }
        data.append(buf, static_cast<std::size_t>(n));
    }
    ::close(fd);
    if (stream_bad) {
        loaded.decision = ProcTableDecision::IoError;
        return loaded;
    }
    std::istringstream in(data);
    return finish_table_read(parse_proc_net_table(in, ipv6), false);
}

FdDecision collect_target_socket_inodes(std::uint32_t pid, std::unordered_set<unsigned long long>& inodes) {
    const std::string fd_dir = "/proc/" + std::to_string(pid) + "/fd";
    DIR* fds = ::opendir(fd_dir.c_str());
    if (fds == nullptr) {
        const int err = errno;
        FdObservationInput fact;
        fact.process_exists = process_exists(pid);
        if (err == EACCES || err == EPERM) {
            fact.observation = FdObservation::DirDenied;
        } else if (err == ENOENT || err == ESRCH) {
            fact.observation = FdObservation::DirGone;
        } else {
            fact.observation = FdObservation::DirOther;
        }
        return decide_fd_observation(fact);
    }

    for (;;) {
        errno = 0;
        dirent* fdent = ::readdir(fds);
        if (fdent == nullptr) {
            const int readdir_err = errno;
            ::closedir(fds);
            if (readdir_err != 0) {
                FdObservationInput fact;
                fact.process_exists = process_exists(pid);
                fact.observation = FdObservation::ReaddirError;
                return decide_fd_observation(fact);
            }
            return FdDecision::Continue;
        }
        if (fdent->d_name[0] == '.') {
            continue;
        }
        const std::string linkpath = fd_dir + "/" + fdent->d_name;
        char target[256]{};
        const ssize_t n = ::readlink(linkpath.c_str(), target, sizeof(target) - 1);
        if (n < 0) {
            const int err = errno;
            FdObservationInput fact;
            fact.process_exists = process_exists(pid);
            if (err == ENOENT) {
                fact.observation = FdObservation::EntryGone;
            } else if (err == EACCES || err == EPERM) {
                fact.observation = FdObservation::EntryDenied;
            } else {
                fact.observation = FdObservation::EntryOther;
            }
            const auto decision = decide_fd_observation(fact);
            if (decision == FdDecision::SkipEntry) {
                continue;
            }
            ::closedir(fds);
            return decision;
        }
        if (n >= static_cast<ssize_t>(sizeof(target) - 1)) {
            ::closedir(fds);
            FdObservationInput fact;
            fact.process_exists = process_exists(pid);
            fact.observation = FdObservation::EntryOther;
            return decide_fd_observation(fact);
        }
        target[n] = '\0';
        unsigned long long inode = 0;
        if (std::sscanf(target, "socket:[%llu]", &inode) != 1 || inode == 0) {
            continue;
        }
        inodes.insert(inode);
    }
}

bool apply_table_decision(SocketSnapshot& snap, ProcTableDecision decision) {
    if (decision == ProcTableDecision::Read || decision == ProcTableDecision::EmptyUnsupported) {
        return true;
    }
    if (decision == ProcTableDecision::NotFound) {
        fail_socket(snap, "not_found", "找不到进程 " + std::to_string(snap.pid), kExitNotFound);
        return false;
    }
    if (decision == ProcTableDecision::Permission) {
        fail_socket(snap, "permission_denied", "无法读取该进程的套接字信息", kExitPermission);
        return false;
    }
    fail_socket(snap, "io_error", "读取该进程的套接字信息失败", kExitNo);
    return false;
}

void append_owned_rows(std::vector<SocketRecord>& out, const std::vector<ProcTcpRow>& rows, bool udp,
                       const std::unordered_set<unsigned long long>& inodes) {
    for (const auto& row : rows) {
        if (row.inode == 0 || inodes.find(row.inode) == inodes.end()) {
            continue;
        }
        out.push_back(socket_record_from_proc(row, udp));
    }
}

// systemctl show 的有界捕获。不经 shell。超时与超限都不当成未运行。
struct OwnedFd {
    int fd = -1;
    explicit OwnedFd(int f = -1) : fd(f) {}
    ~OwnedFd() { reset(); }
    OwnedFd(const OwnedFd&) = delete;
    OwnedFd& operator=(const OwnedFd&) = delete;
    void reset(int next = -1) {
        if (fd >= 0) {
            ::close(fd);
        }
        fd = next;
    }
    int get() const { return fd; }
};

struct SpawnActions {
    posix_spawn_file_actions_t actions{};
    bool live = false;
    SpawnActions() = default;
    SpawnActions(const SpawnActions&) = delete;
    SpawnActions& operator=(const SpawnActions&) = delete;
    ~SpawnActions() {
        if (live) {
            posix_spawn_file_actions_destroy(&actions);
        }
    }
    int init() {
        const int rc = ::posix_spawn_file_actions_init(&actions);
        live = rc == 0;
        return rc;
    }
};

enum class SystemctlRunStatus { Exited, NotFound, NotExecutable, Failed, TimedOut, Truncated };

struct SystemctlRun {
    SystemctlRunStatus status = SystemctlRunStatus::Failed;
    int exit_code = -1;
    std::string out;
    std::string err;
};

constexpr std::size_t kSystemctlCaptureCap = 64 * 1024;
constexpr int kSystemctlTimeoutMs = 5000;

bool set_cloexec(int fd) { return ::fcntl(fd, F_SETFD, FD_CLOEXEC) == 0; }

// 返回 true 表示管道仍开着。EOF 或硬错误返回 false，硬错误同时置 failed。
bool drain_pipe(int fd, std::string& acc, bool& truncated, bool& failed) {
    char buf[4096];
    for (;;) {
        const ssize_t n = ::read(fd, buf, sizeof(buf));
        if (n == 0) {
            return false;
        }
        if (n < 0) {
            if (errno == EINTR) {
                continue;
            }
            if (errno == EAGAIN || errno == EWOULDBLOCK) {
                return true;
            }
            failed = true;
            return false;
        }
        const auto count = static_cast<std::size_t>(n);
        if (acc.size() >= kSystemctlCaptureCap) {
            truncated = true;
            continue;
        }
        const auto room = kSystemctlCaptureCap - acc.size();
        if (count > room) {
            acc.append(buf, room);
            truncated = true;
        } else {
            acc.append(buf, count);
        }
    }
}

SystemctlRun run_systemctl_show(const std::string& unit) {
    SystemctlRun result;
    int out_raw[2]{-1, -1};
    if (::pipe(out_raw) != 0) {
        return result;
    }
    OwnedFd out_rd(out_raw[0]);
    OwnedFd out_wr(out_raw[1]);
    int err_raw[2]{-1, -1};
    if (::pipe(err_raw) != 0) {
        return result;
    }
    OwnedFd err_rd(err_raw[0]);
    OwnedFd err_wr(err_raw[1]);
    if (!set_cloexec(out_rd.get()) || !set_cloexec(out_wr.get()) || !set_cloexec(err_rd.get()) ||
        !set_cloexec(err_wr.get())) {
        return result;
    }
    int flags = ::fcntl(out_rd.get(), F_GETFL, 0);
    if (flags < 0 || ::fcntl(out_rd.get(), F_SETFL, flags | O_NONBLOCK) != 0) {
        return result;
    }
    flags = ::fcntl(err_rd.get(), F_GETFL, 0);
    if (flags < 0 || ::fcntl(err_rd.get(), F_SETFL, flags | O_NONBLOCK) != 0) {
        return result;
    }

    SpawnActions actions;
    if (actions.init() != 0 ||
        ::posix_spawn_file_actions_addopen(&actions.actions, STDIN_FILENO, "/dev/null", O_RDONLY, 0) != 0 ||
        ::posix_spawn_file_actions_adddup2(&actions.actions, out_wr.get(), STDOUT_FILENO) != 0 ||
        ::posix_spawn_file_actions_adddup2(&actions.actions, err_wr.get(), STDERR_FILENO) != 0 ||
        ::posix_spawn_file_actions_addclose(&actions.actions, out_rd.get()) != 0 ||
        ::posix_spawn_file_actions_addclose(&actions.actions, out_wr.get()) != 0 ||
        ::posix_spawn_file_actions_addclose(&actions.actions, err_rd.get()) != 0 ||
        ::posix_spawn_file_actions_addclose(&actions.actions, err_wr.get()) != 0) {
        return result;
    }

    std::vector<std::string> env_storage;
    if (environ != nullptr) {
        for (char** item = environ; *item != nullptr; ++item) {
            const std::string_view text(*item);
            if (text.starts_with("LC_ALL=") || text.starts_with("LANGUAGE=")) {
                continue;
            }
            env_storage.emplace_back(*item);
        }
    }
    env_storage.emplace_back("LC_ALL=C");
    env_storage.emplace_back("LANGUAGE=C");
    std::vector<char*> envp;
    envp.reserve(env_storage.size() + 1);
    for (auto& item : env_storage) {
        envp.push_back(item.data());
    }
    envp.push_back(nullptr);

    char* argv[] = {
        const_cast<char*>("systemctl"),
        const_cast<char*>("show"),
        const_cast<char*>("--no-pager"),
        const_cast<char*>("--property=LoadState,ActiveState,SubState,MainPID"),
        const_cast<char*>("--"),
        const_cast<char*>(unit.c_str()),
        nullptr,
    };

    pid_t child = -1;
    const int spawned = ::posix_spawnp(&child, "systemctl", &actions.actions, nullptr, argv, envp.data());
    out_wr.reset();
    err_wr.reset();
    if (spawned != 0) {
        if (spawned == ENOENT) {
            result.status = SystemctlRunStatus::NotFound;
        } else if (spawned == EACCES) {
            result.status = SystemctlRunStatus::NotExecutable;
        }
        return result;
    }

    bool out_open = true;
    bool err_open = true;
    bool truncated = false;
    bool failed = false;
    bool timed_out = false;
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(kSystemctlTimeoutMs);
    auto remaining_ms = [&]() {
        const auto left =
            std::chrono::duration_cast<std::chrono::milliseconds>(deadline - std::chrono::steady_clock::now());
        if (left.count() <= 0) {
            return 0;
        }
        if (left.count() > kSystemctlTimeoutMs) {
            return kSystemctlTimeoutMs;
        }
        return static_cast<int>(left.count());
    };

    while (out_open || err_open) {
        const int remain = remaining_ms();
        if (remain <= 0) {
            timed_out = true;
            break;
        }
        pollfd pfds[2]{};
        nfds_t nfd = 0;
        int out_index = -1;
        int err_index = -1;
        if (out_open) {
            out_index = static_cast<int>(nfd);
            pfds[nfd].fd = out_rd.get();
            pfds[nfd].events = POLLIN;
            ++nfd;
        }
        if (err_open) {
            err_index = static_cast<int>(nfd);
            pfds[nfd].fd = err_rd.get();
            pfds[nfd].events = POLLIN;
            ++nfd;
        }
        const int polled = ::poll(pfds, nfd, remain);
        if (polled == 0) {
            timed_out = true;
            break;
        }
        if (polled < 0) {
            if (errno == EINTR) {
                continue;
            }
            failed = true;
            break;
        }
        if (out_index >= 0 && (pfds[out_index].revents & (POLLIN | POLLHUP | POLLERR)) != 0) {
            const bool still = drain_pipe(out_rd.get(), result.out, truncated, failed);
            if (!still || (pfds[out_index].revents & (POLLHUP | POLLERR)) != 0) {
                out_open = false;
            }
        } else if (out_index >= 0 && pfds[out_index].revents != 0) {
            out_open = false;
            failed = true;
        }
        if (err_index >= 0 && (pfds[err_index].revents & (POLLIN | POLLHUP | POLLERR)) != 0) {
            const bool still = drain_pipe(err_rd.get(), result.err, truncated, failed);
            if (!still || (pfds[err_index].revents & (POLLHUP | POLLERR)) != 0) {
                err_open = false;
            }
        } else if (err_index >= 0 && pfds[err_index].revents != 0) {
            err_open = false;
            failed = true;
        }
    }

    int status = 0;
    bool reaped = false;
    while (!reaped) {
        const pid_t waited = ::waitpid(child, &status, WNOHANG);
        if (waited == child) {
            reaped = true;
            break;
        }
        if (waited < 0) {
            if (errno == EINTR) {
                continue;
            }
            break;
        }
        const int remain = remaining_ms();
        if (remain <= 0) {
            timed_out = true;
            break;
        }
        ::poll(nullptr, 0, std::min(50, remain));
    }
    if (!reaped) {
        ::kill(child, SIGKILL);
        while (::waitpid(child, &status, 0) < 0 && errno == EINTR) {
        }
    }
    if (timed_out) {
        result.status = SystemctlRunStatus::TimedOut;
        return result;
    }
    if (failed) {
        return result;
    }
    if (truncated) {
        result.status = SystemctlRunStatus::Truncated;
        return result;
    }
    if (!reaped || !WIFEXITED(status)) {
        return result;
    }
    result.status = SystemctlRunStatus::Exited;
    result.exit_code = WEXITSTATUS(status);
    return result;
}

#endif

}  // namespace

Snapshot take_snapshot(std::uint16_t port) {
    Snapshot s;
#if defined(__linux__)
    s.platform = "linux";
    bool unreadable = false;
    std::vector<ProcTcpRow> rows;
    collect_from_file("/proc/net/tcp", false, port, rows, unreadable, s.gap);
    collect_from_file("/proc/net/tcp6", true, port, rows, unreadable, s.gap);
    if (unreadable) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取 /proc/net/tcp";
        s.exit_code = kExitPermission;
        return s;
    }

    Gap ownership_gap = Gap::None;
    const auto inodes = inode_to_pid(ownership_gap);
    // 端口表中没有该端口时，其他进程的 fd 读取限制不妨碍判断本次未命中。
    if (!rows.empty()) note_gap(s.gap, ownership_gap);
    for (const auto& row : rows) {
        const auto it = inodes.find(row.inode);
        if (it == inodes.end() || it->second.empty()) {
            ListenerRecord rec;
            rec.address = row.address;
            rec.family = row.family;
            s.listeners.push_back(std::move(rec));
            continue;
        }
        // 共享监听 socket：每个去重后的持有进程各一条，再交给既有排序去重。
        for (const auto pid : it->second) {
            ListenerRecord rec;
            rec.address = row.address;
            rec.family = row.family;
            rec.pid = pid;
            rec.name = read_comm(pid);
            s.listeners.push_back(std::move(rec));
        }
    }
    sort_and_unique(s.listeners);
    s.ok = true;
    return s;
#else
    (void)port;
    s.platform = "unknown";
    s.error_code = "unsupported_platform";
    s.error_message = "ownx v0.6 仅支持 Windows 与 Linux";
    s.exit_code = kExitInvalid;
    return s;
#endif
}

FileSnapshot take_file_snapshot(std::string_view path) {
#if defined(__linux__)
    return take_file_snapshot_at(path, "/proc");
#else
    (void)path;
    FileSnapshot s;
    s.platform = "unknown";
    s.error_code = "unsupported_platform";
    s.error_message = "ownx 仅支持 Windows 与 Linux";
    s.exit_code = kExitInvalid;
    return s;
#endif
}

#if defined(__linux__)
FileSnapshot take_file_snapshot_at(std::string_view path, const std::string& proc_root) {
    FileSnapshot s;
    s.platform = "linux";
    s.path = std::string(path);
    if (s.path.empty()) {
        s.error_code = "usage_error";
        s.error_message = "缺少路径";
        s.exit_code = kExitUsage;
        return s;
    }

    struct stat target {};
    if (stat(s.path.c_str(), &target) != 0) {
        if (errno == ENOENT || errno == ENOTDIR) {
            s.error_code = "not_found";
            s.error_message = "找不到文件 " + s.path;
            s.exit_code = kExitNotFound;
            return s;
        }
        s.error_code = "permission_denied";
        s.error_message = errno == EACCES ? "没有权限读取该文件" : "无法读取文件占用信息";
        s.exit_code = kExitPermission;
        return s;
    }

    DIR* proc = opendir(proc_root.c_str());
    if (proc == nullptr) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取 /proc";
        s.exit_code = kExitPermission;
        return s;
    }

    bool checked = false;
    bool denied = false;
    auto note_gap = [&](int err) {
        // 进程退出或 fd 已关闭属于快照变化，不等同于权限或读取失败。
        if (err == ENOENT || err == ESRCH) return false;
        s.visibility_limited = true;
        note_read_gap(s.gap, err);
        denied = denied || err == EACCES || err == EPERM;
        return true;
    };
    int root_error = 0;
    for (;;) {
        errno = 0;
        dirent* ent = readdir(proc);
        if (!ent) {
            root_error = errno;
            break;
        }
        if (!is_digits(ent->d_name)) continue;
        const auto pid = static_cast<std::uint32_t>(std::strtoul(ent->d_name, nullptr, 10));
        const std::string fd_dir = proc_root + "/" + ent->d_name + "/fd";
        DIR* fds = opendir(fd_dir.c_str());
        if (!fds) {
            note_gap(errno);
            continue;
        }
        bool matched = false;
        bool complete = true;
        for (;;) {
            errno = 0;
            dirent* fdent = readdir(fds);
            if (!fdent) {
                if (errno != 0) {
                    note_gap(errno);
                    complete = false;
                }
                break;
            }
            if (!is_digits(fdent->d_name)) continue;
            const std::string linkpath = fd_dir + "/" + fdent->d_name;
            char target_buf[4096]{};
            const ssize_t n = readlink(linkpath.c_str(), target_buf, sizeof(target_buf) - 1);
            if (n <= 0) {
                if (note_gap(n < 0 ? errno : EIO)) complete = false;
                continue;
            }
            const std::string_view tgt{target_buf, static_cast<std::size_t>(n)};
            if (tgt.rfind("socket:", 0) == 0 || tgt.rfind("pipe:", 0) == 0 ||
                tgt.rfind("anon_inode:", 0) == 0) {
                continue;
            }
            struct stat st {};
            if (stat(linkpath.c_str(), &st) != 0) {
                if (note_gap(errno)) complete = false;
                continue;
            }
            if (st.st_dev == target.st_dev && st.st_ino == target.st_ino) {
                matched = true;
                break;
            }
        }
        closedir(fds);
        checked = checked || matched || complete;
        if (matched) {
            HolderRecord h;
            h.pid = pid;
            h.name = read_comm(pid, proc_root);
            s.holders.push_back(std::move(h));
        }
    }
    closedir(proc);
    if (root_error != 0 || (!checked && s.visibility_limited)) {
        const bool permission = root_error != 0 ? (root_error == EPERM || root_error == EACCES) : denied;
        s.holders.clear();
        s.error_code = permission ? "permission_denied" : "io_error";
        s.error_message = permission ? "没有权限读取进程文件描述符" : "读取进程文件描述符失败";
        s.exit_code = permission ? kExitPermission : kExitNo;
        return s;
    }
    sort_and_unique_holders(s.holders);
    s.ok = true;
    return s;
}
#endif

DllSnapshot take_dll_snapshot(std::string_view module_name, std::string_view basename) {
    DllSnapshot s;
#if defined(__linux__)
    s.platform = "linux";
    s.module = std::string(module_name);

    DIR* proc = opendir("/proc");
    if (proc == nullptr) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取 /proc";
        s.exit_code = kExitPermission;
        return s;
    }

    const std::string_view deleted = " (deleted)";
    auto strip_deleted = [&](std::string_view p) {
        if (p.size() > deleted.size() && p.substr(p.size() - deleted.size()) == deleted) {
            return p.substr(0, p.size() - deleted.size());
        }
        return p;
    };

    auto maps_pathname = [](std::string_view line) -> std::string_view {
        std::size_t i = 0;
        int fields = 0;
        while (i < line.size() && fields < 5) {
            while (i < line.size() && (line[i] == ' ' || line[i] == '\t')) {
                ++i;
            }
            if (i >= line.size()) {
                return {};
            }
            while (i < line.size() && line[i] != ' ' && line[i] != '\t') {
                ++i;
            }
            ++fields;
        }
        while (i < line.size() && (line[i] == ' ' || line[i] == '\t')) {
            ++i;
        }
        auto path = line.substr(i);
        while (!path.empty() && (path.back() == '\n' || path.back() == '\r' || path.back() == ' ')) {
            path.remove_suffix(1);
        }
        return path;
    };

    auto pid_loads = [&](std::uint32_t pid) {
        char buf[4096]{};
        const std::string exe_path = "/proc/" + std::to_string(pid) + "/exe";
        const ssize_t n = readlink(exe_path.c_str(), buf, sizeof(buf) - 1);
        if (n < 0) note_read_gap(s.gap, errno);
        if (n == static_cast<ssize_t>(sizeof(buf) - 1)) note_gap(s.gap, Gap::PartialRead);
        if (n > 0) {
            const auto tgt = strip_deleted(std::string_view(buf, static_cast<std::size_t>(n)));
            if (module_basename(tgt) == basename) {
                return true;
            }
        }
        errno = 0;
        std::ifstream in("/proc/" + std::to_string(pid) + "/maps");
        if (!in) {
            note_read_gap(s.gap, errno);
            return false;
        }
        std::string line;
        while (std::getline(in, line)) {
            auto path = strip_deleted(maps_pathname(line));
            if (path.empty() || path.front() == '[') {
                continue;
            }
            if (module_basename(path) == basename) {
                return true;
            }
        }
        if (in.bad()) note_gap(s.gap, Gap::PartialRead);
        return false;
    };

    while (dirent* ent = read_entry(proc, s.gap)) {
        if (!is_digits(ent->d_name)) {
            continue;
        }
        const auto pid = static_cast<std::uint32_t>(std::strtoul(ent->d_name, nullptr, 10));
        if (pid == 0) {
            continue;
        }
        if (pid_loads(pid)) {
            HolderRecord h;
            h.pid = pid;
            h.name = read_comm(pid);
            s.holders.push_back(std::move(h));
        }
    }
    closedir(proc);
    sort_and_unique_holders(s.holders);
    s.ok = true;
    return s;
#else
    (void)module_name;
    (void)basename;
    s.platform = "unknown";
    s.error_code = "unsupported_platform";
    s.error_message = "ownx v0.6 仅支持 Windows 与 Linux";
    s.exit_code = kExitInvalid;
    return s;
#endif
}

PidSnapshot take_pid_snapshot(std::uint32_t pid) {
    PidSnapshot s;
    s.pid = pid;
#if defined(__linux__)
    s.platform = "linux";
    const std::string proc_path = "/proc/" + std::to_string(pid);
    struct stat st {};
    if (stat(proc_path.c_str(), &st) != 0) {
        if (errno == ENOENT || errno == ESRCH) {
            s.error_code = "not_found";
            s.error_message = "找不到进程 " + std::to_string(pid);
            s.exit_code = kExitNotFound;
            return s;
        }
        s.error_code = "permission_denied";
        s.error_message = "无法读取进程列表";
        s.exit_code = kExitPermission;
        return s;
    }

    bool unreadable = false;
    std::vector<ProcTcpRow> rows;
    collect_all_listen("/proc/net/tcp", false, rows, unreadable, s.gap);
    collect_all_listen("/proc/net/tcp6", true, rows, unreadable, s.gap);
    if (unreadable) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取 /proc/net/tcp";
        s.exit_code = kExitPermission;
        return s;
    }

    std::unordered_map<unsigned long long, std::uint32_t> inodes;
    const auto fd_status = collect_pid_inodes(pid, inodes, s.gap);
    if (fd_status == PidFdStatus::Permission || fd_status == PidFdStatus::Other) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取该进程的套接字信息";
        s.exit_code = kExitPermission;
        return s;
    }
    if (fd_status == PidFdStatus::Gone) {
        s.error_code = "not_found";
        s.error_message = "找不到进程 " + std::to_string(pid);
        s.exit_code = kExitNotFound;
        return s;
    }

    s.name = read_comm(pid);
    for (const auto& row : rows) {
        if (inodes.find(row.inode) == inodes.end()) {
            continue;
        }
        PidListenerRecord rec;
        rec.port = row.local_port;
        rec.proto = "tcp";
        rec.address = row.address;
        rec.family = row.family;
        s.listeners.push_back(std::move(rec));
    }
    sort_and_unique_pid_listeners(s.listeners);
    s.ok = true;
    return s;
#else
    s.platform = "unknown";
    s.error_code = "unsupported_platform";
    s.error_message = "ownx v0.6 仅支持 Windows 与 Linux";
    s.exit_code = kExitInvalid;
    return s;
#endif
}

ServiceSnapshot take_service_snapshot(std::string_view service_name) {
    ServiceSnapshot s;
    s.service = std::string(service_name);
#if defined(__linux__)
    s.platform = "linux";
    const auto unit = normalize_systemd_unit(service_name);
    if (!unit.ok) {
        s.error_code = unit.error_code;
        s.error_message = unit.error_message;
        s.exit_code = kExitInvalid;
        return s;
    }
    if (::access("/run/systemd/system", F_OK) != 0) {
        if (errno == ENOENT) {
            s.error_code = "unsupported_platform";
            s.error_message = "未检测到 systemd";
            s.exit_code = kExitInvalid;
            return s;
        }
        if (errno == EACCES || errno == EPERM) {
            s.error_code = "permission_denied";
            s.error_message = "无法读取服务信息";
            s.exit_code = kExitPermission;
            return s;
        }
        s.error_code = "io_error";
        s.error_message = "读取服务信息失败";
        s.exit_code = kExitNo;
        return s;
    }

    const auto run = run_systemctl_show(unit.unit);
    if (run.status == SystemctlRunStatus::NotFound || run.status == SystemctlRunStatus::NotExecutable) {
        s.error_code = "unsupported_platform";
        s.error_message = "找不到可执行的 systemctl";
        s.exit_code = kExitInvalid;
        return s;
    }
    if (run.status != SystemctlRunStatus::Exited) {
        s.error_code = "io_error";
        s.error_message = "读取服务信息失败";
        s.exit_code = kExitNo;
        return s;
    }
    if (run.exit_code != 0) {
        const auto failure = classify_systemctl_stderr(run.err);
        if (failure == SystemctlFailureKind::Unsupported) {
            s.error_code = "unsupported_platform";
            s.error_message = "systemd 总线不可用";
            s.exit_code = kExitInvalid;
            return s;
        }
        if (failure == SystemctlFailureKind::Permission) {
            s.error_code = "permission_denied";
            s.error_message = "无法读取服务信息";
            s.exit_code = kExitPermission;
            return s;
        }
        s.error_code = "io_error";
        s.error_message = "读取服务信息失败";
        s.exit_code = kExitNo;
        return s;
    }

    const auto show = parse_systemctl_show(run.out);
    if (show.kind == SystemdShowKind::NotFound) {
        s.error_code = "not_found";
        s.error_message = "找不到服务 " + s.service;
        s.exit_code = kExitNotFound;
        return s;
    }
    if (show.kind == SystemdShowKind::NotRunning) {
        s.error_code = "not_running";
        s.error_message = "服务 " + s.service + " 未运行";
        s.exit_code = kExitNo;
        return s;
    }
    if (show.kind != SystemdShowKind::Success) {
        s.error_code = "io_error";
        s.error_message = "读取服务信息失败";
        s.exit_code = kExitNo;
        return s;
    }
    s.pid = show.pid;
    s.name = read_comm(show.pid);
    s.ok = true;
    return s;
#else
    s.platform = "unknown";
    s.error_code = "unsupported_platform";
    s.error_message = "ownx service 在此平台不受支持";
    s.exit_code = kExitInvalid;
    return s;
#endif
}

UdpSnapshot take_udp_snapshot(std::uint16_t port) {
    UdpSnapshot s;
#if defined(__linux__)
    s.platform = "linux";
    bool unreadable = false;
    std::vector<ProcTcpRow> rows;
    collect_udp_from_file("/proc/net/udp", false, port, rows, unreadable, s.gap);
    collect_udp_from_file("/proc/net/udp6", true, port, rows, unreadable, s.gap);
    if (unreadable) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取 /proc/net/udp";
        s.exit_code = kExitPermission;
        return s;
    }

    Gap ownership_gap = Gap::None;
    const auto inodes = inode_to_pid(ownership_gap);
    // 端口表中没有该端口时，其他进程的 fd 读取限制不妨碍判断本次未命中。
    if (!rows.empty()) note_gap(s.gap, ownership_gap);
    for (const auto& row : rows) {
        UdpHolderRecord rec;
        rec.proto = "udp";
        rec.address = row.address;
        rec.family = row.family;
        const auto it = inodes.find(row.inode);
        // 同一 inode 展开全部可见且去重后的持有 PID。同一 PID 的重复 fd 不另起一行。
        if (it != inodes.end() && !it->second.empty()) {
            for (const auto pid : it->second) {
                UdpHolderRecord held = rec;
                held.pid = pid;
                held.name = read_comm(pid);
                s.holders.push_back(std::move(held));
            }
            continue;
        }
        s.holders.push_back(std::move(rec));
    }
    sort_and_unique_udp_holders(s.holders);
    s.ok = true;
    return s;
#else
    (void)port;
    s.platform = "unknown";
    s.error_code = "unsupported_platform";
    s.error_message = "ownx v0.6 仅支持 Windows 与 Linux";
    s.exit_code = kExitInvalid;
    return s;
#endif
}

SocketSnapshot take_socket_snapshot(std::uint32_t pid) {
    SocketSnapshot s;
    s.pid = pid;
#if defined(__linux__)
    s.platform = "linux";
    const std::string proc_path = "/proc/" + std::to_string(pid);
    struct stat st {};
    if (::stat(proc_path.c_str(), &st) != 0) {
        if (errno == ENOENT || errno == ESRCH) {
            fail_socket(s, "not_found", "找不到进程 " + std::to_string(pid), kExitNotFound);
            return s;
        }
        if (errno == EACCES || errno == EPERM) {
            fail_socket(s, "permission_denied", "无法读取该进程的套接字信息", kExitPermission);
            return s;
        }
        fail_socket(s, "io_error", "读取该进程的套接字信息失败", kExitNo);
        return s;
    }

    // 这些表属于目标进程当前网络命名空间。不切换命名空间，不猜无 inode 归属的行。
    const LoadedTable tcp = load_target_table(pid, "tcp", false);
    if (!apply_table_decision(s, tcp.decision)) {
        return s;
    }
    const LoadedTable tcp6 = load_target_table(pid, "tcp6", true);
    if (!apply_table_decision(s, tcp6.decision)) {
        return s;
    }
    const LoadedTable udp = load_target_table(pid, "udp", false);
    if (!apply_table_decision(s, udp.decision)) {
        return s;
    }
    const LoadedTable udp6 = load_target_table(pid, "udp6", true);
    if (!apply_table_decision(s, udp6.decision)) {
        return s;
    }

    std::unordered_set<unsigned long long> inodes;
    const auto fd_status = collect_target_socket_inodes(pid, inodes);
    if (fd_status == FdDecision::NotFound) {
        fail_socket(s, "not_found", "找不到进程 " + std::to_string(pid), kExitNotFound);
        return s;
    }
    if (fd_status == FdDecision::Permission) {
        fail_socket(s, "permission_denied", "无法读取该进程的套接字信息", kExitPermission);
        return s;
    }
    if (fd_status == FdDecision::IoError) {
        fail_socket(s, "io_error", "读取该进程的套接字信息失败", kExitNo);
        return s;
    }

    append_owned_rows(s.sockets, tcp.rows, false, inodes);
    append_owned_rows(s.sockets, tcp6.rows, false, inodes);
    append_owned_rows(s.sockets, udp.rows, true, inodes);
    append_owned_rows(s.sockets, udp6.rows, true, inodes);
    sort_and_unique_sockets(s.sockets);
    s.name = read_comm(pid);
    s.ok = true;
    return s;
#else
    s.platform = "unknown";
    s.error_code = "unsupported_platform";
    s.error_message = "ownx socket 仅支持 Windows 与 Linux";
    s.exit_code = kExitInvalid;
    return s;
#endif
}

FilesSnapshot take_files_snapshot(std::uint32_t pid) {
    FilesSnapshot s;
#if defined(__linux__)
    s.platform = "linux";
    s.pid = pid;
    const std::string proc = "/proc/" + std::to_string(pid);
    struct stat proc_st {};
    if (stat(proc.c_str(), &proc_st) != 0) {
        if (errno == ENOENT || errno == ENOTDIR) {
            s.error_code = "not_found";
            s.error_message = "找不到进程 " + std::to_string(pid);
            s.exit_code = kExitNotFound;
            return s;
        }
        if (errno == EACCES || errno == EPERM) {
            s.error_code = "permission_denied";
            s.error_message = "无法读取该进程打开的文件";
            s.exit_code = kExitPermission;
            return s;
        }
        s.error_code = "io_error";
        s.error_message = "读取该进程打开的文件失败";
        s.exit_code = kExitNo;
        return s;
    }
    s.name = read_comm(pid);

    const std::string fd_dir = proc + "/fd";
    DIR* dir = opendir(fd_dir.c_str());
    if (dir == nullptr) {
        if (errno == EACCES || errno == EPERM) {
            s.files.clear();
            s.error_code = "permission_denied";
            s.error_message = "无法读取该进程打开的文件";
            s.exit_code = kExitPermission;
            return s;
        }
        struct stat again {};
        if (errno == ENOENT && stat(proc.c_str(), &again) != 0 &&
            (errno == ENOENT || errno == ENOTDIR)) {
            s.error_code = "not_found";
            s.error_message = "找不到进程 " + std::to_string(pid);
            s.exit_code = kExitNotFound;
            return s;
        }
        s.files.clear();
        s.error_code = "io_error";
        s.error_message = "读取该进程打开的文件失败";
        s.exit_code = kExitNo;
        return s;
    }

    auto fail_open = [&](const char* code, int exit_code) {
        closedir(dir);
        s.files.clear();
        s.ok = false;
        s.error_code = code;
        s.error_message = std::string(code) == "permission_denied" ? "无法读取该进程打开的文件"
                                                                   : "读取该进程打开的文件失败";
        s.exit_code = exit_code;
    };

    for (;;) {
        errno = 0;
        dirent* ent = readdir(dir);
        if (ent == nullptr) {
            if (errno != 0) {
                fail_open("io_error", kExitNo);
                return s;
            }
            break;
        }
        if (ent->d_name[0] == '.') {
            continue;
        }
        char* end = nullptr;
        errno = 0;
        const unsigned long fd_value = std::strtoul(ent->d_name, &end, 10);
        if (end == ent->d_name || *end != '\0' || errno != 0 || fd_value > 0xFFFFFFFFul) {
            continue;
        }
        const std::string link = fd_dir + "/" + ent->d_name;
        std::string target;
        std::string buf(256, '\0');
        bool got_link = false;
        bool skip_entry = false;
        for (;;) {
            const ssize_t n = ::readlink(link.c_str(), buf.data(), buf.size());
            if (n < 0) {
                if (errno == ENOENT) {
                    skip_entry = true;
                    break;
                }
                if (errno == EACCES || errno == EPERM) {
                    fail_open("permission_denied", kExitPermission);
                    return s;
                }
                fail_open("io_error", kExitNo);
                return s;
            }
            if (static_cast<std::size_t>(n) < buf.size()) {
                target.assign(buf.data(), static_cast<std::size_t>(n));
                got_link = true;
                break;
            }
            if (buf.size() >= (1u << 20)) {
                fail_open("io_error", kExitNo);
                return s;
            }
            buf.resize(buf.size() * 2);
        }
        if (skip_entry || !got_link) {
            continue;
        }
        const ProcFdTarget classified = classify_proc_fd_target(target);
        if (classified.kind != ProcFdTargetKind::Keep) {
            continue;
        }
        OpenFileRecord rec;
        rec.path = classified.path;
        rec.deleted = classified.deleted;
        rec.fd = static_cast<std::uint32_t>(fd_value);
        rec.kind = "file";
        struct stat lst {};
        if (lstat(classified.path.c_str(), &lst) == 0 && S_ISDIR(lst.st_mode)) {
            rec.kind = "directory";
        }
        s.files.push_back(std::move(rec));
    }
    closedir(dir);
    sort_open_files(s.files);
    s.ok = true;
    return s;
#else
    (void)pid;
    s.platform = "unknown";
    s.error_code = "unsupported_platform";
    s.error_message = "ownx files 仅支持 Windows 与 Linux";
    s.exit_code = kExitInvalid;
    return s;
#endif
}

}  // namespace ownx::core
