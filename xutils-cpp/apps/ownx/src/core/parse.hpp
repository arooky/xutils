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

struct PidListenerRecord {
    std::uint16_t port = 0;
    std::string proto = "tcp";
    std::string address;
    std::string family;
};

struct UdpHolderRecord {
    std::uint32_t pid = 0;
    std::string name;
    std::string proto = "udp";
    std::string address;
    std::string family;
};

struct ParsePortResult {
    bool ok = false;
    std::uint16_t port = 0;
    std::string error_code;
    std::string error_message;
};

struct ParsePidResult {
    bool ok = false;
    std::uint32_t pid = 0;
    std::string error_code;
    std::string error_message;
};

struct ParseModuleResult {
    bool ok = false;
    std::string original;
    std::string basename;
    std::string error_code;
    std::string error_message;
};

struct ParseServiceResult {
    bool ok = false;
    std::string name;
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

// 纯十进制，范围 1–4294967295。0 / 非数字 / 溢出 → invalid_input。纯函数，无 I/O。
ParsePidResult parse_pid(std::string_view text);

// 取路径最后一段（同时认 / 与 \）。纯函数，无 I/O。
std::string_view module_basename(std::string_view path);

// 空串/仅空白/去掉路径后文件名为空 → 非法。匹配用 basename。
ParseModuleResult parse_module_name(std::string_view text);

// 空串/仅空白 → 非法。原样保留服务名。纯函数，无 I/O。
ParseServiceResult parse_service_name(std::string_view text);

// 解析 /proc/net/tcp 或 tcp6 的数据行（跳过表头）。纯函数，无 I/O。
std::optional<ProcTcpRow> parse_proc_net_tcp_line(std::string_view line, bool ipv6);

// 按 pid 升序、family（ipv4 先于 ipv6）、address 字典序；同 pid+family+address 去重。
void sort_and_unique(std::vector<ListenerRecord>& listeners);

// 按 pid 升序、name 字典序；同 pid 去重。
void sort_and_unique_holders(std::vector<HolderRecord>& holders);

// 按 port 升序、family（ipv4 先于 ipv6）、address 字典序；同 port+family+address 去重。
void sort_and_unique_pid_listeners(std::vector<PidListenerRecord>& listeners);

// 按 pid 升序、family（ipv4 先于 ipv6）、address 字典序；同 pid+family+address 去重。
void sort_and_unique_udp_holders(std::vector<UdpHolderRecord>& holders);

}  // namespace ownx::core
