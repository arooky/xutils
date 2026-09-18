#include "snapshot.hpp"

#include "exit_codes.hpp"

#include <cstdlib>
#include <fstream>
#include <sstream>
#include <string>

#ifndef _WIN32
#include <dirent.h>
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
    while (!s.empty() && (s.back() == '\n' || s.back() == '\r')) {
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

#endif

}  // namespace

Snapshot take_snapshot(bool with_command_line) {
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
        s.processes.push_back(std::move(r));
    }
    closedir(dir);
    s.ok = true;
    return s;
#else
    (void)with_command_line;
    s.platform = "unknown";
    s.error_code = "unsupported_platform";
    s.error_message = "pidofx v0.2 仅支持 Windows 与 Linux";
    s.exit_code = kExitInvalid;
    return s;
#endif
}

}  // namespace pidofx::core
