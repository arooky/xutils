#pragma once

#include "snapshot.hpp"

#include <functional>
#include <unordered_map>

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <tlhelp32.h>
#elif defined(__linux__)
#include <dirent.h>
#include <optional>
#include <string_view>
#endif

namespace pidofx::core {

#ifdef _WIN32
// 空 BSTR 可读，字段缺失或 VT_NULL 则没有表项。整批失败另记，不能据空表推断。
struct CommandLineTable {
    std::unordered_map<std::uint32_t, std::string> lines;
    int exit_code = kExitOk;
};
#endif

// 注入系统读取边界，测试仍打开真实进程快照。
struct SnapshotReader {
#ifdef _WIN32
    std::function<BOOL(HANDLE, PROCESSENTRY32W*)> next;
    std::function<CommandLineTable()> command_lines;
#elif defined(__linux__)
    std::function<dirent*(DIR*)> next;
    std::function<std::string(std::uint32_t)> command_line_path;
#endif
};

#ifdef __linux__
std::optional<std::uint32_t> parse_ppid_from_stat(std::string_view line);
#endif

}  // namespace pidofx::core
