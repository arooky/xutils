#pragma once

#include "snapshot.hpp"

#include <functional>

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

// 仅注入“取下一项”的系统边界，测试仍打开真实快照并读取真实记录。
struct SnapshotReader {
#ifdef _WIN32
    std::function<BOOL(HANDLE, PROCESSENTRY32W*)> next;
#elif defined(__linux__)
    std::function<dirent*(DIR*)> next;
#endif
};

#ifdef __linux__
std::optional<std::uint32_t> parse_ppid_from_stat(std::string_view line);
#endif

}  // namespace pidofx::core
