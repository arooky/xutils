#include "snapshot_reader.hpp"

#include "exit_codes.hpp"
#include "memory.hpp"
#include "started.hpp"

#include <cerrno>
#include <charconv>
#include <cstdint>
#include <cstdlib>
#include <cstdio>
#include <memory>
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

std::optional<std::string> read_cmdline(const std::string& path, bool& denied) {
    std::unique_ptr<std::FILE, decltype(&std::fclose)> file(std::fopen(path.c_str(), "rb"), &std::fclose);
    if (!file) {
        if (errno == EACCES || errno == EPERM) denied = true;
        return std::nullopt;
    }
    std::string raw;
    char buffer[4096];
    while (const auto n = std::fread(buffer, 1, sizeof(buffer), file.get())) raw.append(buffer, n);
    if (std::ferror(file.get())) {
        if (errno == EACCES || errno == EPERM) denied = true;
        return std::nullopt;
    }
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

std::string started_at_from_stat(const std::string& line, std::int64_t btime, long clk_tck) {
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

#if defined(__linux__)
// /proc/<pid>/stat：pid (comm) state ppid ...。comm 可含空格、换行和括号。
std::optional<std::uint32_t> parse_ppid_from_stat(std::string_view line) {
    const auto right = line.rfind(')');
    if (right == std::string_view::npos || line.size() - right < 5 || line[right + 1] != ' ' ||
        line[right + 3] != ' ') {
        return std::nullopt;
    }
    const auto token = line.substr(right + 4);
    std::uint32_t value = 0;
    const auto end = token.data() + token.size();
    const auto [ptr, ec] = std::from_chars(token.data(), end, value);
    if (ec != std::errc{} || (ptr != end && *ptr != ' ')) {
        return std::nullopt;
    }
    return value;
}
#endif

Snapshot take_snapshot(bool with_parent, const SnapshotReader* reader) {
    (void)with_parent;
    Snapshot s;
#if defined(__linux__)
    s.platform = "linux";
    const auto self = static_cast<std::uint32_t>(getpid());
    DIR* dir = opendir("/proc");
    if (dir == nullptr) {
        s.error_code = "permission_denied";
        s.error_message = "无法读取 /proc";
        s.exit_code = kExitPermission;
        return s;
    }
    for (;;) {
        // 单项信息读取可能改变 errno，必须在每次 readdir 前单独清零。
        errno = 0;
        dirent* ent = reader && reader->next ? reader->next(dir) : readdir(dir);
        if (ent == nullptr) {
            const int error = errno;
            closedir(dir);
            if (error != 0) {
                return interrupted_snapshot(s.platform, error == EACCES || error == EPERM);
            }
            break;
        }
        if (!is_digits(ent->d_name)) {
            continue;
        }
        const auto pid = static_cast<std::uint32_t>(std::strtoul(ent->d_name, nullptr, 10));
        ProcessRecord r;
        r.pid = pid;
        r.is_query_process = pid == self;
        r.name = read_comm(pid);
        if (r.name.empty()) {
            continue;
        }
        s.processes.push_back(std::move(r));
    }
    s.ok = true;
    return s;
#else
    (void)reader;
    s.platform = "unknown";
    s.error_code = "unsupported_platform";
    s.error_message = "pidofx 仅支持 Windows 与 Linux";
    s.exit_code = kExitInvalid;
    return s;
#endif
}

CommandLineCoverage read_command_lines(std::vector<ProcessRecord>& rows, bool include_self,
                                       const SnapshotReader* reader) {
    CommandLineCoverage coverage;
#if defined(__linux__)
    bool denied = false;
    for (auto& row : rows) {
        if (row.is_query_process && !include_self) continue;
        const auto path = reader && reader->command_line_path ? reader->command_line_path(row.pid)
            : "/proc/" + std::to_string(row.pid) + "/cmdline";
        row.command_line = read_cmdline(path, denied);
        if (row.command_line) ++coverage.available;
        else ++coverage.unavailable;
    }
    if (coverage.unavailable && !coverage.available)
        coverage.exit_code = denied ? kExitPermission : kExitNo;
#else
    (void)rows;
    (void)include_self;
    (void)reader;
#endif
    return coverage;
}

void read_details(std::vector<ProcessRecord>& matches, DetailFields fields) {
#if defined(__linux__)
    if (matches.empty() || (!fields.parent && !fields.paths && !fields.started && !fields.memory)) return;
    std::optional<std::int64_t> btime;
    long clk_tck = 0;
    if (fields.started) {
        btime = read_btime();
        clk_tck = sysconf(_SC_CLK_TCK);
    }
    for (auto& r : matches) {
        const auto pid = r.pid;
        if (fields.parent || (fields.started && btime)) {
            const std::string stat = read_all("/proc/" + std::to_string(pid) + "/stat", false);
            if (fields.parent) {
                const auto parent = parse_ppid_from_stat(stat);
                r.ppid_available = parent.has_value();
                r.ppid = parent.value_or(0);
            }
            if (fields.started && btime) {
                r.started_at = started_at_from_stat(stat, *btime, clk_tck);
            }
        }
        if (fields.paths) {
            r.exe_path = read_exe(pid);
        }
        if (fields.memory) {
            r.rss_bytes = read_rss_bytes(pid);
        }
    }
#else
    (void)matches;
    (void)fields;
#endif
}

}  // namespace pidofx::core
