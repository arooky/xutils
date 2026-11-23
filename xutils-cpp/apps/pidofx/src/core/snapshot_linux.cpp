#include "snapshot.hpp"

#include "exit_codes.hpp"
#include "memory.hpp"
#include "started.hpp"

#include <cstdint>
#include <cstdlib>
#include <fstream>
#include <optional>
#include <sstream>
#include <string>
#include <vector>

#ifndef _WIN32
#include <dirent.h>
#include <unistd.h>
#endif

namespace pidofx::core {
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

std::string read_all(const std::string& path, bool binary) {
    std::ifstream in(path, binary ? std::ios::binary : std::ios::in);
    if (!in) {
        return {};
    }
    std::ostringstream ss;
    ss << in.rdbuf();
    return ss.str();
}

std::string read_comm(std::uint32_t pid) {
    std::string s = read_all("/proc/" + std::to_string(pid) + "/comm", false);
    // 内核只追加一个LF；comm本身也可含CR/LF，必须保留这些匹配字节。
    if (!s.empty() && s.back() == '\n') {
        s.pop_back();
    }
    return s;
}

std::string read_cmdline(std::uint32_t pid) {
    std::string raw = read_all("/proc/" + std::to_string(pid) + "/cmdline", true);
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

// /proc/<pid>/stat：pid (comm) state ppid ...；comm 可含空格与括号，取最后一个 ')'。
bool parse_ppid_from_stat(const std::string& line, std::uint32_t& ppid) {
    const auto rparen = line.rfind(')');
    if (rparen == std::string::npos || rparen + 2 >= line.size()) {
        return false;
    }
    std::istringstream iss(line.substr(rparen + 4));
    unsigned long long pp = 0;
    if (!(iss >> pp)) {
        return false;
    }
    ppid = static_cast<std::uint32_t>(pp);
    return true;
}

std::uint32_t read_ppid(std::uint32_t pid) {
    const std::string line = read_all("/proc/" + std::to_string(pid) + "/stat", false);
    std::uint32_t ppid = 0;
    if (!parse_ppid_from_stat(line, ppid)) {
        return 0;
    }
    return ppid;
}

std::string read_exe(std::uint32_t pid) {
    const std::string path = "/proc/" + std::to_string(pid) + "/exe";
    std::vector<char> buf(4096);
    const ssize_t n = readlink(path.c_str(), buf.data(), buf.size() - 1);
    if (n <= 0) {
        return {};
    }
    return std::string(buf.data(), static_cast<std::size_t>(n));
}

std::optional<std::int64_t> read_btime() {
    const std::string body = read_all("/proc/stat", false);
    std::istringstream in(body);
    std::string line;
    while (std::getline(in, line)) {
        if (line.rfind("btime ", 0) != 0) {
            continue;
        }
        try {
            return static_cast<std::int64_t>(std::stoll(line.substr(6)));
        } catch (...) {
            return std::nullopt;
        }
    }
    return std::nullopt;
}

std::string read_started_at(std::uint32_t pid, std::int64_t btime, long clk_tck) {
    const std::string line = read_all("/proc/" + std::to_string(pid) + "/stat", false);
    std::uint64_t ticks = 0;
    if (!parse_starttime_from_stat(line, ticks)) {
        return {};
    }
    const auto unix = linux_starttime_to_unix_sec(ticks, clk_tck, btime);
    if (!unix) {
        return {};
    }
    return format_unix_utc_rfc3339(*unix);
}

std::optional<std::uint64_t> read_rss_bytes(std::uint32_t pid) {
    const std::string line = read_all("/proc/" + std::to_string(pid) + "/statm", false);
    const auto pages = parse_statm_resident_pages(line);
    if (!pages) {
        return std::nullopt;
    }
    return rss_pages_to_bytes(*pages, sysconf(_SC_PAGESIZE));
}

#endif

}  // namespace

Snapshot take_snapshot(bool with_command_line, bool with_parent, bool with_paths, bool with_started, bool with_memory) {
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
    std::optional<std::int64_t> btime;
    long clk_tck = 0;
    if (with_started) {
        btime = read_btime();
        clk_tck = sysconf(_SC_CLK_TCK);
    }
    while (dirent* ent = readdir(dir)) {
        if (!is_digits(ent->d_name)) {
            continue;
        }
        const auto pid = static_cast<std::uint32_t>(std::strtoul(ent->d_name, nullptr, 10));
        ProcessRecord r;
        r.pid = pid;
        r.name = read_comm(pid);
        if (r.name.empty()) {
            continue;
        }
        if (with_command_line) {
            r.command_line = read_cmdline(pid);
        }
        if (with_parent) {
            r.ppid = read_ppid(pid);
        }
        if (with_paths) {
            r.exe_path = read_exe(pid);
        }
        if (with_started && btime) {
            r.started_at = read_started_at(pid, *btime, clk_tck);
        }
        if (with_memory) {
            r.rss_bytes = read_rss_bytes(pid);
        }
        s.processes.push_back(std::move(r));
    }
    closedir(dir);
    s.ok = true;
    return s;
#else
    (void)with_command_line;
    (void)with_parent;
    (void)with_paths;
    (void)with_started;
    (void)with_memory;
    s.platform = "unknown";
    s.error_code = "unsupported_platform";
    s.error_message = "pidofx v0.6 仅支持 Windows 与 Linux";
    s.exit_code = kExitInvalid;
    return s;
#endif
}

}  // namespace pidofx::core
