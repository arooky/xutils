#pragma once

#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace ownx::core {

struct ListenerRecord {
    std::uint32_t pid = 0;
    std::string name;
    std::string address;
    std::string family;
};

struct HolderRecord {
    std::uint32_t pid = 0;
    std::string name;
};

struct ParsePortResult {
    bool ok = false;
    std::uint16_t port = 0;
    std::string error_code;
    std::string error_message;
};

struct ProcTcpRow {
    std::uint16_t local_port = 0;
    std::string address;
    std::string family;
    unsigned long long inode = 0;
    bool listen = false;
};

ParsePortResult parse_port(std::string_view text);

// 解析 /proc/net/tcp 或 tcp6 的数据行（跳过表头）。纯函数，无 I/O。
std::optional<ProcTcpRow> parse_proc_net_tcp_line(std::string_view line, bool ipv6);

// 按 pid 升序、family（ipv4 先于 ipv6）、address 字典序；同 pid+family+address 去重。
void sort_and_unique(std::vector<ListenerRecord>& listeners);

// 按 pid 升序、name 字典序；同 pid 去重。
void sort_and_unique_holders(std::vector<HolderRecord>& holders);

}  // namespace ownx::core
