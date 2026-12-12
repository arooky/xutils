#pragma once

#include "parse.hpp"
#include "maps.hpp"
#include "visibility.hpp"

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
    Gap gap = Gap::None;
};

struct FileSnapshot {
    bool visibility_limited = false;
    bool ok = false;
    std::string platform;
    std::string path;
    std::vector<HolderRecord> holders;
    std::string error_code;
    std::string error_message;
    int exit_code = 0;
    Gap gap = Gap::None;
};

struct DllSnapshot {
    bool ok = false;
    std::string platform;
    std::string module;
    std::vector<HolderRecord> holders;
    std::string error_code;
    std::string error_message;
    int exit_code = 0;
    Gap gap = Gap::None;
};

struct PidSnapshot {
    bool ok = false;
    std::string platform;
    std::uint32_t pid = 0;
    std::string name;
    std::vector<PidListenerRecord> listeners;
    std::string error_code;
    std::string error_message;
    int exit_code = 0;
    Gap gap = Gap::None;
};

struct ServiceSnapshot {
    bool ok = false;
    std::string platform;
    std::string service;
    std::uint32_t pid = 0;
    std::string name;
    std::string error_code;
    std::string error_message;
    int exit_code = 0;
    Gap gap = Gap::None;
};

struct UdpSnapshot {
    bool ok = false;
    std::string platform;
    std::vector<UdpHolderRecord> holders;
    std::string error_code;
    std::string error_message;
    int exit_code = 0;
    Gap gap = Gap::None;
};

struct SocketSnapshot {
    bool ok = false;
    std::string platform;
    std::uint32_t pid = 0;
    std::string name;
    std::vector<SocketRecord> sockets;
    std::string error_code;
    std::string error_message;
    int exit_code = 0;
    Gap gap = Gap::None;
};

struct FilesSnapshot {
    bool ok = false;
    std::string platform;
    std::uint32_t pid = 0;
    std::string name;
    std::vector<OpenFileRecord> files;
    std::string error_code;
    std::string error_message;
    int exit_code = 0;
    Gap gap = Gap::None;
};

struct MapsSnapshot {
    bool ok = false;
    std::string platform;
    std::uint32_t pid = 0;
    std::string name;
    std::vector<MappingRecord> maps;
    std::string error_code;
    std::string error_message;
    int exit_code = 0;
    Gap gap = Gap::None;
};

MapsSnapshot take_maps_snapshot(std::uint32_t pid);
#if defined(__linux__)
// 可控 proc 读取缝；生产入口始终使用 /proc，不能由 CLI 或环境变量覆盖。
FileSnapshot take_file_snapshot_at(std::string_view path, const std::string& proc_root);
MapsSnapshot take_maps_snapshot_at(std::uint32_t pid, const std::string& proc_root);
#endif

// 读本机 TCP 监听表（I/O）。listeners 仅为该 port 的 LISTEN 行。
Snapshot take_snapshot(std::uint16_t port);

// 读谁占用该路径（I/O）。Windows Restart Manager；Linux /proc/<pid>/fd readlink。
FileSnapshot take_file_snapshot(std::string_view path);

// 读哪些进程加载了该模块（I/O）。Windows EnumProcessModules；Linux /proc maps 或 exe。
DllSnapshot take_dll_snapshot(std::string_view module_name, std::string_view basename);

// 读该 PID 的 TCP LISTEN 行（I/O）。进程不在快照 → exit 4；快照失败 / 读表失败 → 5。
PidSnapshot take_pid_snapshot(std::uint32_t pid);

// 读该服务的主进程（I/O）。Windows 为 SCM；Linux 为 systemd MainPID；其它平台 → exit 3。
ServiceSnapshot take_service_snapshot(std::string_view service_name);

// 读本机 UDP 占用表（I/O）。holders 仅为该 port 的 UDP 行。禁止 connect 探测。
UdpSnapshot take_udp_snapshot(std::uint16_t port);

// 读该 PID 当前可见的 TCP/UDP 端点（I/O）。Linux 读目标 netns 的 proc 表并与其 fd inode 求交。
SocketSnapshot take_socket_snapshot(std::uint32_t pid);

// 读该 PID 当前打开的文件和目录（I/O）。不关闭其它进程的句柄。
FilesSnapshot take_files_snapshot(std::uint32_t pid);

}  // namespace ownx::core
