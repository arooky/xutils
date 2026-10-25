#include "snapshot.hpp"

#include "exit_codes.hpp"
#include "parse.hpp"

#include <algorithm>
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

namespace ownx::core {
namespace {

#if defined(__linux__)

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

std::string read_comm(std::uint32_t pid) {
    std::ifstream in("/proc/" + std::to_string(pid) + "/comm");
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
                       bool& unreadable) {
    std::ifstream in(path);
    if (!in) {
        // tcp6 在仅 IPv4 内核上可能不存在，不当作整表失败。
        if (!ipv6) {
            unreadable = true;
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
}

void collect_udp_from_file(const char* path, bool ipv6, std::uint16_t port, std::vector<ProcTcpRow>& rows,
                           bool& unreadable) {
    std::ifstream in(path);
    if (!in) {
        // udp6 在仅 IPv4 内核上可能不存在，不当作整表失败。
        if (!ipv6) {
            unreadable = true;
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
}

void collect_all_listen(const char* path, bool ipv6, std::vector<ProcTcpRow>& rows, bool& unreadable) {
    std::ifstream in(path);
    if (!in) {
        if (!ipv6) {
            unreadable = true;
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
}

enum class PidFdStatus { Ok, Permission, Gone, Other };

PidFdStatus collect_pid_inodes(std::uint32_t pid, std::unordered_map<unsigned long long, std::uint32_t>& map) {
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
    while (dirent* fdent = readdir(fds)) {
        if (fdent->d_name[0] == '.') {
            continue;
        }
        const std::string linkpath = fd_dir + "/" + fdent->d_name;
        char target[256]{};
        const ssize_t n = readlink(linkpath.c_str(), target, sizeof(target) - 1);
        if (n <= 0) {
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

InodePidMap inode_to_pid() {
    InodePidMap map;
    DIR* proc = opendir("/proc");
    if (proc == nullptr) {
        return map;
    }
    while (dirent* ent = readdir(proc)) {
        if (!is_digits(ent->d_name)) {
            continue;
        }
        const auto pid = static_cast<std::uint32_t>(std::strtoul(ent->d_name, nullptr, 10));
        const std::string fd_dir = "/proc/" + std::string(ent->d_name) + "/fd";
        DIR* fds = opendir(fd_dir.c_str());
        if (fds == nullptr) {
            continue;
        }
        while (dirent* fdent = readdir(fds)) {
            if (fdent->d_name[0] == '.') {
                continue;
            }
            const std::string linkpath = fd_dir + "/" + fdent->d_name;
            char target[256]{};
            const ssize_t n = readlink(linkpath.c_str(), target, sizeof(target) - 1);
            if (n <= 0) {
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

#endif

}  // namespace

Snapshot take_snapshot(std::uint16_t port) {
    Snapshot s;
#if defined(__linux__)
    s.platform = "linux";
    bool unreadable = false;
    std::vector<ProcTcpRow> rows;
    collect_from_file("/proc/net/tcp", false, port, rows, unreadable);
    collect_from_file("/proc/net/tcp6", true, port, rows, unreadable);
    if (unreadable) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取 /proc/net/tcp";
        s.exit_code = kExitPermission;
        return s;
    }

    const auto inodes = inode_to_pid();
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
    FileSnapshot s;
#if defined(__linux__)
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

    DIR* proc = opendir("/proc");
    if (proc == nullptr) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取 /proc";
        s.exit_code = kExitPermission;
        return s;
    }

    while (dirent* ent = readdir(proc)) {
        if (!is_digits(ent->d_name)) {
            continue;
        }
        const auto pid = static_cast<std::uint32_t>(std::strtoul(ent->d_name, nullptr, 10));
        const std::string fd_dir = "/proc/" + std::string(ent->d_name) + "/fd";
        DIR* fds = opendir(fd_dir.c_str());
        if (fds == nullptr) {
            continue;
        }
        bool matched = false;
        while (dirent* fdent = readdir(fds)) {
            if (fdent->d_name[0] == '.') {
                continue;
            }
            const std::string linkpath = fd_dir + "/" + fdent->d_name;
            char target_buf[4096]{};
            const ssize_t n = readlink(linkpath.c_str(), target_buf, sizeof(target_buf) - 1);
            if (n <= 0) {
                continue;
            }
            target_buf[n] = '\0';
            const std::string_view tgt{target_buf};
            if (tgt.rfind("socket:", 0) == 0 || tgt.rfind("pipe:", 0) == 0 ||
                tgt.rfind("anon_inode:", 0) == 0) {
                continue;
            }
            struct stat st {};
            if (stat(linkpath.c_str(), &st) != 0) {
                continue;
            }
            if (st.st_dev == target.st_dev && st.st_ino == target.st_ino) {
                matched = true;
                break;
            }
        }
        closedir(fds);
        if (matched) {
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
    (void)path;
    s.platform = "unknown";
    s.error_code = "unsupported_platform";
    s.error_message = "ownx v0.6 仅支持 Windows 与 Linux";
    s.exit_code = kExitInvalid;
    return s;
#endif
}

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
        if (n > 0) {
            const auto tgt = strip_deleted(std::string_view(buf, static_cast<std::size_t>(n)));
            if (module_basename(tgt) == basename) {
                return true;
            }
        }
        std::ifstream in("/proc/" + std::to_string(pid) + "/maps");
        if (!in) {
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
        return false;
    };

    while (dirent* ent = readdir(proc)) {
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
    collect_all_listen("/proc/net/tcp", false, rows, unreadable);
    collect_all_listen("/proc/net/tcp6", true, rows, unreadable);
    if (unreadable) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取 /proc/net/tcp";
        s.exit_code = kExitPermission;
        return s;
    }

    std::unordered_map<unsigned long long, std::uint32_t> inodes;
    const auto fd_status = collect_pid_inodes(pid, inodes);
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
#else
    s.platform = "unknown";
#endif
    // 本版不做 systemd / launchd：不读 /proc，不调用 systemctl。
    s.error_code = "unsupported_platform";
    s.error_message = "ownx service 仅支持 Windows";
    s.exit_code = kExitInvalid;
    return s;
}

UdpSnapshot take_udp_snapshot(std::uint16_t port) {
    UdpSnapshot s;
#if defined(__linux__)
    s.platform = "linux";
    bool unreadable = false;
    std::vector<ProcTcpRow> rows;
    collect_udp_from_file("/proc/net/udp", false, port, rows, unreadable);
    collect_udp_from_file("/proc/net/udp6", true, port, rows, unreadable);
    if (unreadable) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取 /proc/net/udp";
        s.exit_code = kExitPermission;
        return s;
    }

    const auto inodes = inode_to_pid();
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

}  // namespace ownx::core
