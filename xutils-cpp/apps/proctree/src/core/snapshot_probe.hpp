#pragma once

#include <cstddef>
#include <functional>
#include <cstdint>
#include <string>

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
#endif

namespace proctree::core {

// 可选的单次调用探针。可替换取下一项和 Linux 命令行文件路径，计数均位于实际采集点。
struct SnapshotProbe {
#ifdef _WIN32
    std::function<BOOL(HANDLE, PROCESSENTRY32W*)> next;
#elif defined(__linux__)
    std::function<dirent*(DIR*)> next;
    std::function<std::string(std::uint32_t)> cmdline_path;
#endif
    std::size_t accepted = 0;
    std::size_t open_process = 0;
    std::size_t session = 0;
    std::size_t wow64 = 0;
    std::size_t cmdline = 0;
    std::size_t uid = 0;
    std::size_t account = 0;
    std::size_t path = 0;
    std::size_t memory = 0;
    std::size_t dot = 0;
};

}  // namespace proctree::core
