#include "snapshot.hpp"
#include "snapshot_probe.hpp"

#include "memory.hpp"

#include <array>
#include <cerrno>
#include <cstdio>
#include <cstdlib>
#include <fstream>
#include <memory>
#include <optional>
#include <sstream>
#include <string>
#include <vector>

#ifndef _WIN32
#include <pwd.h>
#include <unistd.h>
#endif

namespace proctree::core {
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

std::string read_all(const std::string& path) {
    std::ifstream in(path);
    if (!in) {
        return {};
    }
    std::ostringstream ss;
    ss << in.rdbuf();
    return ss.str();
}

std::string read_comm(std::uint32_t pid) {
    std::string s = read_all("/proc/" + std::to_string(pid) + "/comm");
    // /proc追加一个分隔LF；名称自身的CR/LF是精确匹配键的一部分。
    if (!s.empty() && s.back() == '\n') {
        s.pop_back();
    }
    return s;
}

bool parse_stat(const std::string& line, char& state, std::uint32_t& ppid) {
    const auto lparen = line.find('(');
    const auto rparen = line.rfind(')');
    if (lparen == std::string::npos || rparen == std::string::npos || rparen + 2 >= line.size()) {
        return false;
    }
    state = line[rparen + 2];
    std::istringstream iss(line.substr(rparen + 4));
    unsigned long long pp = 0;
    if (!(iss >> pp)) {
        return false;
    }
    ppid = static_cast<std::uint32_t>(pp);
    return true;
}

std::optional<int> read_uid(std::uint32_t pid) {
    std::ifstream in("/proc/" + std::to_string(pid) + "/status");
    if (!in) {
        return std::nullopt;
    }
    std::string line;
    while (std::getline(in, line)) {
        if (line.rfind("Uid:", 0) != 0) {
            continue;
        }
        std::istringstream iss(line.substr(4));
        int uid = 0;
        if (iss >> uid) {
            return uid;
        }
    }
    return std::nullopt;
}

std::optional<std::string> read_cmdline(const std::string& path) {
    // 区分正常 EOF 与读取失败，包括已经读出部分参数后才出错的情况。
    const auto close = [](std::FILE* file) { std::fclose(file); };
    std::unique_ptr<std::FILE, decltype(close)> in(std::fopen(path.c_str(), "rb"), close);
    if (!in) return std::nullopt;
    std::array<char, 4096> buffer;
    std::string raw;
    while (const auto n = std::fread(buffer.data(), 1, buffer.size(), in.get())) {
        raw.append(buffer.data(), n);
    }
    if (std::ferror(in.get()) || !std::feof(in.get())) return std::nullopt;
    for (char& c : raw) {
        if (c == '\0') {
            c = ' ';
        }
    }
    while (!raw.empty() && raw.back() == ' ') {
        raw.pop_back();
    }
    return raw;
}

std::optional<std::string> read_exe(std::uint32_t pid) {
    const std::string path = "/proc/" + std::to_string(pid) + "/exe";
    std::vector<char> buf(4096);
    const ssize_t n = readlink(path.c_str(), buf.data(), buf.size() - 1);
    if (n <= 0) {
        return std::nullopt;
    }
    return std::string(buf.data(), static_cast<std::size_t>(n));
}

std::optional<std::uint64_t> read_rss_bytes(std::uint32_t pid) {
    std::ifstream in("/proc/" + std::to_string(pid) + "/statm");
    if (!in) {
        return std::nullopt;
    }
    unsigned long long size = 0;
    unsigned long long resident = 0;
    if (!(in >> size >> resident)) {
        return std::nullopt;
    }
    return rss_pages_to_bytes(static_cast<std::uint64_t>(resident), sysconf(_SC_PAGESIZE));
}

std::optional<std::string> username_of(int uid) {
    struct passwd pwd {};
    struct passwd* result = nullptr;
    std::vector<char> buf(4096);
    if (getpwuid_r(static_cast<uid_t>(uid), &pwd, buf.data(), buf.size(), &result) != 0 || result == nullptr ||
        pwd.pw_name == nullptr) {
        return std::nullopt;
    }
    return std::string(pwd.pw_name);
}

#endif

}  // namespace

Snapshot take_snapshot(SnapshotFields fields, SnapshotProbe* probe) {
    Snapshot s;
#if defined(__linux__)
    s.platform = "linux";
    DIR* dir = opendir("/proc");
    if (dir == nullptr) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取 /proc";
        s.exit_code = kExitPermission;
        return s;
    }
    for (;;) {
        // 读取单个 PID 附加信息也可能留下 errno，每次取下一项前都重新置零。
        errno = 0;
        dirent* ent = probe && probe->next ? probe->next(dir) : readdir(dir);
        if (!ent) {
            const int error = errno;
            closedir(dir);
            if (error != 0) {
                return enumeration_error(s.platform, error == EACCES || error == EPERM);
            }
            s.ok = true;
            return s;
        }
        if (!is_digits(ent->d_name)) {
            continue;
        }
        const auto pid = static_cast<std::uint32_t>(std::strtoul(ent->d_name, nullptr, 10));
        const std::string stat_path = std::string("/proc/") + ent->d_name + "/stat";
        const std::string stat_line = read_all(stat_path);
        if (stat_line.empty()) {
            continue;
        }
        char state = '?';
        std::uint32_t ppid = 0;
        if (!parse_stat(stat_line, state, ppid)) {
            continue;
        }
        ProcessRecord r;
        r.pid = pid;
        r.ppid = ppid;
        r.name = read_comm(pid);
        if (r.name.empty()) {
            continue;
        }
        r.state = std::string(1, state);
        if (fields.user) {
            if (probe) ++probe->uid;
            r.uid = read_uid(pid);
            if (r.uid) {
                if (probe) ++probe->account;
                r.user = username_of(*r.uid);
            }
        }
        if (fields.machine_details) {
            if (probe) ++probe->cmdline;
            r.cmdline = read_cmdline(probe && probe->cmdline_path ? probe->cmdline_path(pid)
                                                                  : "/proc/" + std::to_string(pid) + "/cmdline");
        }
        if (fields.path) {
            if (probe) ++probe->path;
            r.exe = read_exe(pid);
        }
        if (fields.memory) {
            if (probe) ++probe->memory;
            r.memory = read_rss_bytes(pid);
        }
        if (probe) ++probe->accepted;
        s.processes.push_back(std::move(r));
    }
#else
    (void)fields;
    (void)probe;
    s.platform = "unknown";
    s.error_code = "unsupported_platform";
    s.error_message = "proctree 仅支持 Windows 与 Linux";
    s.exit_code = kExitInvalid;
    return s;
#endif
}

}  // namespace proctree::core
