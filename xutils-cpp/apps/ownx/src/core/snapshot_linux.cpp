#include "snapshot.hpp"

#include "exit_codes.hpp"
#include "parse.hpp"

#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <fstream>
#include <sstream>
#include <string>
#include <unordered_map>
#include <vector>

#ifndef _WIN32
#include <dirent.h>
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

std::unordered_map<unsigned long long, std::uint32_t> inode_to_pid() {
    std::unordered_map<unsigned long long, std::uint32_t> map;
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
            map.emplace(inode, pid);
        }
        closedir(fds);
    }
    closedir(proc);
    return map;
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
        ListenerRecord rec;
        rec.address = row.address;
        rec.family = row.family;
        const auto it = inodes.find(row.inode);
        if (it != inodes.end()) {
            rec.pid = it->second;
            rec.name = read_comm(rec.pid);
        }
        s.listeners.push_back(std::move(rec));
    }
    sort_and_unique(s.listeners);
    s.ok = true;
    return s;
#else
    (void)port;
    s.platform = "unknown";
    s.error_code = "unsupported_platform";
    s.error_message = "ownx v0.1 仅支持 Windows 与 Linux";
    s.exit_code = kExitInvalid;
    return s;
#endif
}

}  // namespace ownx::core
