#pragma once

#include "core/parse.hpp"
#include "core/maps.hpp"
#include "core/visibility.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <string>
#include <vector>

namespace ownx::output {

struct ErrorInfo {
    std::string code;
    std::string message;
};

enum class QueryKind { Port, File, Dll, Pid, Service, Udp, Socket, Files, Maps };

struct QueryResult {
    QueryKind kind = QueryKind::Port;
    std::string command = "ownx";
    std::string platform;
    std::uint16_t port = 0;
    int listener_count = 0;
    std::vector<core::ListenerRecord> listeners;
    bool visibility_limited = false;
    std::string path;
    std::string module;
    std::uint32_t pid = 0;
    std::string process_name;
    std::string service;
    int holder_count = 0;
    std::vector<core::HolderRecord> holders;
    std::vector<core::PidListenerRecord> pid_listeners;
    std::vector<core::UdpHolderRecord> udp_holders;
    int socket_count = 0;
    std::vector<core::SocketRecord> sockets;
    std::vector<core::OpenFileRecord> files;
    std::vector<core::MappingRecord> maps;
    std::optional<ErrorInfo> error;
    int exit_code = 0;
    core::Gap gap = core::Gap::None;
    // 全部持有者未知时，旧错误结果必须为空。只保留清空前的记录数。
    std::size_t unattributed_records = 0;
};

struct RenderOptions {
    bool json = false;
    bool quiet = false;
    bool no_color = false;
    int verbose = 0;
    bool diagnostics = false;
    bool explain = false;
};

}  // namespace ownx::output
