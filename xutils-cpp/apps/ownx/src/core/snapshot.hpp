#pragma once

#include "parse.hpp"

#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace ownx::core {

struct Snapshot {
    bool ok = false;
    std::string platform;
    std::vector<ListenerRecord> listeners;
    std::string error_code;
    std::string error_message;
    int exit_code = 0;
};

struct FileSnapshot {
    bool ok = false;
    std::string platform;
    std::string path;
    std::vector<HolderRecord> holders;
    std::string error_code;
    std::string error_message;
    int exit_code = 0;
};

struct DllSnapshot {
    bool ok = false;
    std::string platform;
    std::string module;
    std::vector<HolderRecord> holders;
    std::string error_code;
    std::string error_message;
    int exit_code = 0;
};

// 读本机 TCP 监听表（I/O）。listeners 仅为该 port 的 LISTEN 行。
Snapshot take_snapshot(std::uint16_t port);

// 读谁占用该路径（I/O）。Windows Restart Manager；Linux /proc/<pid>/fd readlink。
FileSnapshot take_file_snapshot(std::string_view path);

// 读哪些进程加载了该模块（I/O）。Windows EnumProcessModules；Linux /proc maps 或 exe。
DllSnapshot take_dll_snapshot(std::string_view module_name, std::string_view basename);

}  // namespace ownx::core
