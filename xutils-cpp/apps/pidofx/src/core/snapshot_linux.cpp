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

#endif

}  // namespace

Snapshot take_snapshot() {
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
        s.processes.push_back(std::move(r));
    }
    closedir(dir);
    s.ok = true;
    return s;
#else
    s.platform = "unknown";
    s.error_code = "unsupported_platform";
    s.error_message = "pidofx v0.1 仅支持 Windows 与 Linux";
    s.exit_code = kExitInvalid;
    return s;
#endif
}

}  // namespace pidofx::core
